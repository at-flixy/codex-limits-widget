using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace CodexLimitsWidget;

// Only this process's child HWND is created/moved. Explorer windows are read only.
internal sealed class TaskbarHost : IDisposable
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private Layout? _latest;
    private HwndSource? _source;
    private nint _parent;
    private bool _disposed;
    private bool _enabled = true;
    private string _status = "Проверяем панель задач…";
    private volatile string _probeStatus = "starting";
    public string ProbeStatus => _probeStatus;
    public TaskbarCombinedView View { get; }
    public bool IsAttached { get; private set; }
    public string Status => _status;
    public nint Handle => _source?.Handle ?? 0;
    public nint ParentHandle => _parent;
    public event EventHandler? StateChanged;

    internal static Rect? PlaceInGap(Rect bar, Rect tray, double occupiedRight, double scale, double widthDip = 76)
    {
        if (!double.IsFinite(scale) || scale <= 0 || !double.IsFinite(occupiedRight)
            || bar.IsEmpty || tray.IsEmpty || bar.Height > bar.Width) return null;
        var width = Math.Ceiling(widthDip * scale);
        var height = Math.Ceiling(28 * scale);
        var left = tray.Left - width - Math.Ceiling(8 * scale);
        if (bar.Height < height || left < Math.Max(bar.Left, occupiedRight) + 12 * scale || tray.Left > bar.Right) return null;
        return new Rect(left, bar.Top + Math.Floor((bar.Height - height) / 2), width, height);
    }

    internal static Rect? Fit(Rect bar, Rect tray, double occupiedRight, double scale, out bool compact)
    {
        var full = PlaceInGap(bar, tray, occupiedRight, scale, TaskbarCombinedView.FullWidth);
        compact = !full.HasValue;
        return full ?? PlaceInGap(bar, tray, occupiedRight, scale, TaskbarCombinedView.CompactWidth);
    }

    public TaskbarHost(object dataContext)
    {
        View = new TaskbarCombinedView { DataContext = dataContext };
        _timer.Tick += (_, _) => Update();
        _timer.Start();
        var worker = new Thread(SampleLoop) { IsBackground = true, Name = "Codex-taskbar-geometry" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }

    public bool Enabled
    {
        get => _enabled;
        set { _enabled = value; Update(); }
    }

    private void SampleLoop()
    {
        var previous = Native.SetThreadDpiAwarenessContext(new nint(-4));
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    // A transient UIA failure must not discard a still-recent measurement.
                    if (ReadLayout() is { } sample)
                        lock (_gate) _latest = sample;
                }
                catch (Exception error) { _probeStatus = "error:" + error.GetType().Name + ":" + error.Message; }
                if (_stop.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(2))) break;
            }
        }
        finally { if (previous != 0) Native.SetThreadDpiAwarenessContext(previous); }
    }

    private Layout? ReadLayout()
    {
        var sampleStarted = Stopwatch.GetTimestamp();
        _probeStatus = "native";
        var taskbar = Native.FindWindowW("Shell_TrayWnd", null);
        var tray = Native.FindWindowExW(taskbar, 0, "TrayNotifyWnd", null);
        if (taskbar == 0 || tray == 0 || !Native.GetWindowRect(taskbar, out var bar)
            || !Native.GetWindowRect(tray, out var notification) || bar.Bottom - bar.Top > bar.Right - bar.Left) { _probeStatus = "native-unavailable"; return null; }
        // Cache only geometry and state; never read application titles or accessibility names.
        var cache = new CacheRequest { AutomationElementMode = AutomationElementMode.None, TreeScope = TreeScope.Element };
        cache.Add(AutomationElement.BoundingRectangleProperty);
        cache.Add(AutomationElement.ProcessIdProperty);
        cache.Add(AutomationElement.IsOffscreenProperty);
        var root = AutomationElement.FromHandle(taskbar);
        AutomationElementCollection elements;
        _probeStatus = "uia";
        using (cache.Activate()) elements = root.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
        double? occupiedRight = null;
        for (var i = 0; i < elements.Count; i++)
        {
            var item = elements[i].Cached;
            if (item.ProcessId == Environment.ProcessId || item.IsOffscreen) continue;
            var bounds = item.BoundingRectangle;
            if (bounds.IsEmpty || !double.IsFinite(bounds.Right) || bounds.Width <= 0 || bounds.Height <= 0) continue;
            if (bounds.Bottom <= bar.Top || bounds.Top >= bar.Bottom || bounds.Right > notification.Left + 0.5) continue;
            occupiedRight = Math.Max(occupiedRight ?? bar.Left, bounds.Right);
        }
        // No measured buttons means no evidence of a safe gap.
        _probeStatus = "complete:" + elements.Count + ":" + (occupiedRight?.ToString() ?? "no-buttons");
        return occupiedRight is { } right ? new Layout(taskbar, bar, right, sampleStarted) : null;
    }

    private void Update()
    {
        if (_disposed) return;
        Layout? layout;
        lock (_gate) layout = _latest;
        if (!_enabled) { Detach("Скрыт в трей"); return; }
        if (layout is null || Stopwatch.GetElapsedTime(layout.ReadStamp) > TimeSpan.FromSeconds(8))
        { Detach("Панель задач недоступна · индикатор в трее"); return; }
        var taskbar = Native.FindWindowW("Shell_TrayWnd", null);
        if (taskbar != layout.Parent || !Native.GetWindowRect(taskbar, out var bar) || bar != layout.Bar)
        { Detach("Меняется расположение панели задач…"); return; }
        // Notification icons can change the tray width between UIA samples.
        // Reposition the existing child using live tray bounds and the last measured app buttons.
        var trayHandle = Native.FindWindowExW(taskbar, 0, "TrayNotifyWnd", null);
        if (trayHandle == 0 || !Native.GetWindowRect(trayHandle, out var tray))
        { Detach("Область уведомлений недоступна · индикатор в трее"); return; }
        var context = Native.GetWindowDpiAwarenessContext(taskbar);
        if (!Native.AreDpiAwarenessContextsEqual(context, Native.GetThreadDpiAwarenessContext()))
        { Detach("Режим DPI панели не поддерживается · индикатор в трее"); return; }
        var scale = Math.Max(1, Native.GetDpiForWindow(taskbar)) / 96d;
        var surface = new Rect(bar.Left, bar.Top, bar.Right - bar.Left, bar.Bottom - bar.Top);
        var notification = new Rect(tray.Left, tray.Top, tray.Right - tray.Left, tray.Bottom - tray.Top);
        var placement = Fit(surface, notification, layout.OccupiedRight, scale, out var compact);
        if (placement is not { } block)
        { Detach("Недостаточно места · индикатор в трее"); return; }
        View.SetCompact(compact);
        var width = (int)block.Width;
        var height = (int)block.Height;
        var x = (int)block.Left - bar.Left;
        var y = (int)block.Top - bar.Top;
        try
        {
            if (_source is null || _source.IsDisposed || _parent != layout.Parent || Native.GetParent(Handle) != layout.Parent)
            {
                Detach("Подключаемся к панели задач…");
                var parameters = new HwndSourceParameters("CodexLimitsWidget.Taskbar")
                {
                    ParentWindow = layout.Parent,
                    WindowStyle = 0x40000000 | 0x10000000 | 0x04000000, // CHILD | VISIBLE | CLIPSIBLINGS
                    ExtendedWindowStyle = 0x08000000 | 0x80, // NOACTIVATE | TOOLWINDOW
                    PositionX = x, PositionY = y, Width = width, Height = height,
                    UsesPerPixelTransparency = true,
                };
                _source = new HwndSource(parameters);
                _source.CompositionTarget.BackgroundColor = Colors.Transparent;
                _source.RootVisual = View;
                _parent = layout.Parent;
                if (Native.GetParent(_source.Handle) != _parent) { Detach("Не удалось встроить блок · индикатор в трее"); return; }
            }
            var handle = Handle;
            var alreadyPlaced = Native.GetWindowRect(handle, out var current)
                && current == new Native.Rect((int)block.Left, (int)block.Top, (int)block.Right, (int)block.Bottom)
                && Native.IsWindowVisible(handle)
                && Native.FindWindowExW(taskbar, 0, null, null) == handle;
            if (!alreadyPlaced && !Native.SetWindowPos(handle, 0, x, y, width, height, 0x0010 | 0x0040))
            { Detach("Не удалось разместить блок · индикатор в трее"); return; }
            SetState(true, "Кольцо и процент на панели задач");
        }
        catch (Exception) { Detach("Не удалось встроить блок · индикатор в трее"); }
    }

    internal static bool IsLightTheme()
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) is int value && value != 0; }
        catch (Exception) { return false; }
    }

    private void SetState(bool attached, string status)
    {
        var changed = IsAttached != attached || _status != status;
        IsAttached = attached; _status = status;
        if (changed) StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Detach(string status)
    {
        if (_source is not null)
        {
            try { if (!_source.IsDisposed) { _source.RootVisual = null; _source.Dispose(); } } catch (Exception) { }
            _source = null;
        }
        _parent = 0;
        SetState(false, status);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _timer.Stop(); _stop.Cancel();
        Detach("Отключён");
        // The single background provider call may still be unwinding. No replacement threads are spawned.
    }

    private sealed record Layout(nint Parent, Native.Rect Bar, double OccupiedRight, long ReadStamp);
    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential)] internal record struct Rect(int Left, int Top, int Right, int Bottom);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern nint FindWindowW(string className, string? name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern nint FindWindowExW(nint parent, nint after, string? className, string? name);
        [DllImport("user32.dll")] internal static extern bool GetWindowRect(nint window, out Rect rect);
        [DllImport("user32.dll")] internal static extern nint GetParent(nint window);
        [DllImport("user32.dll")] internal static extern bool IsWindow(nint window);
        [DllImport("user32.dll")] internal static extern bool IsWindowVisible(nint window);
        [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(nint window);
        [DllImport("user32.dll")] internal static extern nint GetWindowDpiAwarenessContext(nint window);
        [DllImport("user32.dll")] internal static extern nint GetThreadDpiAwarenessContext();
        [DllImport("user32.dll")] internal static extern nint SetThreadDpiAwarenessContext(nint context);
        [DllImport("user32.dll")] internal static extern bool AreDpiAwarenessContextsEqual(nint first, nint second);
        [DllImport("user32.dll", SetLastError = true)] internal static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    }
}
