using System.Text.Json;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace CodexLimitsWidget;

public partial class MainWindow
{
    private async Task RunInteractionChecksAsync(string path)
    {
        var checks = new List<object>();
        var failures = 0;
        void Check(string name, bool passed)
        {
            checks.Add(new { name, passed });
            if (!passed) failures++;
        }
        CloseDetails();
        await Task.Delay(70);
        Check("mini starts as a 72x72 window", ActualWidth == 72 && ActualHeight == 72 && !DetailsPopup.IsOpen);
        Check("desktop mini is excluded from Alt+Tab", AuxiliaryWindowPolicy.IsToolWindow(new System.Windows.Interop.WindowInteropHelper(this).Handle));
        Check("popup uses native outside-capture dismissal", !DetailsPopup.StaysOpen);
        MiniButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Task.Delay(100);
        Check("real WPF routed click opens details", DetailsPopup.IsOpen && Math.Abs(DetailsSurface.ActualWidth - PopupWidth) <= 1);
        Check("details Popup is excluded from Alt+Tab", PresentationSource.FromVisual(DetailsSurface) is System.Windows.Interop.HwndSource detailsSource && AuxiliaryWindowPolicy.IsToolWindow(detailsSource.Handle));
        Check("opening details does not resize the mini window", ActualWidth == 72 && ActualHeight == 72);
        var source = PresentationSource.FromVisual(DetailsSurface);
        if (source is not null)
        {
            var escape = new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            DetailsSurface.RaiseEvent(escape);
        }
        Check("real WPF routed Escape closes details", !DetailsPopup.IsOpen);

        MiniButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Task.Delay(70);
        Mouse.Capture(MiniButton, CaptureMode.SubTree);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Input);
        Check("WPF mouse capture moving outside popup closes it", !DetailsPopup.IsOpen);
        Mouse.Capture(null);
        CloseDetails();

        var gesture = new MiniPointerGesture();
        gesture.Down(new Point(36, 36));
        Check("sub-threshold pointer jitter stays a click",
            !gesture.Move(new Point(37, 37), SystemParameters.MinimumHorizontalDragDistance, SystemParameters.MinimumVerticalDragDistance) && gesture.Up());
        gesture.Down(new Point(36, 36));
        var drag = gesture.Move(new Point(36 + SystemParameters.MinimumHorizontalDragDistance + 1, 36),
            SystemParameters.MinimumHorizontalDragDistance, SystemParameters.MinimumVerticalDragDistance);
        var shouldClick = gesture.Up();
        if (shouldClick) ToggleDetails();
        Check("threshold drag is classified and cannot open details on release", drag && !shouldClick && !DetailsPopup.IsOpen);
        Check("gesture ends cleanly after release", !gesture.IsDown && !gesture.IsDragging);

        Check("zero percent has no arc", MiniIndicator.Arc(0).IsEmpty());
        Check("one percent is a nonempty small arc", !MiniIndicator.Arc(1).IsEmpty() && MiniIndicator.Arc(1).Bounds.Width < 4);
        Check("41 percent uses a partial stream arc", MiniIndicator.Arc(41) is StreamGeometry && !MiniIndicator.Arc(41).IsEmpty());
        Check("100 percent is an exact closed circle", MiniIndicator.Arc(100) is EllipseGeometry full && full.Bounds.Width == 58 && full.Bounds.Height == 58);
        Check("fractional percent is retained in arc and label", !MiniIndicator.Arc(0.5).IsEmpty() && MiniIndicator.PercentLabel(0.5) == "<1%");
        Check("empty data shows a dash", MiniIndicator.PercentLabel(null) == "—");
        Check("circle geometry excludes square corners", !MiniIndicator.HitCircle(new Point(0, 0)) && MiniIndicator.HitCircle(new Point(36, 36)));
        Check("actual WPF mini visual excludes square corners", MiniRoot.InputHitTest(new Point(0, 0)) is null);

