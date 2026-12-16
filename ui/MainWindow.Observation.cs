using System.Diagnostics;
using System.Text.Json;
using System.Windows.Interop;
using System.Windows.Threading;

namespace CodexLimitsWidget;
public partial class MainWindow
{
    // Opt-in, bounded observation of the running app. Never triggers a refresh.
    private void ObserveUpdates(string path)
    {
        var sampling = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        var start = Stopwatch.StartNew();
        var began = DateTimeOffset.UtcNow;
        var records = new List<object>();
        nint first = 0;
        int samples = 0, gaps = 0, replacements = 0;
        double last = -1, longest = 0;
        var changes = (DateTimeOffset.MinValue,DateTimeOffset.MinValue,DateTimeOffset.MinValue);
        sampling.Tick += (_,_) =>
        {
            var elapsed = start.Elapsed.TotalSeconds;
            if (last >= 0) longest = Math.Max(longest,elapsed-last);
            last = elapsed;
            if (_taskbar is { IsAttached: true } host && TaskbarHost.Native.IsWindowVisible(host.Handle))
            {
                if (first != 0 && first != host.Handle) replacements++;
                first = host.Handle;
                samples++;
            }
            else if (first != 0) gaps++;
            var now = (_snapshot?.FetchedAt ?? default, _claudeSnapshot?.FetchedAt ?? default,_balance?.ObservedAt ?? default);
            var finish = elapsed >= 340 || _exit;
            if (now != changes || finish)
            {
                changes = now;
                records.Add(new { seconds = Math.Round(elapsed,1), codex = now.Item1, claude = now.Item2, api = now.Item3,
                    codexReady = !_stale && _snapshot?.Status == "ready", claudeReady = !_claudeStale && _claudeSnapshot?.Status == "ready",
                    apiFresh = ApiFresh, attached = _taskbar?.IsAttached, apiConnected = _sync && !_needsLogin });
            }
            if (finish) sampling.Stop();
            if (samples % 20 != 0 && !finish && elapsed > 8) return;
            try
            {
                File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(new { began, seconds = Math.Round(elapsed,1), samples, gaps, replacements,
                    longestIntervalSeconds = Math.Round(longest,2), records },new JsonSerializerOptions { WriteIndented = true }));
                File.Move(path + ".tmp",path,true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { sampling.Stop(); }
        };
        sampling.Start();
    }
}
