using System.Text.Json;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace CodexLimitsWidget;

public partial class MainWindow
{
    private TaskbarHost? _taskbar;
    private bool _taskbarRequested;
    private readonly Forms.ToolStripMenuItem _taskbarMenu;
    private readonly Forms.ToolStripMenuItem _desktopMenu;
    private string? _trayIconKey;
    private bool _taskbarPressBlocked;
    private FrameworkElement DetailsAnchor => _taskbarRequested && _taskbar?.IsAttached == true
        ? _showApi ? _taskbar.View.ApiAnchor : _showClaude ? _taskbar.View.ClaudeAnchor : _taskbar.View.CodexAnchor : MiniButton;

    private void SetDisplayMode(bool taskbar)
    {
        CloseDetails();
        _taskbarRequested = taskbar;
        ApplyDisplayMode();
        SaveSoon();
    }

    private void ApplyDisplayMode()
    {
        _taskbarMenu.Checked = _taskbarRequested;
        _desktopMenu.Checked = !_taskbarRequested;
        if (_taskbarRequested)
        {
            MiniButton.Visibility = Visibility.Collapsed;
            // Keep the transparent owner loaded so its existing native Popup can be reused.
            Show();
            if (_taskbar is null)
            {
                _taskbar = new TaskbarHost(this);
                _taskbar.View.PreviewMouseLeftButtonDown += (_, _) =>
                {
                    _taskbarPressBlocked = _closedByMiniPress && Stopwatch.GetElapsedTime(_popupClosedStamp) < TimeSpan.FromMilliseconds(300);
                    _closedByMiniPress = false;
                };
                _taskbar.View.OpenDetailsRequested += (_, _) => InvokeTaskbarIndicator();
                _taskbar.View.ApiRequested += (_,_) => InvokeApiIndicator();
                _taskbar.View.ClaudeDetailsRequested += (_, _) => InvokeTaskbarIndicator(true);
                _taskbar.View.MouseRightButtonUp += (_, args) =>
                {
                    args.Handled = true;
                    _tray.ContextMenuStrip?.Show(Forms.Cursor.Position);
                };
                _taskbar.StateChanged += (_, _) =>
                {
                    CloseDetails();
                    DetailsPopup.PlacementTarget = DetailsAnchor;
                    _taskbarMenu.ToolTipText = _taskbar.Status;
                    UpdateMiniPresentation();
                    UpdateClaudePresentation();
                };
            }
            _taskbar.Enabled = true;
            DetailsPopup.PlacementTarget = DetailsAnchor;
        }
        else
        {
            if (_taskbar is not null) _taskbar.Enabled = false;
            MiniButton.Visibility = Visibility.Visible;
            DetailsPopup.PlacementTarget = MiniButton;
            Show();
            ClampToWorkArea();
        }
        UpdateClaudePresentation();
    }

    private void InvokeTaskbarIndicator(bool claude = false)
    {
        var blocked = _taskbarPressBlocked || (_closedByMiniPress && Stopwatch.GetElapsedTime(_popupClosedStamp) < TimeSpan.FromMilliseconds(300));
        _taskbarPressBlocked = false;
        _closedByMiniPress = false;
        if (blocked && !_showApi && _showClaude == claude) return;
        if (_showApi || _showClaude != claude) { SelectProvider(claude); ShowDetails(); }
        else ToggleDetails();
    }