        var now = DateTimeOffset.UtcNow;
        var weekly = new LimitWindow("codex:weekly", "Неделя", 41, now.ToUnixTimeSeconds() + 3600, 10080);
        var shortWindow = new LimitWindow("codex:five", "5 ч", 82, now.ToUnixTimeSeconds() + 600, 300);
        var modelWindow = new LimitWindow("model:other", "Другой лимит", 1, now.ToUnixTimeSeconds() + 600, 300);
        var snapshot = new UsageSnapshot(now, "ready", null, "TEST", new[] { modelWindow, shortWindow, weekly }, null);
        Check("Codex weekly is selected before other known quotas", MiniIndicator.SelectWindow(snapshot.Windows)?.Id == weekly.Id);
        Check("fresh weekly percentage is shown", MiniIndicator.TrustedPercent(snapshot, false, false, now) == 41);
        Check("cached and failed data are hidden in mini", MiniIndicator.TrustedPercent(snapshot, true, false, now) is null && MiniIndicator.TrustedPercent(snapshot, false, true, now) is null);
        Check("expired quota is hidden in mini", MiniIndicator.TrustedPercent(snapshot, false, false, now.AddHours(2)) is null);
        var placement = PlaceDetails(new Size(PopupWidth, 400), new Size(72, 72), new Point())[0].Point;
        var matrix = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var origin = matrix.Transform(MiniButton.PointToScreen(new Point()));
        var popupRect = new Rect(origin.X + placement.X, origin.Y + placement.Y, PopupWidth, 400);
        Check("details placement is clamped to work area", GetCurrentWorkArea().Contains(popupRect));

        var previousClaude = _claudeSnapshot;
        var codexPercentBefore = MiniPercentText;
        ApplyClaudeSnapshot(new UsageSnapshot(now, "ready", null, "TEST", new[] {
            new LimitWindow("claude:five_hour", "5 часов", 19, now.ToUnixTimeSeconds() + 3600, 300),
            new LimitWindow("claude:seven_day", "Неделя", 73, now.ToUnixTimeSeconds() + 86400, 10080) }, null));
        OpenProviderDetails(true);
        await Task.Delay(100);
        Check("Claude details select their own provider and plan", DetailsPopup.IsOpen && ProviderTitle == "Claude" && PlanLabel == "TEST");
        Check("Claude details include both quota windows", Cards.Count == 2 && Cards.Any(card => card.Id == "claude:five_hour") && Cards.Any(card => card.Id == "claude:seven_day"));
        Check("Claude mini uses five-hour quota instead of weekly", ClaudePercentText == "19%");
        Check("Claude selection preserves independent Codex mini", MiniPercentText == codexPercentBefore);
        Check("Claude popup has native Alt+Tab exclusion", PresentationSource.FromVisual(DetailsSurface) is System.Windows.Interop.HwndSource claudeSource && AuxiliaryWindowPolicy.IsToolWindow(claudeSource.Handle));
        ApplyClaudeSnapshot(new UsageSnapshot(now, "ready", null, "TEST", new[] {
            new LimitWindow("claude:seven_day", "Неделя", 73, now.ToUnixTimeSeconds() + 86400, 10080) }, null));
        Check("Claude unknown five-hour quota never substitutes weekly", ClaudePercentText == "—");
        MiniButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Task.Delay(70);
        Check("desktop Codex ring switches details back from Claude", DetailsPopup.IsOpen && ProviderTitle == "Codex" && Cards.All(card => !card.Id.StartsWith("claude:")));
        CloseDetails();
        if (previousClaude is not null) ApplyClaudeSnapshot(previousClaude);
        else { _claudeSnapshot = null; _claudeFailure = null; _claudeStale = false; UpdateClaudePresentation(); }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            scope = "Own WPF routed events, real Popup capture behavior, gesture state and geometry tests. No OS pointer injection or native DragMove was simulated.",
            checks, passed = checks.Count - failures, failed = failures, fixture = App.FixturePath is not null,
        }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
