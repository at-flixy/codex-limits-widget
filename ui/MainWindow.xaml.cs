using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace CodexLimitsWidget;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    private const double PopupWidth = 336;
    private readonly CodexBridge _bridge = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(60) };
    private readonly DispatcherTimer _saveDelay = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly Forms.NotifyIcon _tray;
    private readonly Forms.ToolStripMenuItem _trayPin;
    private readonly HashSet<string> _expiredRefreshes = new(StringComparer.Ordinal);
    private UsageSnapshot? _snapshot;
    private DateTimeOffset _now = DateTimeOffset.UtcNow;
    private DateTimeOffset _nextManualRefresh = DateTimeOffset.MinValue;
    private bool _refreshing;
    private int _apiMinute = -1;
    private bool _stale;
    private bool _ready;
    private bool _exit;
    private bool _keyboardMoving;
    private bool _dockBottomRight = true;
    private string? _failure;
    private string _lastReadStatus = "loading";
    private string _emptyTitle = "Загружаем лимиты";
    private string _emptyMessage = "Проверяем данные вашего аккаунта Codex.";

    public ObservableCollection<LimitCard> Cards { get; } = new();
    public event PropertyChangedEventHandler? PropertyChanged;
    private UsageSnapshot? DisplaySnapshot => _showClaude ? _claudeSnapshot : _snapshot;
    private bool DisplayStale => _showClaude ? _claudeStale : _stale;
    private string? DisplayFailure => _showClaude ? _claudeFailure : _failure;
    public string ProviderTitle => _showClaude ? "Claude" : "Codex";
    public bool CanRefresh => _showApi ? ApiBalance.Configured && _reader is null && DateTimeOffset.UtcNow >= _nextApiManual : _showClaude ? App.ClaudeFixturePath is null && !_claudeRefreshing && _now >= _claudeNextManualRefresh : App.FixturePath is null && !_refreshing && _now >= _nextManualRefresh;
    public string PlanLabel => string.IsNullOrWhiteSpace(DisplaySnapshot?.PlanType) ? "" : DisplaySnapshot.PlanType!.ToUpperInvariant();
    public Visibility EmptyVisibility => Cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public string EmptyTitle => _showClaude ? _claudeSnapshot is null && _claudeFailure is null ? "Загружаем лимиты" : "Лимиты Claude недоступны" : _emptyTitle;
    public string EmptyMessage => _showClaude ? _claudeFailure ?? _claudeSnapshot?.Message ?? "Ожидаем данные установленного Claude Code." : _emptyMessage;
    public string? CreditsText => DisplaySnapshot?.CreditsText;
    public string LastUpdatedText => DisplaySnapshot is null ? "Данных пока нет" : $"Данные · {DisplayTime(DisplaySnapshot.FetchedAt, "HH:mm:ss")}";
    public string StatusText => _showClaude ? ClaudeStatusText : App.FixturePath is not null ? "Тестовый снимок · " + _lastReadStatus
        : _keyboardMoving ? "Стрелки — переместить · Enter — готово"
        : _refreshing ? "Обновляем…"
        : _stale && _snapshot is not null ? "Последние данные · нет связи"
        : _failure is not null ? "Не удалось обновить"
        : _snapshot is not null ? "Данные получены" : "Подключаемся…";

    public MainWindow()
    {
        InitializeComponent();
        DetailsSurface.Width = PopupWidth;
        DataContext = this;
        var settings = !App.IsTestRun ? WidgetSettings.Load() : new WidgetSettings();
        Topmost = settings.Topmost;
        _dockBottomRight = settings.DockBottomRight;
        _taskbarRequested = App.TaskbarCheckPath is not null || (!App.IsTestRun && settings.DisplayMode != "desktop");
        if (settings.Left is { } left && settings.Top is { } top && double.IsFinite(left) && double.IsFinite(top))
        {
            Left = left;
            Top = top;
        }
        else _dockBottomRight = true;

        var menu = new Forms.ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = true };
        if (!Forms.SystemInformation.HighContrast) menu.Renderer = new WidgetMenuRenderer();
        var codexItem = (Forms.ToolStripMenuItem)menu.Items.Add("Codex", null, (_, _) => Dispatcher.Invoke(() => OpenProviderDetails(false)));
        var claudeItem = (Forms.ToolStripMenuItem)menu.Items.Add("Claude · 5 часов", null, (_, _) => Dispatcher.Invoke(() => OpenProviderDetails(true)));
        var apiItem = (Forms.ToolStripMenuItem)menu.Items.Add("OpenAI API", null, (_,_) => Dispatcher.Invoke(() => { RestoreWidget(); ToggleApi(true); }));
        menu.Opening += (_, _) =>
        {
            codexItem.Tag = Palette.Codex;
            claudeItem.Tag = Palette.Claude;
            apiItem.Tag = ApiColor;
            var period = MiniIndicator.SelectWindow(_snapshot?.Windows)?.Label;
            codexItem.Text = period is { Length: > 0 and <= 24 } ? "Codex · " + period.Replace("&", "&&") : "Codex";
            codexItem.ShortcutKeyDisplayString = MiniPercentText;
            claudeItem.ShortcutKeyDisplayString = ClaudePercentText;
            apiItem.ShortcutKeyDisplayString = ApiFresh ? ApiAmount : "—";
        };
        menu.Items.Add(new Forms.ToolStripSeparator());
        var refreshItem = menu.Items.Add("Обновить", null, (_, _) => Dispatcher.InvokeAsync(async () => await RefreshSelectedAsync(true)));
        _trayPin = new Forms.ToolStripMenuItem("Поверх других окон", null, (_, _) => Dispatcher.Invoke(TogglePin)) { Checked = Topmost };
        menu.Items.Add(new Forms.ToolStripSeparator());
        _taskbarMenu = new Forms.ToolStripMenuItem("Индикаторы на панели задач", null, (_, _) => Dispatcher.Invoke(() => SetDisplayMode(true)));
        _desktopMenu = new Forms.ToolStripMenuItem("Круг на рабочем столе", null, (_, _) => Dispatcher.Invoke(() => SetDisplayMode(false)));
        menu.Items.Add(_taskbarMenu);
        menu.Items.Add(_desktopMenu);
        menu.Items.Add(_trayPin);
        var resetItem = menu.Items.Add("Сбросить положение", null, (_, _) => Dispatcher.Invoke(ResetPosition));
        menu.Opening += (_, _) =>
        {
            _trayPin.Visible = resetItem.Visible = !_taskbarRequested;
            refreshItem.Text = "Обновить " + PanelTitle;
            refreshItem.Enabled = CanRefresh;
        };
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Выйти", null, (_, _) => Dispatcher.InvokeAsync(ExitAsync));
        foreach (Forms.ToolStripItem item in menu.Items)
            if (item is Forms.ToolStripMenuItem) item.Padding = new Forms.Padding(4, 6, 4, 6);
        _tray = new Forms.NotifyIcon { Text = "Codex Limits — лимиты аккаунта", Icon = CreateTrayIcon(), Visible = true, ContextMenuStrip = menu };
        _tray.MouseClick += (_, args) => { if (args.Button == Forms.MouseButtons.Left) Dispatcher.Invoke(() => OpenProviderDetails(false)); };
        InitializeClaudePresentation(menu);
        _clock.Tick += OnClock;
        _poll.Tick += async (_, _) => await Task.WhenAll(RefreshAsync(false), RefreshClaudeAsync(false));
        _saveDelay.Tick += (_, _) => { _saveDelay.Stop(); SaveSettings(); };
        DetailsPopup.CustomPopupPlacementCallback = PlaceDetails;
        UpdateControls();
        UpdateMiniPresentation();
    }

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        SetupApi();
        if (!App.IsTestRun && App.ObservePath is { } observation) ObserveUpdates(observation);
        _ready = true;
        if ((_sync || App.ConnectApi) && !App.IsTestRun) _ = ReadApiAsync(App.ConnectApi);
        CardsScroll.MaxHeight = Math.Max(160, SystemParameters.WorkArea.Height - 190);
        if (_dockBottomRight) PositionBottomRight(); else ClampToWorkArea();
        ApplyDisplayMode();
        if (App.FixturePath is { } fixture)
        {
            await InitializeClaudeAsync();
            await PreviewFixturesAsync(fixture);
            return;
        }
        _clock.Start();
        _poll.Start();
        await Task.WhenAll(RefreshAsync(false), InitializeClaudeAsync());
        if (_taskbarRequested)
        {
            for (var attempt = 0; attempt < 24 && _taskbar?.IsAttached != true; attempt++) await Task.Delay(250);
        }
        if (App.CapturePath is { } capture)
        {
            await CaptureAllAsync(capture);
        }
        if (App.InteractionCheckPath is { } checkPath) await RunInteractionChecksAsync(checkPath);
        if (App.TaskbarCheckPath is { } taskbarCheck) await RunTaskbarChecksAsync(taskbarCheck);
        if (App.ExitAfterCapture) await ExitAsync();
    }

    private void OnClock(object? sender, EventArgs args)
    {
        _now = DateTimeOffset.UtcNow;
        if (!App.IsTestRun && _now.Second % 3 == 0)
        {
            var light = TaskbarHost.IsLightTheme();
            if (Palette.Light != light) ChangeTheme(light);
        }
        foreach (var card in Cards) card.Tick(_now, DisplayStale);
        UpdateMiniPresentation();
        UpdateClaudePresentation();
        Notify(nameof(CanRefresh), nameof(RefreshTip));
        var expired = Cards.Where(card => card.ResetAtUnix is { } reset && reset <= _now.ToUnixTimeSeconds())
            .Select(card => card.Id + ":" + card.ResetAtUnix).Where(key => !_expiredRefreshes.Contains(key)).ToArray();
        if (_now.Minute != _apiMinute)
        {
            _apiMinute = _now.Minute;
            Notify(nameof(ApiStamp), nameof(ApiHint), nameof(ApiHintVisibility), nameof(ApiToolTip),
                nameof(SnapshotMark), nameof(UpdateLabel), nameof(UpdateColor), nameof(ApiColor), nameof(ApiLevel),
                nameof(BalanceLabel), nameof(AmountBrush), nameof(PanelAccent), nameof(HintColor));
        }
        if (!_showApi && expired.Length > 0)
        {
            foreach (var key in expired) _expiredRefreshes.Add(key);
            _ = RefreshSelectedAsync(false);
        }
    }

    private async Task RefreshAsync(bool manual)
    {
        _now = DateTimeOffset.UtcNow;
        if (App.FixturePath is not null || _refreshing || (manual && _now < _nextManualRefresh)) return;
        _refreshing = true;
        _nextManualRefresh = _now.AddSeconds(10);
        Notify(nameof(CanRefresh), nameof(StatusText), nameof(UpdateLabel), nameof(RefreshTip));
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(35));

            var result = await Task.Run(() => _bridge.ReadAsync(timeout.Token), timeout.Token);
            if (_lifetime.IsCancellationRequested) return;
            ApplySnapshot(result);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return; }
        catch (Exception)
        {
            _stale = _snapshot is not null;
            _lastReadStatus = "error";
            _failure = "Не удалось получить свежие данные. Следующая попытка — через минуту.";
            _emptyTitle = "Не удалось подключиться";
            _emptyMessage = "Проверьте подключение и вход в Codex. Можно повторить обновление вручную.";
        }
        finally
        {
            _refreshing = false;
            _now = DateTimeOffset.UtcNow;
            foreach (var card in Cards) card.Tick(_now, DisplayStale);
            UpdateMiniPresentation();
            Notify("");
        }
    }

    private void ApplySnapshot(UsageSnapshot result)
    {
        var status = result.Status.Trim().ToLowerInvariant();
        _lastReadStatus = status;
        var clearsIdentity = status is "auth-required" or "signed-out" or "unauthenticated" or "account-changed";
        var failed = status is "cached" or "error" or "offline";
        if (failed && result.Windows.Count == 0 && _snapshot is not null && !clearsIdentity)
        {
            _stale = true;
            _failure = result.Message ?? "Сервис временно недоступен. Показаны последние полученные данные.";
        }
        else
        {
            _snapshot = result;
            _stale = failed;
            _failure = failed || clearsIdentity ? result.Message : null;
            if (!_showClaude) RebuildDisplayedCards();
            _emptyTitle = clearsIdentity ? "Нужен вход в Codex" : failed ? "Лимиты недоступны" : "Нет данных о лимитах";
            _emptyMessage = result.Message ?? "Аккаунт не вернул окна лимитов. Новые данные появятся после обновления.";
        }
        foreach (var card in Cards) card.Tick(_now, DisplayStale);
        UpdateMiniPresentation();
        Notify("");
    }

    private async Task PreviewFixturesAsync(string path)
    {
        Title = "Codex Limits · TEST FIXTURE";
        var snapshots = JsonSerializer.Deserialize<UsageSnapshot[]>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException("Fixture snapshots are missing.");
        for (var index = 0; index < snapshots.Length; index++)
        {
            _now = DateTimeOffset.UtcNow;
            ApplySnapshot(snapshots[index]);
            if (App.CapturePath is not { } requested) continue;
            await Task.Delay(60);
            var name = "TEST-" + Path.GetFileNameWithoutExtension(requested) + "-" + index.ToString("00") + ".png";
            var capture = Path.Combine(Path.GetDirectoryName(requested)!, name);
            await CaptureAllAsync(capture);
        }
        if (App.InteractionCheckPath is { } checkPath) await RunInteractionChecksAsync(checkPath);
        if (App.ExitAfterCapture) await ExitAsync();
    }

    private async void OnRefresh(object sender, RoutedEventArgs args) => await RefreshSelectedAsync(true);
    private void OnPin(object sender, RoutedEventArgs args) => TogglePin();
    private void OnResetPosition(object sender, RoutedEventArgs args) => ResetPosition();
    private void OnHide(object sender, RoutedEventArgs args) { CloseDetails(); SaveSettings(); if (_taskbar is not null) _taskbar.Enabled = false; Hide(); }
    private async void OnExit(object sender, RoutedEventArgs args) => await ExitAsync();

    private void TogglePin()
    {
        Topmost = !Topmost;
        UpdateControls();
        SaveSoon();
    }

    private void UpdateControls()
    {
        PinButton.Foreground = Topmost ? Palette.Codex : Palette.Muted;
        PinButton.ToolTip = Topmost ? "Открепить от переднего плана" : "Поверх других окон";
        AutomationProperties.SetName(PinButton, Topmost ? "Открепить от переднего плана" : "Закрепить поверх других окон");
        _trayPin.Checked = Topmost;
    }

    private void OnMenuOpened(object sender, RoutedEventArgs args)
    {
        PinMenu.IsChecked = Topmost;
    }

    private void RestoreWidget()
    {
        if (_taskbarRequested) { ApplyDisplayMode(); return; }
        Show();
        WindowState = WindowState.Normal;
        ClampToWorkArea();
        Activate();
    }

    private void OnKeyboardMove(object sender, RoutedEventArgs args)
    {
        _keyboardMoving = true;
        _dockBottomRight = false;
        Activate();
        Focus();
        Notify(nameof(StatusText));
    }

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs args)
    {
        if (args.Key == Key.Escape && DetailsPopup.IsOpen)
        {
            CloseDetails();
            MiniButton.Focus();
            args.Handled = true;
        }
        else if (!_keyboardMoving && !DetailsPopup.IsOpen && args.Key is Key.Enter or Key.Space)
        {
            ShowDetails();
            args.Handled = true;
        }
        else if (args.Key == Key.F5)
        {
            _ = RefreshSelectedAsync(true);
            args.Handled = true;
        }
        else if (args.Key == Key.System && args.SystemKey == Key.Space)
        {
            ShowNativeSystemMenu();
            args.Handled = true;
        }
        else if (_keyboardMoving)
        {
            var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 16 : 4;
            switch (args.Key)
            {
                case Key.Left: Left -= step; break;
                case Key.Right: Left += step; break;
                case Key.Up: Top -= step; break;
                case Key.Down: Top += step; break;
                case Key.Enter:
                case Key.Escape: _keyboardMoving = false; Notify(nameof(StatusText)); break;
                default: return;
            }
            ClampToWorkArea();
            SaveSoon();
            args.Handled = true;
        }
    }

    private void ShowNativeSystemMenu()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var menu = NativeMethods.GetSystemMenu(handle, false);
        if (menu == IntPtr.Zero)
        {
            WidgetMenu.PlacementTarget = MiniButton;
            WidgetMenu.IsOpen = true;
            return;
        }
        var point = PointToScreen(new System.Windows.Point(12, 38));
        var command = NativeMethods.TrackPopupMenuEx(menu, 0x0100 | 0x0002, (int)point.X, (int)point.Y, handle, IntPtr.Zero);
        if (command != 0) NativeMethods.PostMessage(handle, 0x0112, new IntPtr(command), IntPtr.Zero);
    }

    private void OnLocationChanged(object? sender, EventArgs args) => SaveSoon();
    private void OnSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (!_ready) return;
        if (_dockBottomRight) PositionBottomRight(); else ClampToWorkArea();
    }
    private void ResetPosition() { _dockBottomRight = true; PositionBottomRight(); SaveSoon(); }
    private void PositionBottomRight()
    {
        var work = SystemParameters.WorkArea;
        Left = Math.Max(work.Left, work.Right - ActualWidth - 24);
        Top = Math.Max(work.Top, work.Bottom - ActualHeight - 24);
    }
    private void ClampToWorkArea()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var rectangle = Forms.Screen.FromHandle(handle).WorkingArea;
        var source = PresentationSource.FromVisual(this);
        var matrix = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var origin = matrix.Transform(new System.Windows.Point(rectangle.Left, rectangle.Top));
        var end = matrix.Transform(new System.Windows.Point(rectangle.Right, rectangle.Bottom));
        Left = Math.Clamp(double.IsFinite(Left) ? Left : origin.X, origin.X, Math.Max(origin.X, end.X - ActualWidth));
        Top = Math.Clamp(double.IsFinite(Top) ? Top : origin.Y, origin.Y, Math.Max(origin.Y, end.Y - ActualHeight));
    }

    private void SaveSoon()
    {
        if (!_ready || _exit) return;
        _saveDelay.Stop();
        _saveDelay.Start();
    }
    private void SaveSettings()
    {
        if (!_ready || App.IsTestRun) return;
        WidgetSettings.Save(new WidgetSettings(Left, Top, Topmost, false, _dockBottomRight, _taskbarRequested ? "taskbar" : "desktop"));
    }

    private void OnClosing(object? sender, CancelEventArgs args)
    {
        if (_exit) return;
        args.Cancel = true;
        CloseDetails();
        SaveSettings();
        Hide();
    }
    private async Task ExitAsync()
    {
        if (_exit) return;
        _exit = true;
        CloseDetails();
        SaveSettings();
        _clock.Stop();
        _poll.Stop();
        _apiTimer.Stop();
        _reader?.Dispose();
        _saveDelay.Stop();
        _lifetime.Cancel();
        _taskbar?.Dispose();
        _tray.Visible = false;
        _tray.Icon?.Dispose();
        var menu = _tray.ContextMenuStrip;
        _tray.Dispose();
        _claudeTray.Visible = false;
        _claudeTray.Icon?.Dispose();
        _claudeTray.Dispose();
        menu?.Dispose();
        try { await _claudeBridge.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3)); } catch (Exception) { }
        try { await _bridge.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3)); } catch (Exception) { }
        _lifetime.Dispose();
        Close();
        System.Windows.Application.Current.Shutdown();
    }

    private void Notify(params string[] properties)
    {
        foreach (var property in properties) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
    private void CaptureWindow(string path)
    {
        try
        {
            UpdateLayout();
            var dpi = VisualTreeHelper.GetDpi(this);
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY),
                96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
            bitmap.Render(this);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var stream = File.Create(path)) encoder.Save(stream);
            File.WriteAllText(Path.ChangeExtension(path, ".json"), JsonSerializer.Serialize(new
            {
                Width = ActualWidth, Height = ActualHeight, Status = _lastReadStatus, Cached = _stale, Fixture = App.FixturePath is not null,
                WindowCount = Cards.Count, Cards = Cards.Select(card => new { card.Id, card.Label, card.PercentText, card.RemainingLabel, card.CountdownText }),
                CreditsText, LastUpdatedText, FetchedAt = _snapshot?.FetchedAt, StatusText,
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception) { }
    }
    private static string DisplayTime(DateTimeOffset value, string format) => value.ToLocalTime().ToString(format, CultureInfo.GetCultureInfo("ru-RU"));

    private static System.Drawing.Icon CreateTrayIcon()
    {
        using var bitmap = new System.Drawing.Bitmap(32, 32);
        using var graphics = System.Drawing.Graphics.FromImage(bitmap);
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        graphics.Clear(System.Drawing.Color.Transparent);
        using var background = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(25, 29, 38));
        using var accent = new System.Drawing.Pen(System.Drawing.Color.FromArgb(140, 185, 255), 3) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
        graphics.FillEllipse(background, 1, 1, 30, 30);
        graphics.DrawLine(accent, 8, 10, 14, 16);
        graphics.DrawLine(accent, 14, 16, 8, 22);
        graphics.DrawLine(accent, 16, 22, 24, 22);
        var handle = bitmap.GetHicon();
        try { using var temporary = System.Drawing.Icon.FromHandle(handle); return (System.Drawing.Icon)temporary.Clone(); }
        finally { NativeMethods.DestroyIcon(handle); }
    }
}

