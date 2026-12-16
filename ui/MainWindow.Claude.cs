using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace CodexLimitsWidget;

public partial class MainWindow
{
    private readonly ClaudeBridge _claudeBridge = new();
    private readonly Forms.NotifyIcon _claudeTray = new();
    private UsageSnapshot? _claudeSnapshot;
    private bool _showClaude;
    private bool _claudeStale;
    private bool _claudeRefreshing;
    private string? _claudeFailure;
    private string? _claudeTrayKey;
    private DateTimeOffset _claudeNextManualRefresh;
    private Geometry _claudeArc = Geometry.Empty;
    private double? _claudeRenderedPercent;
    public Geometry ClaudeArc => _claudeArc;
    public string ClaudePercentText { get; private set; } = "—";
    public string ClaudeToolTip { get; private set; } = "Claude · 5 часов\nПодключаемся…";
    public string ClaudeAccessibleName { get; private set; } = "Claude, остаток лимита на 5 часов. Открыть подробности";
    private string ClaudeStatusText => _claudeRefreshing ? "Обновляем…" : _claudeStale ? "Последние данные · нет связи"
        : _claudeFailure is not null ? "Лимиты недоступны" : _claudeSnapshot is null ? "Подключаемся…" : "Данные получены";

    private void InitializeClaudePresentation(Forms.ContextMenuStrip menu)
    {
        _claudeTray.Text = "Claude · лимит на 5 часов";
        _claudeTray.Icon = TrayIconRenderer.Render(null, Palette.Light);
        _claudeTray.ContextMenuStrip = menu;
        _claudeTray.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left) Dispatcher.Invoke(() => OpenProviderDetails(true));
        };
        UpdateClaudePresentation();
    }

    private void SelectProvider(bool claude)
    {
        if (!_showApi && _showClaude == claude) return;
        _showApi = false;
        CloseDetails();
        _showClaude = claude;
        DetailsPopup.PlacementTarget = DetailsAnchor;
        RebuildDisplayedCards();
        Notify("");
    }

    private void OpenProviderDetails(bool claude)
    {
        SelectProvider(claude);
        RestoreWidget();
        ShowDetails();
    }

    private void RebuildDisplayedCards()
    {
        Cards.Clear();
        if (DisplaySnapshot is not { } snapshot) return;
        foreach (var window in snapshot.Windows) Cards.Add(new LimitCard(window, _now, DisplayStale));
    }

    private Task RefreshSelectedAsync(bool manual) => _showApi ? ReadApiAsync(manual && (!_sync || _needsLogin)) : _showClaude ? RefreshClaudeAsync(manual) : RefreshAsync(manual);

    private async Task InitializeClaudeAsync()
    {
        if (App.ClaudeFixturePath is { } fixture)
        {
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(fixture));
            ApplyClaudeSnapshot(ClaudeBridge.Normalize(document.RootElement, DateTimeOffset.UtcNow));
            return;
        }
        if (App.IsTestRun && App.TaskbarCheckPath is null) return;
        await RefreshClaudeAsync(false);
    }

    private async Task RefreshClaudeAsync(bool manual)
    {
        if (_exit || App.ClaudeFixturePath is not null || (App.IsTestRun && App.TaskbarCheckPath is null)
            || _claudeRefreshing || (manual && _now < _claudeNextManualRefresh)) return;
        _claudeRefreshing = true;
        _claudeNextManualRefresh = DateTimeOffset.UtcNow.AddSeconds(10);
        if (_showClaude) Notify(nameof(CanRefresh), nameof(StatusText), nameof(UpdateLabel), nameof(RefreshTip));
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(35));
            var snapshot = await Task.Run(() => _claudeBridge.ReadAsync(timeout.Token), timeout.Token);
            if (!_lifetime.IsCancellationRequested) ApplyClaudeSnapshot(snapshot);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception)
        {
            _claudeStale = _claudeSnapshot is not null;
            _claudeFailure = "Не удалось получить лимиты из Claude Code. Повторим через минуту.";
        }
        finally
        {
            _claudeRefreshing = false;
            _now = DateTimeOffset.UtcNow;
            UpdateClaudePresentation();
            if (_showClaude) Notify("");
        }
    }

    private void ApplyClaudeSnapshot(UsageSnapshot snapshot)
    {
        _claudeSnapshot = snapshot;
        _claudeStale = snapshot.Status is "cached" or "offline" or "error";
        _claudeFailure = snapshot.Status is "ready" or "ok" or "success" ? null
            : snapshot.Message ?? "Claude Code пока не вернул значения лимитов.";
        if (_showClaude) RebuildDisplayedCards();
        UpdateClaudePresentation();
        if (_showClaude) Notify("");
    }

    private void UpdateClaudePresentation()
    {
        // A missing 5-hour quota never falls back to a weekly quota in the compact indicator.
        var fiveHour = _claudeSnapshot?.Windows.FirstOrDefault(window => window.Id == "claude:five_hour");
        var single = _claudeSnapshot is { } snapshot
            ? snapshot with { Windows = fiveHour is null ? Array.Empty<LimitWindow>() : new[] { fiveHour } } : null;
        var trusted = MiniIndicator.TrustedPercent(single, _claudeStale, _claudeFailure is not null, _now);
        ClaudePercentText = MiniIndicator.PercentLabel(trusted);
        if (_claudeRenderedPercent != trusted)
        {
            _claudeRenderedPercent = trusted;
            _claudeArc = MiniIndicator.Arc(trusted);
            Notify(nameof(ClaudeArc));
        }
        var detail = fiveHour is null ? _claudeFailure ?? "Значение пока недоступно"
            : new LimitCard(fiveHour, _now, _claudeStale).CountdownText;
        ClaudeToolTip = "Claude · 5 часов\n" + (trusted is null ? "Свежие данные недоступны" : "Осталось " + ClaudePercentText) + "\n" + detail + "\nНеделя — по клику";
        ClaudeAccessibleName = "Claude, остаток лимита на 5 часов: " + ClaudePercentText + ". Открыть 5-часовой и недельный лимиты";
        Notify(nameof(ClaudePercentText), nameof(ClaudeToolTip), nameof(ClaudeAccessibleName));
        if (_exit || _claudeTray.Icon is null) return;
        var theme = Palette.Light;
        var size = TrayIconRenderer.GetNativeIconSize();
        var key = TrayIconRenderer.FormatRemaining(trusted) + ":" + theme + ":" + size;
        if (_claudeTrayKey != key)
        {
            var previous = _claudeTray.Icon;
            _claudeTray.Icon = TrayIconRenderer.Render(trusted, theme, size);
            previous?.Dispose();
            _claudeTrayKey = key;
        }
        var tooltip = "Claude · 5 ч · " + ClaudePercentText + " осталось\n" + detail;
        _claudeTray.Text = tooltip.Length <= 63 ? tooltip : tooltip[..63];
        // Keep registration stable: hiding/showing a pinned notification icon
        // changes TrayNotifyWnd's width and could make taskbar attach/detach loop.
        // Windows controls whether this icon is pinned or stays in its overflow.
        _claudeTray.Visible = true;
    }
}
