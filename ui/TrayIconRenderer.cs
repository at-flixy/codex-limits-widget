using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;

namespace CodexLimitsWidget;

/// <summary>Draws a quota number directly at the notification area's native pixel size.</summary>
/// <remarks>
/// Original implementation for this widget; no upstream source is copied.
/// A returned bitmap or icon is owned by the caller and must be disposed.
/// Pass null for an untrusted, expired, or unavailable sample.
/// </remarks>
public static class TrayIconRenderer
{
    private const int SmCxSmIcon = 49;

    public static int GetNativeIconSize()
    {
        var size = GetSystemMetrics(SmCxSmIcon);
        return size > 0 ? size : 16;
    }

    /// <summary>Omits the percent suffix to keep the native icon's number readable.</summary>
    public static string FormatRemaining(double? remainingPercent)
    {
        if (remainingPercent is not { } value || !double.IsFinite(value) || value < 0 || value > 100)
            return "—";
        if (value is > 0 and < 1) return "<1";
        return Math.Floor(value).ToString("0", CultureInfo.InvariantCulture);
    }

    public static Icon Render(double? remainingPercent, bool useLightTheme, int? pixelSize = null)
    {
        using var bitmap = RenderBitmap(remainingPercent, useLightTheme, pixelSize);
        var nativeIcon = bitmap.GetHicon();
        try
        {
            using var borrowed = Icon.FromHandle(nativeIcon);
            return (Icon)borrowed.Clone();
        }
        finally
        {
            DestroyIcon(nativeIcon);
        }
    }

    public static Bitmap RenderBitmap(double? remainingPercent, bool useLightTheme, int? pixelSize = null)
    {
        var size = pixelSize ?? GetNativeIconSize();
        if (size is < 8 or > 256) throw new ArgumentOutOfRangeException(nameof(pixelSize));

        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        try
        {
            using var graphics = Graphics.FromImage(bitmap);
            graphics.Clear(Color.Transparent);
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;

            using var brush = new SolidBrush(useLightTheme
                ? Color.FromArgb(26, 32, 42)
                : Color.FromArgb(243, 246, 250));
            var label = FormatRemaining(remainingPercent);
            if (label == "—")
            {
                // Keep the unavailable marker visible at 16px instead of reducing
                // a font's thin em dash to a partially transparent scanline.
                var width = (int)Math.Round(size * .65);
                var height = Math.Max(2, (int)Math.Round(size * .09));
                graphics.FillRectangle(brush, (size - width) / 2, (size - height) / 2, width, height);
                return bitmap;
            }

            // A path keeps only glyph alpha on the transparent surface. ClearType
            // assumes an opaque background and would add colored fringes here.
            using var family = new FontFamily("Segoe UI");
            using var format = new StringFormat(StringFormat.GenericTypographic);
            using var glyphs = new GraphicsPath();
            glyphs.AddString(label, family, (int)FontStyle.Bold,
                100, PointF.Empty, format);
            var bounds = glyphs.GetBounds();
            var inset = Math.Max(1f, size / 24f);
            var content = size - 2 * inset;
            var scale = Math.Min(content / bounds.Width, content / bounds.Height);
            using var fit = new Matrix();
            fit.Translate(-bounds.X, -bounds.Y);
            fit.Scale(scale, scale, MatrixOrder.Append);
            fit.Translate((size - bounds.Width * scale) / 2f,
                (size - bounds.Height * scale) / 2f, MatrixOrder.Append);
            glyphs.Transform(fit);

            graphics.FillPath(brush, glyphs);
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);
}