internal static class WidgetColors
{
    public static readonly Brush Accent = Brush("#7DD3FC");
    public static readonly Brush Muted = Brush("#ACB7CB");
    public static readonly Brush Warning = Brush("#F4C679");
    public static readonly Brush Danger = Brush("#F6A49C");
    public static Brush Brush(string color) { var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)); brush.Freeze(); return brush; }
}

public sealed class LimitCard : INotifyPropertyChanged
{
    private readonly LimitWindow _window;
    private bool _expired;
    private bool _stale;
    private string _countdown = "";
    public LimitCard(LimitWindow window, DateTimeOffset now, bool stale) { _window = window; Tick(now, stale); }
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Id => _window.Id;
    public string Label => _window.Label;
    public long? ResetAtUnix => _window.ResetAtUnix;
    public string RemainingLabel => _window.RemainingPercent is null ? "" : _expired || _stale ? "было" : "осталось";
    public string PercentText => _window.RemainingPercent is not { } percent || !double.IsFinite(percent) ? "—"
        : percent > 0 && percent < 1 ? "<1%" : Math.Floor(Math.Clamp(percent, 0, 100)).ToString("0", CultureInfo.InvariantCulture) + "%";
    public double ProgressValue => _window.RemainingPercent is { } percent && double.IsFinite(percent) ? Math.Clamp(percent, 0, 100) : 0;
    public Visibility ProgressVisibility => _window.RemainingPercent is { } percent && double.IsFinite(percent) ? Visibility.Visible : Visibility.Collapsed;
    public Brush ValueBrush => _expired || _stale || _window.RemainingPercent is null ? Palette.Muted :
        _window.RemainingPercent <= 0 ? Palette.Danger : _window.RemainingPercent <= 10 ? Palette.Warning :
        Id.StartsWith("claude:",StringComparison.Ordinal) ? Palette.Claude : Palette.Codex;
    public Brush NumberBrush => _expired || _stale || _window.RemainingPercent is null or <= 10 ? ValueBrush : Palette.Text;
    public string CountdownText => _countdown;
    public string ResetDate
    {
        get
        {
            if (_window.ResetAtUnix is not { } value) return "";
            try
            {
                return DateTimeOffset.FromUnixTimeSeconds(value).ToLocalTime()
                    .ToString("ddd, d MMM · HH:mm", CultureInfo.GetCultureInfo("ru-RU"));
            }
            catch (ArgumentOutOfRangeException) { return ""; }
        }
    }
    public string ResetAbsolute
    {
        get
        {
            if (_window.ResetAtUnix is not { } value) return "Время сброса не указано сервисом";
            try { return "Сброс: " + DateTimeOffset.FromUnixTimeSeconds(value).ToLocalTime().ToString("dd MMM HH:mm:ss", CultureInfo.GetCultureInfo("ru-RU")) + " (местное время)"; }
            catch (ArgumentOutOfRangeException) { return "Время сброса не указано сервисом"; }
        }
    }
    public void Tick(DateTimeOffset now, bool stale)
    {
        var wasOld = _stale || _expired;
        var previous = _countdown;
        _stale = stale;
        _expired = _window.ResetAtUnix is { } reset && reset <= now.ToUnixTimeSeconds();
        if (_window.ResetAtUnix is not { } at) _countdown = "Время сброса не указано";
        else if (_expired) _countdown = "Ожидаем обновления";
        else
        {
            var seconds = Math.Max(0, at - now.ToUnixTimeSeconds());
            var days = seconds / 86400;
            var hours = seconds % 86400 / 3600;
            var minutes = seconds % 3600 / 60;
            var remainder = seconds % 60;
            _countdown = days > 0 ? $"Сброс через {days} д {hours} ч {minutes:00} мин"
                : hours > 0 ? $"Сброс через {hours} ч {minutes:00} мин"
                : $"Сброс через {minutes} мин {remainder:00} с";
        }
        if (previous != _countdown) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CountdownText)));
        if (wasOld != (_expired || _stale))
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RemainingLabel)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ValueBrush)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NumberBrush)));
        }
    }
}

internal sealed record WidgetSettings(double? Left = null, double? Top = null, bool Topmost = true, bool Collapsed = false, bool DockBottomRight = true, string DisplayMode = "taskbar")
{
    private static string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexLimitsWidget");
    private static string FilePath => Path.Combine(DirectoryPath, "settings.json");
    public static WidgetSettings Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<WidgetSettings>(File.ReadAllText(FilePath)) ?? new() : new(); }
        catch (Exception) { return new(); }
    }
    public static void Save(WidgetSettings settings)
    {
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            var temporary = Path.Combine(DirectoryPath, "settings.pending");
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, FilePath, true);
        }
        catch (Exception) { }
    }
}

internal static class NativeMethods
{
    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr handle);
    [DllImport("user32.dll")] public static extern IntPtr GetSystemMenu(IntPtr window, bool revert);
    [DllImport("user32.dll")] public static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr window, IntPtr parameters);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
