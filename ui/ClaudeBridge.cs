using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodexLimitsWidget;

// Uses the installed Claude Code client's read-only control protocol. Authentication
// stays in that client. No user/model messages, HTTP requests or transcript scans.
public sealed class ClaudeBridge : IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly SemaphoreSlim sendGate = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private readonly string configDirectory;
    private readonly Func<ProcessStartInfo> startInfoFactory;
    private readonly TimeSpan operationTimeout;
    private Connection? connection;
    private long requestId;
    private UsageSnapshot? last;
    private string? authRevision;
    private int disposed;

    public ClaudeBridge()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var customConfigDirectory = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        configDirectory = customConfigDirectory is { Length: > 0 } config
            ? Path.GetFullPath(config) : Path.Combine(home, ".claude");
        operationTimeout = TimeSpan.FromSeconds(30);
        startInfoFactory = () =>
        {
            var info = CreateStartInfo(FindClaude(home), AppContext.BaseDirectory, configDirectory);
            // With the default profile, preserve Claude's normal global-config location.
            // Explicitly setting its usual credentials directory also relocates .claude.json.
            if (string.IsNullOrWhiteSpace(customConfigDirectory)) info.Environment.Remove("CLAUDE_CONFIG_DIR");
            return info;
        };
    }

    // An injected local process keeps protocol checks independent of native auth/network.
    internal ClaudeBridge(string configDirectory, Func<ProcessStartInfo> startInfoFactory, TimeSpan operationTimeout)
    {
        this.configDirectory = Path.GetFullPath(configDirectory);
        this.startInfoFactory = startInfoFactory;
        this.operationTimeout = operationTimeout;
    }

    public async Task<UsageSnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        await gate.WaitAsync(operation.Token);
        var accountMayHaveChanged = false;
        try
        {
            var revision = ReadAuthRevision();
            if (authRevision is not null && authRevision != revision)
            {
                accountMayHaveChanged = true;
                last = null;
                await StopAsync();
            }
            authRevision = revision;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(operation.Token);
            deadline.CancelAfter(operationTimeout);
            await EnsureStartedAsync(deadline.Token);
            var response = await RpcAsync(new { subtype = "get_usage", skip_behaviors = true }, deadline.Token);

            // A sign-out/account switch (or native token refresh) during this read
            // cannot leave the previous identity's quota in the compact indicator.
            var afterRead = ReadAuthRevision();
            if (afterRead != revision || afterRead == "unreadable")
            {
                authRevision = afterRead;
                last = null;
                await StopAsync();
                return Empty("account-changed", "Claude Code обновил вход. Проверим лимиты повторно.");
            }

            var snapshot = Normalize(response, DateTimeOffset.UtcNow);
            if (snapshot.Status == "ready")
            {
                last = snapshot;
                return snapshot;
            }
            if (snapshot.Status == "not-applicable")
            {
                last = null;
                return snapshot;
            }
            return last is { } cached
                ? cached with { Status = "cached", Message = snapshot.Message }
                : snapshot;
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            await StopAsync();
            throw;
        }
        catch (Exception error)
        {
            await StopAsync();
            var revision = ReadAuthRevision();
            if (authRevision != revision || revision == "unreadable")
            {
                authRevision = revision;
                accountMayHaveChanged = true;
                last = null;
            }
            var message = error is OperationCanceledException or TimeoutException
                ? "Claude Code не ответил. Повторим проверку лимитов автоматически."
                : "Не удалось прочитать лимиты Claude Code. Проверьте подключение и вход.";
            // Never display or persist raw native errors, credentials or protocol data.
            return last is { } cached ? cached with { Status = "cached", Message = message }
                : Empty(accountMayHaveChanged ? "account-changed" : error is FileNotFoundException ? "not-installed" : "error", message);
        }
        finally { gate.Release(); }
    }

    private string ReadAuthRevision()
    {
        try
        {
            var file = new FileInfo(Path.Combine(configDirectory, ".credentials.json"));
            return file.Exists ? $"{file.LastWriteTimeUtc.Ticks}:{file.Length}" : "missing";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // An unreadable identity must not share a previously authenticated cache.
            return "unreadable";
        }
    }

    private async Task EnsureStartedAsync(CancellationToken token)
    {
        if (connection is { } running && !running.Process.HasExited && running.Failure is null) return;
        await StopAsync();
        var process = new Process { StartInfo = startInfoFactory() };
        try
        {
            if (!process.Start()) throw new IOException("Native Claude client did not start.");
            var current = new Connection(process);
            connection = current;
            current.OutputTask = ReadOutputAsync(current);
            current.ErrorTask = DrainErrorsAsync(current);
            await RpcAsync(new { subtype = "initialize", hooks = new { }, sdkMcpServers = Array.Empty<string>() }, token);
        }
        catch
        {
            if (connection is null) process.Dispose();
            throw;
        }
    }

    internal static ProcessStartInfo CreateStartInfo(string executable, string workingDirectory, string configDirectory)
    {
        var info = new ProcessStartInfo(executable)
        {
            CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = workingDirectory,
        };
        foreach (var arg in new[]
        {
            "--print", "--verbose", "--input-format", "stream-json", "--output-format", "stream-json",
            "--safe-mode", "--setting-sources=", "--tools=", "--strict-mcp-config",
            "--mcp-config={\"mcpServers\":{}}", "--no-chrome", "--no-session-persistence",
        }) info.ArgumentList.Add(arg);
        info.Environment["CLAUDE_CONFIG_DIR"] = configDirectory;
        // The broad DISABLE_NONESSENTIAL_TRAFFIC switch also blocks the native
        // usage endpoint. Do not set or override that user's own policy here.
        info.Environment["DISABLE_TELEMETRY"] = "1";
        info.Environment["DISABLE_ERROR_REPORTING"] = "1";
        info.Environment["DISABLE_AUTOUPDATER"] = "1";
        foreach (var key in new[]
        {
            "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_BASE_URL", "CLAUDE_CODE_OAUTH_TOKEN",
            "CLAUDE_CODE_OAUTH_TOKEN_FILE_DESCRIPTOR", "CLAUDECODE", "CLAUDE_CODE_ENTRYPOINT",
            "CLAUDE_CODE_SESSION_ID", "CODEX_THREAD_ID", "CODEX_SESSION_ID", "OPENAI_API_KEY",
        }) info.Environment.Remove(key);
        return info;
    }

    private static string FindClaude(string home)
    {
        var standard = Path.Combine(home, ".local", "bin", "claude.exe");
        if (File.Exists(standard)) return standard;
        // Only a command-line executable is accepted; never launch Claude Desktop.
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(directory)) continue;
            try
            {
                var candidate = Path.GetFullPath(Path.Combine(directory.Trim('"'), "claude.exe"));
                if (File.Exists(candidate) && !candidate.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)) return candidate;
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { }
        }
        throw new FileNotFoundException("Native Claude Code CLI was not found.");
    }

    private async Task<JsonElement> RpcAsync(object request, CancellationToken token)
    {
        var current = connection ?? throw new IOException("Native Claude connection is closed.");
        if (current.Failure is not null) throw new IOException("Native Claude connection failed.");
        var id = "limits-" + Interlocked.Increment(ref requestId).ToString(CultureInfo.InvariantCulture);
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!current.Pending.TryAdd(id, completion)) throw new InvalidOperationException("Duplicate native request.");
        try
        {
            await SendAsync(current, new { type = "control_request", request_id = id, request }, token);
            var envelope = await completion.Task.WaitAsync(token);
            if (Text(envelope, "subtype") != "success") throw new IOException("Native usage control request was rejected.");
            if (!envelope.TryGetProperty("response", out var body) || body.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Native usage response body is missing.");
            return body.Clone();
        }
        finally
        {
            current.Pending.TryRemove(id, out _);
            // WaitAsync cancellation does not cancel its underlying completion.
            // Finish it here so a later pipe failure cannot leave an unobserved error.
            completion.TrySetCanceled();
        }
    }

    private async Task SendAsync<T>(Connection current, T message, CancellationToken token)
    {
        await sendGate.WaitAsync(token);
        try
        {
            await current.Process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message).AsMemory(), token);
            await current.Process.StandardInput.FlushAsync(token);
        }
        finally { sendGate.Release(); }
    }

    private async Task ReadOutputAsync(Connection current)
    {
        try
        {
            while (await current.Process.StandardOutput.ReadLineAsync(current.Stop.Token) is { } line)
            {
                if (line.Length > 4 * 1024 * 1024) throw new InvalidDataException("Native control line exceeded its bound.");
                JsonDocument document;
                try { document = JsonDocument.Parse(line); }
                catch (JsonException) { continue; } // A non-protocol diagnostic line is never retained.
                using (document)
                {
                    var message = document.RootElement;
                    if (message.ValueKind != JsonValueKind.Object) continue;
                    if (Text(message, "type") == "control_response" && message.TryGetProperty("response", out var response)
                        && response.ValueKind == JsonValueKind.Object && Text(response, "request_id") is { } id
                        && current.Pending.TryGetValue(id, out var pending))
                    {
                        pending.TrySetResult(response.Clone());
                    }
                    else if (Text(message, "type") == "control_request" && Text(message, "request_id") is { } serverId)
                    {
                        await SendAsync(current, new
                        {
                            type = "control_response", response = new
                            {
                                subtype = "error", request_id = serverId,
                                error = "Read-only limits widget: actions are not supported.",
                            },
                        }, current.Stop.Token);
                    }
                    // System/assistant/user/telemetry frames are discarded. The
                    // widget never sends a user frame or executes a model turn.
                }
            }
            Fail(current, new IOException("Native Claude output closed."));
        }
        catch (OperationCanceledException) when (current.Stop.IsCancellationRequested) { }
        catch (Exception error) { Fail(current, error); }
    }

    private static async Task DrainErrorsAsync(Connection current)
    {
        try
        {
            var buffer = new char[4096];
            while (await current.Process.StandardError.ReadAsync(buffer.AsMemory(), current.Stop.Token) > 0) { }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException) { }
    }

    private static void Fail(Connection current, Exception error)
    {
        current.Failure = error;
        foreach (var pending in current.Pending.Values) pending.TrySetException(new IOException("Native Claude connection closed."));
    }

    private async Task StopAsync()
    {
        if (connection is not { } current) return;
        connection = null;
        current.Stop.Cancel();
        Fail(current, new IOException("Native Claude connection stopped."));
        try { if (!current.Process.HasExited) current.Process.Kill(entireProcessTree: true); }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        try { await Task.WhenAll(current.OutputTask, current.ErrorTask).WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (Exception) { }
        current.Process.Dispose();
        current.Stop.Dispose();
    }

    public static UsageSnapshot Normalize(JsonElement response, DateTimeOffset fetchedAt)
    {
        if (response.ValueKind != JsonValueKind.Object) return Empty("unavailable", "Claude Code передал неполный ответ о лимитах.", fetchedAt);
        var plan = Text(response, "subscription_type");
        if (Boolean(response, "rate_limits_available") == false)
            return Empty("not-applicable", "Проверьте вход командой claude auth status. Если сессия истекла, выполните claude auth login.", fetchedAt, plan);
        if (Boolean(response, "rate_limits_available") != true || !response.TryGetProperty("rate_limits", out var limits)
            || limits.ValueKind != JsonValueKind.Object)
            return Empty("unavailable", "Claude Code пока не вернул значения лимитов. Проверим их автоматически.", fetchedAt, plan);

        var windows = new List<LimitWindow>();
        foreach (var item in new[]
        {
            (Key: "five_hour", Label: "5 часов", Minutes: 300),
            (Key: "seven_day", Label: "Неделя", Minutes: 10080),
            (Key: "seven_day_opus", Label: "Неделя · Opus", Minutes: 10080),
            (Key: "seven_day_sonnet", Label: "Неделя · Sonnet", Minutes: 10080),
            (Key: "seven_day_oauth_apps", Label: "Неделя · Claude Code", Minutes: 10080),
        })
        {
            if (limits.TryGetProperty(item.Key, out var window) && window.ValueKind == JsonValueKind.Object)
                windows.Add(ParseWindow("claude:" + item.Key, item.Label, item.Minutes, window));
        }
        if (limits.TryGetProperty("model_scoped", out var scoped) && scoped.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var window in scoped.EnumerateArray())
            {
                if (window.ValueKind != JsonValueKind.Object) continue;
                var name = Text(window, "display_name");
                if (string.IsNullOrWhiteSpace(name)) continue;
                name = new string(name.Where(character => !char.IsControl(character)).Take(60).ToArray()).Trim();
                if (name.Length == 0 || windows.Any(existing => existing.Label.Equals("Неделя · " + name, StringComparison.OrdinalIgnoreCase))) continue;
                windows.Add(ParseWindow("claude:model_scoped:" + index++, "Неделя · " + name, 10080, window));
            }
        }
        string? extra = null;
        if (limits.TryGetProperty("extra_usage", out var extraUsage) && extraUsage.ValueKind == JsonValueKind.Object
            && Boolean(extraUsage, "is_enabled") is { } extraEnabled)
            extra = extraEnabled ? "Доп. использование: включено" : "Доп. использование: выключено";
        var usable = windows.Any(window => window.RemainingPercent.HasValue);
        return new(fetchedAt, usable ? "ready" : "unavailable",
            usable ? null : "Claude Code не вернул значения лимитов.", plan, windows, extra);
    }

    private static LimitWindow ParseWindow(string id, string label, int minutes, JsonElement window)
    {
        var used = Number(window, "utilization");
        double? remaining = used is { } value && double.IsFinite(value) && value is >= 0 and <= 100 ? 100 - value : null;
        long? reset = null;
        var iso = Text(window, "resets_at");
        if (iso is not null && Regex.IsMatch(iso, @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:Z|[+-]\d{2}:\d{2})$")
            && DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out var stamp)
            && stamp.ToUnixTimeSeconds() is > 0 and < 253402300800) reset = stamp.ToUnixTimeSeconds();
        return new(id, label, remaining, reset, minutes);
    }

    private static UsageSnapshot Empty(string status, string message, DateTimeOffset? fetchedAt = null, string? plan = null)
        => new(fetchedAt ?? DateTimeOffset.UtcNow, status, message, plan, Array.Empty<LimitWindow>(), null);
    private static string? Text(JsonElement value, string name) => value.TryGetProperty(name, out var property)
        && property.ValueKind == JsonValueKind.String ? property.GetString() : null;
    private static double? Number(JsonElement value, string name) => value.TryGetProperty(name, out var property)
        && property.ValueKind == JsonValueKind.Number && property.TryGetDouble(out var result) ? result : null;
    private static bool? Boolean(JsonElement value, string name) => value.TryGetProperty(name, out var property)
        && property.ValueKind is JsonValueKind.True or JsonValueKind.False ? property.GetBoolean() : null;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        lifetime.Cancel();
        await gate.WaitAsync();
        try { await StopAsync(); }
        finally { gate.Release(); lifetime.Dispose(); }
    }

    private sealed class Connection
    {
        internal readonly Process Process;
        internal readonly CancellationTokenSource Stop = new();
        internal readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> Pending = new(StringComparer.Ordinal);
        internal Task OutputTask = Task.CompletedTask;
        internal Task ErrorTask = Task.CompletedTask;
        internal volatile Exception? Failure;
        internal Connection(Process process) => Process = process;
    }
}