    private void UpdateTrayPresentation(double? trusted)
    {
        if (_exit || _tray is null) return;
        var theme = Palette.Light;
        if (_taskbar is { } taskbar) taskbar.View.UseLightTheme = theme;
        var size = TrayIconRenderer.GetNativeIconSize();
        var attached = _taskbarRequested && _taskbar?.IsAttached == true;
        var key = attached ? "launcher" : TrayIconRenderer.FormatRemaining(trusted) + ":" + theme + ":" + size;
        if (_trayIconKey != key)
        {
            var icon = attached ? CreateTrayIcon() : TrayIconRenderer.Render(trusted, theme, size);
            var previous = _tray.Icon;
            _tray.Icon = icon;
            previous?.Dispose();
            _trayIconKey = key;
        }
        var selected = MiniIndicator.SelectWindow(_snapshot?.Windows);
        var tooltip = "Codex · " + (selected?.Label ?? "лимиты") + " · " + MiniPercentText + " осталось\n" +
            (selected is null ? "Нажмите для подробностей" : new LimitCard(selected, _now, _stale).CountdownText);
        _tray.Text = tooltip.Length <= 63 ? tooltip : tooltip[..63];
    }

    private async Task RunTaskbarChecksAsync(string path)
    {
        var checks = new List<object>();
        var failed = 0;
        void Check(string name, bool passed) { checks.Add(new { name, passed }); if (!passed) failed++; }
        var bar = new Rect(0, 1392, 2560, 48);
        var tray = new Rect(2243, 1392, 317, 48);
        Check("layout preserves margins at normal DPI", TaskbarHost.PlaceInGap(bar, tray, 671, 1) is { Left: 2159, Width: 76, Height: 28 });
        Check("layout refuses overlap with app buttons", TaskbarHost.PlaceInGap(bar, tray, 2150, 1) is null);
        Check("layout refuses hidden auto-hide strip", TaskbarHost.PlaceInGap(new Rect(0, 1438, 2560, 2), tray, 671, 1) is null);
        Check("layout scales for high DPI", TaskbarHost.PlaceInGap(bar, tray, 671, 1.5) is { Width: 114, Height: 42 });
        Check("layout supports negative monitor origin", TaskbarHost.PlaceInGap(new Rect(-2560, 0, 2560, 48), new Rect(-317, 0, 317, 48), -1800, 1) is { Left: -401 });
        Check("layout refuses vertical taskbar", TaskbarHost.PlaceInGap(new Rect(0, 0, 48, 1440), tray, 0, 1) is null);
        Check("combined layout reserves full block without overlap", TaskbarHost.Fit(bar, tray, 671, 1, out var compact) is { Width: 236, Left: 1999 } && !compact);
        Check("narrow space keeps three rings", TaskbarHost.Fit(bar, tray, 2080, 1, out compact) is { Width: 96 } && compact);
        Check("no collision at very small gaps", TaskbarHost.Fit(bar, tray, 2140, 1, out _) is null);
        Check("taskbar child is attached", _taskbar?.IsAttached == true);
        Check("actual native parent is Explorer taskbar", _taskbar is { IsAttached: true } host
            && TaskbarHost.Native.GetParent(host.Handle) == host.ParentHandle);
        Check("desktop mini is hidden in taskbar mode", MiniButton.Visibility == Visibility.Collapsed);
        Check("main auxiliary window is excluded from Alt+Tab", AuxiliaryWindowPolicy.IsToolWindow(new WindowInteropHelper(this).Handle));
        Check("Claude tray registration stays stable while attached", _claudeTray.Visible);
        if (_taskbar?.IsAttached == true)
        {
            CloseDetails();
            _taskbar.View.CodexAnchor.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Task.Delay(180);
            Check("taskbar routed click opens real details Popup", DetailsPopup.IsOpen && Math.Abs(DetailsSurface.ActualWidth - PopupWidth) <= 1);
            Check("only Codex tab is highlighted", TaskbarCombinedView.GetIsActive(_taskbar.View.CodexAnchor)
                && !TaskbarCombinedView.GetIsActive(_taskbar.View.ClaudeAnchor) && !TaskbarCombinedView.GetIsActive(_taskbar.View.ApiAnchor));
            var popup = (HwndSource?)PresentationSource.FromVisual(DetailsSurface);
            Check("details Popup is excluded from Alt+Tab", popup is not null && AuxiliaryWindowPolicy.IsToolWindow(popup.Handle));
            Check("details is a separate top-level HWND", popup is not null && TaskbarHost.Native.GetParent(popup.Handle) != _taskbar.ParentHandle);
            var work = GetCurrentWorkArea();
            var matrix = PresentationSource.FromVisual(DetailsAnchor)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
            var topLeft = matrix.Transform(DetailsSurface.PointToScreen(new Point()));
            Check("details fits monitor work area", work.Contains(new Rect(topLeft, new Size(DetailsSurface.ActualWidth, DetailsSurface.ActualHeight))));
            var prefix = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
            CaptureVisual(_taskbar.View, prefix + ".selected.png");
            CaptureVisual(DetailsSurface, prefix + ".details.png");
            var originalTheme = Palette.Light;
            var initialHandle = _taskbar.Handle;
            ChangeTheme(!originalTheme);
            await Task.Delay(90);
            Check("theme switch updates the open popup", DetailsPopup.IsOpen && DetailsSurface.Background == Application.Current.Resources["WindowBrush"]
                && UpdatedLabel.Foreground == Palette.Muted && _taskbar.View.UseLightTheme != originalTheme);
            CaptureVisual(DetailsSurface,prefix + ".alternate.png");
            ChangeTheme(originalTheme);
            await Task.Delay(80);
            Check("theme switch keeps taskbar child", _taskbar.Handle == initialHandle && DetailsPopup.IsOpen);
            CloseDetails();
            _taskbar.View.ClaudeAnchor.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Task.Delay(100);
            Check("Claude ring opens Claude details", DetailsPopup.IsOpen && _showClaude && ProviderTitle == "Claude");
            Check("Claude details include five-hour and weekly windows", Cards.Any(card => card.Id == "claude:five_hour") && Cards.Any(card => card.Id == "claude:seven_day"));
            Check("Claude details use the Claude ring anchor", ReferenceEquals(DetailsPopup.PlacementTarget, _taskbar.View.ClaudeAnchor));
            if (PresentationSource.FromVisual(DetailsSurface) is HwndSource claudePopup)
                Check("Claude details remain excluded from Alt+Tab", AuxiliaryWindowPolicy.IsToolWindow(claudePopup.Handle));
            CaptureVisual(DetailsSurface, prefix + ".claude-details.png");
            CloseDetails();
            _taskbar.View.ApiAnchor.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Task.Delay(120);
            Check("API opens separately and anchors to the third indicator", _showApi && DetailsPopup.IsOpen && ReferenceEquals(DetailsPopup.PlacementTarget,_taskbar.View.ApiAnchor));
            Check("API hides quota controls and shows balance", ApiPanel.IsVisible && !CardsScroll.IsVisible && ApiValue.Text == ApiAmount);
            Check("API has a distinct selection", TaskbarCombinedView.GetIsActive(_taskbar.View.ApiAnchor)
                && !TaskbarCombinedView.GetIsActive(_taskbar.View.ClaudeAnchor) && !TaskbarCombinedView.GetIsActive(_taskbar.View.CodexAnchor));
            CaptureVisual(DetailsSurface, prefix + ".api.png");
            _taskbar.View.ApiAnchor.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check("API closes on second click", !DetailsPopup.IsOpen);
            await Task.Delay(100);
            Check("closing popup clears the highlight", _taskbar.View.ActiveButton is null);
            CaptureVisual(_taskbar.View, prefix + ".indicator.png");
            _taskbar.View.ApiAnchor.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            _taskbar.View.CodexAnchor.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Task.Delay(80);
            Check("API to Codex without losing the anchor", DetailsPopup.IsOpen && !ApiPanel.IsVisible && CardsScroll.IsVisible
                && !_showApi && !_showClaude && ReferenceEquals(DetailsPopup.PlacementTarget,_taskbar.View.CodexAnchor));
            _taskbar.View.ClaudeAnchor.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Task.Delay(80);
            Check("direct Codex to Claude switch",DetailsPopup.IsOpen && _showClaude && Cards.All(card=>card.Id.StartsWith("claude:")));
            _taskbar.View.ApiAnchor.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Task.Delay(80);
            Check("direct Claude to API switch",DetailsPopup.IsOpen && _showApi && ApiPanel.IsVisible && !CardsScroll.IsVisible);
            SelectProvider(true);
            var originalClaude = _claudeSnapshot;
            var now = DateTimeOffset.UtcNow;
            ApplyClaudeSnapshot(new UsageSnapshot(now, "ready", null, "TEST", new[] {
                new LimitWindow("claude:five_hour", "5 часов", 23, now.ToUnixTimeSeconds() + 3600, 300),
                new LimitWindow("claude:seven_day", "Неделя", 87, now.ToUnixTimeSeconds() + 86400, 10080) }, null));
            Check("Claude mini shows five-hour percentage independently of weekly", ClaudePercentText == "23%");
            ApplyClaudeSnapshot(new UsageSnapshot(now, "ready", null, "TEST", new[] {
                new LimitWindow("claude:seven_day", "Неделя", 87, now.ToUnixTimeSeconds() + 86400, 10080) }, null));
            Check("missing five-hour window never substitutes weekly percentage", ClaudePercentText == "—");
            if (originalClaude is not null) ApplyClaudeSnapshot(originalClaude);
            CloseDetails();
            SelectProvider(false);
            _taskbar.View.CodexAnchor.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Task.Delay(50);
            Check("second click can open details again", DetailsPopup.IsOpen);
            CloseDetails();
            _closedByMiniPress = true;
            _popupClosedStamp = Stopwatch.GetTimestamp();
            _taskbar.View.CodexAnchor.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check("same press after outside-capture close cannot reopen details", !DetailsPopup.IsOpen);
            _taskbar.View.CodexAnchor.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check("suppression is cleared for the next invocation", DetailsPopup.IsOpen);
            CloseDetails();
            var previousHandle = _taskbar.Handle;
            SetDisplayMode(false);
            await Task.Delay(70);
            Check("desktop mode removes only our native child", !_taskbar.IsAttached && !TaskbarHost.Native.IsWindow(previousHandle));
            Check("desktop mode restores original circle", MiniButton.Visibility == Visibility.Visible && IsVisible);
            Check("desktop mini remains excluded from Alt+Tab", AuxiliaryWindowPolicy.IsToolWindow(new WindowInteropHelper(this).Handle));
            SetDisplayMode(true);
            for (var attempt = 0; attempt < 20 && !_taskbar.IsAttached; attempt++) await Task.Delay(150);
            Check("taskbar mode reattaches without app restart", _taskbar.IsAttached && TaskbarHost.Native.GetParent(_taskbar.Handle) == _taskbar.ParentHandle);
            _taskbar.Enabled = false;
            Check("temporary hide removes taskbar child", !_taskbar.IsAttached && _taskbar.Handle == 0);
            RestoreWidget();
            for (var attempt = 0; attempt < 20 && !_taskbar.IsAttached; attempt++) await Task.Delay(150);
            Check("tray restore reconnects indicator", _taskbar.IsAttached);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        WriteCaptureReceipt(Path.ChangeExtension(path, ".usage.json"), _taskbar?.View.ActualWidth ?? 0, _taskbar?.View.ActualHeight ?? 0, false);
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            scope = "Live native HWND parenting and own WPF routed click; no physical pointer input was simulated.",
            passed = checks.Count - failed, failed, checks, hostStatus = _taskbar?.Status, probeStatus = _taskbar?.ProbeStatus,
            childHwnd = $"0x{_taskbar?.Handle:X}", parentHwnd = $"0x{_taskbar?.ParentHandle:X}",
            miniPercent = MiniPercentText, apiAmount = ApiAmount, apiStamp = ApiStamp,
            claudePercent = ClaudePercentText, claudeStatus = _claudeSnapshot?.Status,
            claudeWindows = _claudeSnapshot?.Windows.Select(window => new { window.Id, window.RemainingPercent, window.ResetAtUnix }),
        }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
