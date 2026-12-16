using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using WpfBrush = System.Windows.Media.SolidColorBrush;

namespace CodexLimitsWidget;

// Keep native menu selection, accelerators, DPI and check-state semantics.
internal sealed class WidgetMenuRenderer : ToolStripRenderer
{
    private static Color ColorOf(System.Windows.Media.Brush brush)
    {
        var c = ((WpfBrush)brush).Color;
        return Color.FromArgb(c.R, c.G, c.B);
    }
    private static Color Token(string name) =>
        ColorOf((WpfBrush)System.Windows.Application.Current.Resources[name]);
    private static int Px(ToolStrip? strip, int value) => (int)Math.Round((strip?.DeviceDpi ?? 96) * value / 96d);
    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var fill = new SolidBrush(Token("WindowBrush"));
        e.Graphics.FillRectangle(fill, e.AffectedBounds);
    }
    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var edge = new Pen(Token("EdgeBrush"));
        e.Graphics.DrawRectangle(edge, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
    }
    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        int S(int value) => Px(e.ToolStrip, value);
        var g = e.Graphics;
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (e.Item.Selected)
        {
            using var fill = new SolidBrush(Token("HoverBrush"));
            g.FillRoundedRectangle(fill, new Rectangle(S(3), 0, e.Item.Width - S(6), e.Item.Height), new Size(S(6), S(6)));
        }
        if (e.Item.Tag is System.Windows.Media.Brush tint)
        {
            using var pen = new Pen(ColorOf(tint), S(2));
            g.DrawEllipse(pen, S(10), (e.Item.Height - S(9)) / 2, S(9), S(9));
        }
        g.Restore(state);
    }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = !e.Item.Enabled ? Token("MutedBrush")
            : e.Text != e.Item.Text && e.Item.Tag is System.Windows.Media.Brush tint ? ColorOf(tint) : Token("TextBrush");
        var bounds = e.TextRectangle;
        bounds.Y = (e.Item.Height - bounds.Height) / 2;
        e.TextRectangle = bounds;
        base.OnRenderItemText(e);
    }
    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        var inset = Px(e.ToolStrip, 10);
        using var line = new Pen(Token("LineBrush"));
        e.Graphics.DrawLine(line, inset, e.Item.Height / 2, e.Item.Width - inset, e.Item.Height / 2);
    }
    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        int S(int value) => Px(e.ToolStrip, value);
        var g = e.Graphics;
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(Token("AccentBrush"), S(2)) { LineJoin = LineJoin.Round };
        int mid = e.Item.Height / 2;
        g.DrawLines(pen, new Point[] { new(S(9),mid), new(S(13),mid+S(4)), new(S(20),mid-S(4)) });
        g.Restore(state);
    }
}
