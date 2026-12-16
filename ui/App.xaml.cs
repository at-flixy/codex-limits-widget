using System;
using System.Threading;
using System.Windows;

namespace CodexLimitsWidget;

public partial class App : System.Windows.Application
{
    private Mutex? _instance;
    internal static string? ObservePath { get; private set; }
    internal static string? CapturePath { get; private set; }
    internal static bool ExitAfterCapture { get; private set; }
    internal static string? FixturePath { get; private set; }
    internal static bool CaptureDetails { get; private set; }
    internal static string? InteractionCheckPath { get; private set; }
    internal static bool TestInstance { get; private set; }
    internal static bool ConnectApi { get; private set; }
    internal static bool BackgroundLaunch { get; private set; }
    internal static string? TaskbarCheckPath { get; private set; }
    internal static string? ClaudeFixturePath { get; private set; }
    internal static bool IsTestRun => TestInstance || FixturePath is not null || ClaudeFixturePath is not null || InteractionCheckPath is not null || TaskbarCheckPath is not null;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        for (var i = 0; i < e.Args.Length; i++)
        {
            if (e.Args[i] == "--observe" && i+1 < e.Args.Length) ObservePath = Path.GetFullPath(e.Args[++i]);
            if (e.Args[i] == "--capture" && i + 1 < e.Args.Length)
                CapturePath = Path.GetFullPath(e.Args[++i]);
            if (e.Args[i] == "--exit-after-capture") ExitAfterCapture = true;
            if (e.Args[i] == "--fixture" && i + 1 < e.Args.Length)
                FixturePath = Path.GetFullPath(e.Args[++i]);
            if (e.Args[i] == "--capture-details") CaptureDetails = true;
            if (e.Args[i] == "--interaction-check" && i + 1 < e.Args.Length)
                InteractionCheckPath = Path.GetFullPath(e.Args[++i]);
            if (e.Args[i] == "--test-instance") TestInstance = true;
            if (e.Args[i] == "--connect-api") ConnectApi = true;
            if (e.Args[i] == "--background") BackgroundLaunch = true;
            if (e.Args[i] == "--taskbar-check" && i + 1 < e.Args.Length) TaskbarCheckPath = Path.GetFullPath(e.Args[++i]);
            if (e.Args[i] == "--claude-fixture" && i + 1 < e.Args.Length) ClaudeFixturePath = Path.GetFullPath(e.Args[++i]);
        }
        var suffix = IsTestRun ? "-test-" + Environment.ProcessId : "";
        _instance = new Mutex(true, "Local\\CodexLimitsWidget-" + Environment.UserName + suffix, out var first);
        if (!first)
        {
            if (!BackgroundLaunch)
                System.Windows.MessageBox.Show("Виджет уже запущен. Откройте его через значок в трее.", "Codex Limits", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }
        Palette.Apply(TaskbarHost.IsLightTheme());
        MainWindow = new MainWindow();
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        base.OnExit(e);
    }
}
