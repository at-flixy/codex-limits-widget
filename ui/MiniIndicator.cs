using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace CodexLimitsWidget;

public static class MiniIndicator
{
    public const double Extent = 72;
    public const double Radius = 29;
    public static LimitWindow? SelectWindow(IReadOnlyList<LimitWindow>? windows)
    {
        var known = (windows ?? Array.Empty<LimitWindow>()).Where(item => item.RemainingPercent is { } value && double.IsFinite(value)).ToArray();
        static bool IsCodex(LimitWindow window) => window.Id.Equals("codex", StringComparison.OrdinalIgnoreCase)
            || window.Id.StartsWith("codex:", StringComparison.OrdinalIgnoreCase);
        return known.FirstOrDefault(item => IsCodex(item) && item.WindowMinutes is { } minutes && Math.Abs(minutes - 10080) <= 1)
            ?? known.FirstOrDefault(IsCodex) ?? known.FirstOrDefault();
    }
    public static double? TrustedPercent(UsageSnapshot? snapshot, bool stale, bool failed, DateTimeOffset now)
    {
        if (snapshot is null || stale || failed || snapshot.Status is not ("ready" or "ok" or "success")) return null;
        var selected = SelectWindow(snapshot.Windows);
        if (selected is null || selected.ResetAtUnix is { } at && at <= now.ToUnixTimeSeconds()) return null;
        return selected.RemainingPercent is { } percent ? Math.Clamp(percent, 0, 100) : null;
    }
    public static string PercentLabel(double? value) => value is null ? "—" : value is > 0 and < 1 ? "<1%"
        : Math.Floor(value.Value).ToString("0", CultureInfo.InvariantCulture) + "%";
    public static Geometry Arc(double? percent)
    {
        if (percent is not { } value || !double.IsFinite(value) || value <= 0) return Geometry.Empty;
        value = Math.Clamp(value, 0, 100);
        if (value == 100)
        {
            var full = new EllipseGeometry(new Point(36, 36), Radius, Radius);
            full.Freeze();
            return full;
        }
        var angle = (value / 100 * 360 - 90) * Math.PI / 180;
        var end = new Point(36 + Radius * Math.Cos(angle), 36 + Radius * Math.Sin(angle));
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(new Point(36, 36 - Radius), false, false);
            context.ArcTo(end, new Size(Radius, Radius), 0, value > 50, SweepDirection.Clockwise, true, false);
        }
        geometry.Freeze();
        return geometry;
    }
    public static bool HitCircle(Point point) => Math.Pow(point.X - 36, 2) + Math.Pow(point.Y - 36, 2) <= 32 * 32;
}

public sealed class MiniPointerGesture
{
    private Point _origin;
    public bool IsDown { get; private set; }
    public bool IsDragging { get; private set; }
    public void Down(Point point) { _origin = point; IsDown = true; IsDragging = false; }
    public bool Move(Point point, double minimumX, double minimumY)
    {
        if (!IsDown || IsDragging) return false;
        if (Math.Abs(point.X - _origin.X) < minimumX && Math.Abs(point.Y - _origin.Y) < minimumY) return false;
        IsDragging = true;
        return true;
    }
    public bool Up() { var clicked = IsDown && !IsDragging; Cancel(); return clicked; }
    public void Cancel() { IsDown = false; IsDragging = false; }
}
