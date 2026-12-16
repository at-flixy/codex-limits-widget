using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace CodexLimitsWidget;

public partial class MainWindow
{
    private readonly MiniPointerGesture _pointerGesture = new();
    private Geometry _miniArc = Geometry.Empty;
    private double? _miniRenderedPercent;
    private string _miniPercentText = "—";
    private string _miniToolTip = "Подключаемся к Codex…";
    private string _miniAccessibleName = "Остаток лимита Codex. Открыть подробности";
    private bool _pressBlocked;
    private bool _closedByMiniPress;
    private long _popupClosedStamp;

    public double DesktopPercent => _miniRenderedPercent ?? 0;
    public Brush DesktopInk => _miniRenderedPercent switch
    {
        null => Palette.Muted, <= 0 => Palette.Danger, <= 10 => Palette.Warning, _ => Palette.Codex
    };
    public Brush DesktopNumber => _miniRenderedPercent is null or <= 10 ? DesktopInk : Palette.Text;
    public Geometry MiniArc => _miniArc;
    public string MiniPercentText => _miniPercentText;
    public string MiniToolTip => _miniToolTip;
    public string MiniAccessibleName => _miniAccessibleName;

    private void UpdateMiniPresentation()
    {
        var selected = MiniIndicator.SelectWindow(_snapshot?.Windows);
        var trusted = MiniIndicator.TrustedPercent(_snapshot, _stale, _failure is not null, _now);
        _miniPercentText = MiniIndicator.PercentLabel(trusted);
        if (_miniRenderedPercent != trusted)
        {
            _miniRenderedPercent = trusted;
            _miniArc = MiniIndicator.Arc(trusted);
            Notify(nameof(MiniArc), nameof(DesktopPercent), nameof(DesktopInk), nameof(DesktopNumber));
        }
        var name = selected is null ? "Лимиты Codex" : "Codex · " + selected.Label;
        var details = selected is null ? _failure ?? _snapshot?.Message ?? "Ожидаем данные Codex." : new LimitCard(selected, _now, _stale).CountdownText;
        var state = trusted is not null ? "Осталось " + _miniPercentText
            : _stale || _failure is not null ? "Свежие данные недоступны"
            : selected?.ResetAtUnix is { } at && at <= _now.ToUnixTimeSeconds() ? "Ожидаем обновления" : "Данные пока недоступны";
        _miniToolTip = name + "\n" + state + "\n" + details;
        _miniAccessibleName = name + ". " + state + ". Открыть подробности";
        Notify(nameof(MiniPercentText), nameof(MiniToolTip), nameof(MiniAccessibleName));
        UpdateTrayPresentation(trusted);
    }

    private void OnMiniInvoked(object sender, RoutedEventArgs args) => InvokeDesktopMini();
    private void InvokeDesktopMini()
    {
        if (_showClaude || _showApi) { SelectProvider(false); ShowDetails(); }
        else ToggleDetails();
    }
    private async void OnDesktopRefresh(object sender, RoutedEventArgs args) => await RefreshAsync(true);
    private void OnShowDetails(object sender, RoutedEventArgs args) => OpenProviderDetails(false);
    private void OnCloseDetails(object sender, RoutedEventArgs args) => CloseDetails();
    private void ToggleDetails() { if (DetailsPopup.IsOpen) CloseDetails(); else ShowDetails(); }
    private void ShowDetails()
    {
        if (_exit) return;
        Notify("");
        var work = GetCurrentWorkArea();
        DetailsSurface.Width = Math.Min(PopupWidth, Math.Max(200, work.Width - 24));
        DetailsSurface.MaxHeight = Math.Max(120,work.Height - 24);
        CardsScroll.MaxHeight = Math.Max(80,work.Height - 158);
        DetailsPopup.IsOpen = true;
    }
    private void CloseDetails() => DetailsPopup.IsOpen = false;
    private void OnDetailsOpened(object? sender, EventArgs args)
    {
        if (PresentationSource.FromVisual(DetailsSurface) is System.Windows.Interop.HwndSource source)
            AuxiliaryWindowPolicy.Apply(source.Handle);
        if (_taskbar is { IsAttached: true }) _taskbar.View.ActiveButton = DetailsAnchor;
        if (!App.IsTestRun) DetailsSurface.Focus();
    }
    private void OnDetailsClosed(object? sender, EventArgs args)
    {
        if (_taskbar is not null) _taskbar.View.ActiveButton = null;
        _popupClosedStamp = Stopwatch.GetTimestamp();
        var pressedOnInvoker = _taskbarRequested && _taskbar?.IsAttached == true
            ? new Rect(0, 0, _taskbar.View.ActualWidth, _taskbar.View.ActualHeight).Contains(Mouse.GetPosition(_taskbar.View))
            : MiniIndicator.HitCircle(Mouse.GetPosition(MiniButton));
        _closedByMiniPress = Mouse.LeftButton == MouseButtonState.Pressed && pressedOnInvoker;
    }

