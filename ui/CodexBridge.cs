using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace CodexLimitsWidget;

// Uses only Codex's read-only account RPCs. OAuth remains inside the installed
// Codex CLI; the widget never reads, copies or persists an auth token/API key.
public sealed class CodexBridge : IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly string codexHome;
    private Process? process;
    private long requestId;
    private UsageSnapshot? last;
    private readonly CancellationTokenSource lifetime = new();
    private bool disposed;
    private string? authRevision;
    private bool authRevisionKnown;

    public CodexBridge()
    {
        codexHome = Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } home
            ? home : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
    }

    private string ReadAuthRevision()
    {
        try
        {
            var file = new FileInfo(Path.Combine(codexHome, "auth.json"));
            return file.Exists ? $"{file.LastWriteTimeUtc.Ticks}:{file.Length}" : "missing";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return "unreadable"; }
    }

    private bool InvalidateOnChange()
    {
        var revision = ReadAuthRevision();
        if (revision == authRevision && revision != "unreadable") return false;
        authRevision = revision;
        last = null;
        Stop();
        return true;
    }

    public async Task<UsageSnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        await gate.WaitAsync(operation.Token);
        var accountMayHaveChanged = false;
        try
        {
            // Observe metadata only, never the contents of the credential file.
            // Recreate the native auth client when Codex updates/removes it.
            var revision = ReadAuthRevision();
            if (authRevisionKnown && revision != authRevision)
            {
                accountMayHaveChanged = true;
                last = null;
                Stop();
            }
            authRevision = revision;
            authRevisionKnown = true;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(operation.Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            await EnsureStartedAsync(deadline.Token);
            var account = await RpcAsync("account/read", new { refreshToken = false }, deadline.Token);
            if (!account.TryGetProperty("account", out var identity) || identity.ValueKind != JsonValueKind.Object
                || Text(identity, "type") is not ("chatgpt" or "chatgptAuthTokens"))
            {
                last = null; // Never display a previous account's quota after sign-out.
                return new(DateTimeOffset.UtcNow, "signed-out", "Войдите через ChatGPT в приложении Codex", null,
                    Array.Empty<LimitWindow>(), null);
            }
            var response = await RpcAsync("account/rateLimits/read", null, deadline.Token);
            if (InvalidateOnChange())
                return new(DateTimeOffset.UtcNow, "account-changed", "Вход в Codex изменился. Проверим лимиты ещё раз.", null, Array.Empty<LimitWindow>(), null);
            var snapshot = Normalize(response, DateTimeOffset.UtcNow, Text(identity, "planType"));
            if (snapshot.Status == "ready") last = snapshot;
            else if (last is { } previous)
                return previous with { Status = "cached", Message = snapshot.Message };
            return snapshot;
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            Stop();
            accountMayHaveChanged |= InvalidateOnChange();
            string message = error is TimeoutException or OperationCanceledException
                ? "Сервис не ответил. Повторим обновление автоматически"
                : "Не удалось обновить лимиты. Проверьте подключение и вход в Codex";
            // No raw protocol/auth error is displayed or written to disk.
            return last is { } cached
                ? cached with { Status = "cached", Message = message }
                : new(DateTimeOffset.UtcNow, accountMayHaveChanged ? "account-changed" : "error", message, null,
                    Array.Empty<LimitWindow>(), null);
        }
        finally { gate.Release(); }
    }

    private async Task EnsureStartedAsync(CancellationToken token)
    {
        if (process is { HasExited: false }) return;
        Stop();
        var exe = await FindCodexAsync(token);
        var info = new ProcessStartInfo(exe)
        {
            CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = AppContext.BaseDirectory
        };
        foreach (var arg in new[] { "app-server", "--stdio", "-c", "analytics.enabled=false" }) info.ArgumentList.Add(arg);
        info.Environment["CODEX_HOME"] = codexHome;
        info.Environment["RUST_LOG"] = "error";
        foreach (var key in new[] { "CODEX_THREAD_ID", "CODEX_SESSION_ID", "OPENAI_API_KEY" }) info.Environment.Remove(key);
        process = new Process { StartInfo = info };
        // Drain stderr to avoid backpressure; never retain credential-bearing logs.
        process.ErrorDataReceived += (_, _) => { };
        if (!process.Start()) throw new IOException("Codex did not start");
        process.BeginErrorReadLine();
        await RpcAsync("initialize", new
        {
            clientInfo = new { name = "codex_limits_widget", title = "Codex Limits Widget", version = typeof(CodexBridge).Assembly.GetName().Version?.ToString(3) ?? "1.4.0" },
            capabilities = new { experimentalApi = false }
        }, token);
        await SendAsync(new { method = "initialized" }, token);
    }

    private static async Task<string> FindCodexAsync(CancellationToken token)
    {
        var script = "Get-AppxPackage -Name OpenAI.Codex | ForEach-Object { Join-Path $_.InstallLocation 'app\\resources\\codex.exe' }";
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "System32", "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-Command", script }) start.ArgumentList.Add(arg);
        using var discovery = Process.Start(start) ?? throw new IOException("Cannot locate Codex");
        var outputTask = discovery.StandardOutput.ReadToEndAsync(token);
        var errorTask = discovery.StandardError.ReadToEndAsync(token);
        try
        {
            await discovery.WaitForExitAsync(token);
            var output = await outputTask;
            await errorTask;
            var candidates = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var windowsApps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps")
                + Path.DirectorySeparatorChar;
            foreach (var raw in candidates)
            {
                var path = Path.GetFullPath(raw.Trim());
                if (path.StartsWith(windowsApps + "OpenAI.Codex_", StringComparison.OrdinalIgnoreCase)
                    && path.EndsWith(@"\app\resources\codex.exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path)) return path;
            }
            throw new FileNotFoundException("Installed Codex CLI not found");
        }
        finally { if (!discovery.HasExited) discovery.Kill(true); }
    }

    private Task SendAsync<T>(T value, CancellationToken token) => process!.StandardInput.WriteLineAsync(
        JsonSerializer.Serialize(value).AsMemory(), token);

    private async Task<JsonElement> RpcAsync(string method, object? parameters, CancellationToken token)
    {
        var id = ++requestId;
        await SendAsync(new { id, method, @params = parameters }, token);
        await process!.StandardInput.FlushAsync(token);
        while (true)
        {
            var line = await process.StandardOutput.ReadLineAsync(token);
            if (line is null) throw new IOException("Codex app server closed");
            using var document = JsonDocument.Parse(line);
            var message = document.RootElement;
            if (message.TryGetProperty("id", out var responseId) && responseId.ValueKind == JsonValueKind.Number
                && responseId.TryGetInt64(out var number) && number == id && !message.TryGetProperty("method", out _))
            {
                if (message.TryGetProperty("error", out _)) throw new IOException("Account RPC rejected");
                return message.GetProperty("result").Clone();
            }
            if (message.TryGetProperty("id", out var serverId) && message.TryGetProperty("method", out _))
            {
                // Explicitly decline server-side prompts/requests. This client
                // cannot create chats, run tools, reset quotas or perform login.
                await SendAsync(new { id = serverId.Clone(), error = new { code = -32601, message = "Read-only limits widget" } }, token);
                await process.StandardInput.FlushAsync(token);
            }
        }
    }

    public static UsageSnapshot Normalize(JsonElement response, DateTimeOffset fetchedAt, string? plan)
    {
        if (response.ValueKind != JsonValueKind.Object)
            return new(fetchedAt, "unavailable", "Codex вернул неполные данные.", plan, Array.Empty<LimitWindow>(), null);
        var windows = new List<LimitWindow>();
        var credits = new List<string>();
        var buckets = new List<(string Id, JsonElement Value)>();
        if (response.TryGetProperty("rateLimitsByLimitId", out var many) && many.ValueKind == JsonValueKind.Object)
            buckets.AddRange(many.EnumerateObject().Where(x => x.Value.ValueKind == JsonValueKind.Object).Select(x => (x.Name, x.Value)));
        if (buckets.Count == 0 && response.TryGetProperty("rateLimits", out var one) && one.ValueKind == JsonValueKind.Object)
            buckets.Add((Text(one, "limitId") ?? "codex", one));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, bucket) in buckets.OrderBy(x => x.Id == "codex" ? 0 : 1).ThenBy(x => x.Id))
        {
            plan ??= Text(bucket, "planType");
            var bucketName = Text(bucket, "limitName") ?? (id == "codex" ? "Codex" : id);
            foreach (var key in new[] { "primary", "secondary" })
            {
                if (!bucket.TryGetProperty(key, out var win) || win.ValueKind != JsonValueKind.Object) continue;
                var duration = Number(win, "windowDurationMins") is { } minutes && minutes > 0 && minutes <= int.MaxValue ? (int)minutes : (int?)null;
                var used = Number(win, "usedPercent");
                double? remaining = used is { } percent && double.IsFinite(percent) && percent >= 0 ? Math.Clamp(100 - percent, 0, 100) : null;
                var reset = Number(win, "resetsAt") is { } epoch && epoch > 0 && epoch < 253402300800 ? (long)epoch : (long?)null;
                var signature = $"{id}:{duration}:{used}:{reset}";
                if (!seen.Add(signature)) continue;
                var label = duration switch
                {
                    10080 => "Неделя", 300 => "5 часов", 1440 => "Сутки", 60 => "1 час",
                    > 0 when duration % 1440 == 0 => $"{duration / 1440} дн.",
                    > 0 when duration % 60 == 0 => $"{duration / 60} ч.",
                    > 0 => $"{duration} мин.", _ => key == "primary" ? "Основной лимит" : "Дополнительный лимит"
                };
                if (id != "codex") label = bucketName + " · " + label;
                windows.Add(new(id + ":" + key, label, remaining, reset, duration));
            }
            if (bucket.TryGetProperty("credits", out var credit) && credit.ValueKind == JsonValueKind.Object)
            {
                if (Boolean(credit, "unlimited") == true) credits.Add("Кредиты: без ограничений");
                else if (Text(credit, "balance") is { } balance && balance.Length <= 30)
                    credits.Add((id == "codex" ? "Доп. кредиты: " : bucketName + ": ") + balance);
            }
        }
        if (response.TryGetProperty("rateLimitResetCredits", out var resets) && resets.ValueKind == JsonValueKind.Object
            && Number(resets, "availableCount") is { } count && count >= 0)
            credits.Add("Доступных сбросов: " + count.ToString("0", CultureInfo.InvariantCulture));
        var usable = windows.Any(window => window.RemainingPercent.HasValue);
        return new(fetchedAt, usable ? "ready" : "unavailable",
            usable ? null : "Codex не вернул значения лимитов.", plan, windows,
            credits.Count > 0 ? string.Join("  ·  ", credits.Distinct()) : null);
    }

    private static string? Text(JsonElement value, string name) => value.TryGetProperty(name, out var property)
        && property.ValueKind == JsonValueKind.String ? property.GetString() : null;
    private static double? Number(JsonElement value, string name) => value.TryGetProperty(name, out var property)
        && property.ValueKind == JsonValueKind.Number && property.TryGetDouble(out var number) ? number : null;
    private static bool? Boolean(JsonElement value, string name) => value.TryGetProperty(name, out var property)
        && property.ValueKind is JsonValueKind.True or JsonValueKind.False ? property.GetBoolean() : null;

    private void Stop()
    {
        if (process is not { } current) return;
        process = null;
        try { if (!current.HasExited) current.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        current.Dispose();
    }
    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        lifetime.Cancel();
        await gate.WaitAsync();
        try { Stop(); }
        finally { gate.Release(); }
    }
}
