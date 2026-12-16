using System.Windows;
using System.Windows.Media;

namespace CodexLimitsWidget;

// Shared by the desktop button and the quota rows. The tiny taskbar rings
// use a continuous arc because individual marks would be subpixel there.
public sealed class QuotaDial : FrameworkElement
{
    private const FrameworkPropertyMetadataOptions Paint = FrameworkPropertyMetadataOptions.AffectsRender;
    public static readonly DependencyProperty PercentProperty = DependencyProperty.Register(
        nameof(Percent), typeof(double), typeof(QuotaDial), new FrameworkPropertyMetadata(0d, Paint));
    public static readonly DependencyProperty InkProperty = DependencyProperty.Register(
        nameof(Ink), typeof(Brush), typeof(QuotaDial), new FrameworkPropertyMetadata(null, Paint));
    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(
        nameof(Track), typeof(Brush), typeof(QuotaDial), new FrameworkPropertyMetadata(null, Paint));

    public double Percent { get => (double)GetValue(PercentProperty); set => SetValue(PercentProperty, value); }
    public Brush Ink { get => (Brush)GetValue(InkProperty); set => SetValue(InkProperty, value); }
    public Brush Track { get => (Brush)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        var diameter = Math.Min(RenderSize.Width, RenderSize.Height);
        if (diameter < 1) return;
        int count = diameter < 72 ? 40 : 50;
        var width = diameter * 1.85 / count;
        var outer = (diameter - width) / 2;
        var inner = outer - diameter * 0.064;
        var marks = double.IsFinite(Percent) ? Math.Clamp(Percent, 0, 100) * count / 100 : 0;
        Pen Stroke(Brush color) => new(color, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var active = Stroke(Ink);
        var quiet = Stroke(Track);
        dc.PushTransform(new TranslateTransform(RenderSize.Width / 2, RenderSize.Height / 2));
        for (int i = 0; i < count; i++)
        {
            var (sin, cos) = Math.SinCos((i + 0.5) * Math.Tau / count);
            var from = new Point(inner * sin, -inner * cos);
            var to = new Point(outer * sin, -outer * cos);
            dc.DrawLine(i + 1 <= marks ? active : quiet, from, to);
            if (i < marks && marks < i + 1)
                dc.DrawLine(active, from, from + (to - from) * (marks - i));
        }
        dc.Pop();
    }
}