    private void OnMiniPointerDown(object sender, MouseButtonEventArgs args)
    {
        if (args.ChangedButton != MouseButton.Left) return;
        _pressBlocked = _closedByMiniPress && Stopwatch.GetElapsedTime(_popupClosedStamp) < TimeSpan.FromMilliseconds(300);
        _closedByMiniPress = false;
        _pointerGesture.Down(args.GetPosition(this));
        MiniButton.Focus();
        MiniButton.CaptureMouse();
        args.Handled = true;
    }
    private void OnMiniPointerMove(object sender, System.Windows.Input.MouseEventArgs args)
    {
        if (args.LeftButton != MouseButtonState.Pressed || !_pointerGesture.Move(args.GetPosition(this),
            SystemParameters.MinimumHorizontalDragDistance, SystemParameters.MinimumVerticalDragDistance)) return;
        CloseDetails();
        MiniButton.ReleaseMouseCapture();
        _dockBottomRight = false;
        try { DragMove(); } catch (InvalidOperationException) { }
        finally
        {
            _pointerGesture.Cancel();
            _closedByMiniPress = false;
            _pressBlocked = false;
            ClampToWorkArea();
            SaveSoon();
        }
        args.Handled = true;
    }
    private void OnMiniPointerUp(object sender, MouseButtonEventArgs args)
    {
        if (args.ChangedButton != MouseButton.Left) return;
        var clicked = _pointerGesture.Up();
        MiniButton.ReleaseMouseCapture();
        if (clicked && !_pressBlocked && MiniIndicator.HitCircle(args.GetPosition(MiniButton))) InvokeDesktopMini();
        _pressBlocked = false;
        _closedByMiniPress = false;
        args.Handled = true;
    }
    private void OnMiniLostCapture(object sender, System.Windows.Input.MouseEventArgs args)
    {
        if (!_pointerGesture.IsDragging) _pointerGesture.Cancel();
    }

    private Rect GetCurrentWorkArea()
    {
        var handle = _taskbarRequested && _taskbar?.IsAttached == true ? _taskbar.Handle : new System.Windows.Interop.WindowInteropHelper(this).Handle;
        var rectangle = Forms.Screen.FromHandle(handle).WorkingArea;
        var matrix = PresentationSource.FromVisual(DetailsAnchor)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var origin = matrix.Transform(new Point(rectangle.Left, rectangle.Top));
        var end = matrix.Transform(new Point(rectangle.Right, rectangle.Bottom));
        return new Rect(origin, end);
    }
    private CustomPopupPlacement[] PlaceDetails(Size popupSize, Size targetSize, Point offset)
    {
        var matrix = PresentationSource.FromVisual(DetailsAnchor)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var anchor = matrix.Transform(DetailsAnchor.PointToScreen(new Point()));
        var work = GetCurrentWorkArea();
        if (_taskbarRequested)
        {
            var left = Math.Clamp(anchor.X + targetSize.Width - popupSize.Width, work.Left + 12, Math.Max(work.Left + 12, work.Right - popupSize.Width - 12));
            var top = Math.Clamp(anchor.Y - popupSize.Height - 12, work.Top + 12, Math.Max(work.Top + 12, work.Bottom - popupSize.Height - 12));
            return new[] { new CustomPopupPlacement(new Point(left - anchor.X, top - anchor.Y), PopupPrimaryAxis.None) };
        }
        var preferredLeft = anchor.X + targetSize.Width + 12 + popupSize.Width <= work.Right
            ? anchor.X + targetSize.Width + 12 : anchor.X - popupSize.Width - 12;
        var x = Math.Clamp(preferredLeft, work.Left + 12, Math.Max(work.Left + 12, work.Right - popupSize.Width - 12));
        var y = Math.Clamp(anchor.Y + targetSize.Height - popupSize.Height, work.Top + 12, Math.Max(work.Top + 12, work.Bottom - popupSize.Height - 12));
        return new[] { new CustomPopupPlacement(new Point(x - anchor.X, y - anchor.Y), PopupPrimaryAxis.None) };
    }

    private async Task CaptureAllAsync(string path)
    {
        await Task.Delay(70);
        await Dispatcher.InvokeAsync(() => CaptureMini(path), DispatcherPriority.ContextIdle);
        if (!App.CaptureDetails) return;
        ShowDetails();
        await Task.Delay(100);
        await Dispatcher.InvokeAsync(() =>
        {
            var detailsPath = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + ".details.png");
            CaptureVisual(DetailsSurface, detailsPath);
            WriteCaptureReceipt(Path.ChangeExtension(detailsPath, ".json"), DetailsSurface.ActualWidth, DetailsSurface.ActualHeight, true);
        }, DispatcherPriority.ContextIdle);
        CloseDetails();
    }
    private void CaptureMini(string path)
    {
        UpdateLayout();
        FrameworkElement indicator = _taskbarRequested && _taskbar?.IsAttached == true ? _taskbar.View : MiniRoot;
        CaptureVisual(indicator, path);
        WriteCaptureReceipt(Path.ChangeExtension(path, ".json"), indicator.ActualWidth, indicator.ActualHeight, false);
        if (App.FixturePath is null) return;
        // Native WPF renderings over controlled backgrounds test contrast.
        // Neither image represents a live desktop screenshot.
        foreach (var (name, color) in new[] { ("white", Colors.White), ("dark", Color.FromRgb(17, 19, 24)) })
        {
            var drawing = new DrawingVisual();
            using (var context = drawing.RenderOpen())
            {
                context.DrawRectangle(new SolidColorBrush(color), null, new Rect(0, 0, 112, 112));
                var brush = new VisualBrush(MiniRoot) { Stretch = Stretch.None, AlignmentX = AlignmentX.Center, AlignmentY = AlignmentY.Center };
                context.DrawRectangle(brush, null, new Rect(20, 20, 72, 72));
            }
            var bitmap = new RenderTargetBitmap(112, 112, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(drawing);
            SavePng(bitmap, Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + ".TEST-" + name + ".png"));
        }
    }
    private static void CaptureVisual(FrameworkElement visual, string path)
    {
        visual.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(visual);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(visual.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(visual.ActualHeight * dpi.DpiScaleY),
            96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        SavePng(bitmap, path);
    }
    private static void SavePng(BitmapSource bitmap, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
    private void WriteCaptureReceipt(string path, double width, double height, bool details)
    {
        var selected = MiniIndicator.SelectWindow(_snapshot?.Windows);
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            Width = width, Height = height, MiniWindowWidth = ActualWidth, MiniWindowHeight = ActualHeight, Details = details,
            Status = _lastReadStatus, Cached = _stale, Fixture = App.FixturePath is not null, TestInstance = App.TestInstance,
            MiniPercent = MiniPercentText, SelectedWindow = selected?.Id, SelectedLabel = selected?.Label,
            WindowCount = Cards.Count, Cards = Cards.Select(card => new { card.Id, card.Label, card.PercentText, card.RemainingLabel, card.CountdownText }),
            CreditsText, ApiAmount, ApiStamp, LastUpdatedText, FetchedAt = _snapshot?.FetchedAt,
            PopupOpen = DetailsPopup.IsOpen, PopupStaysOpen = DetailsPopup.StaysOpen,
            DisplayMode = _taskbarRequested ? "taskbar" : "desktop", TaskbarAttached = _taskbar?.IsAttached == true, TaskbarStatus = _taskbar?.Status,
            Provider = ProviderTitle, ClaudePercent = ClaudePercentText, ClaudeStatus = _claudeSnapshot?.Status,
            ClaudeCached = _claudeStale, ClaudeFetchedAt = _claudeSnapshot?.FetchedAt,
            ClaudeWindows = _claudeSnapshot?.Windows.Select(window => new { window.Id, window.RemainingPercent, window.ResetAtUnix }),
        }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
