using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace CodexLimitsWidget;

internal static class Palette
{
    public static bool Light { get; private set; }
    public static readonly Brush Blue = WidgetColors.Brush("#8CB9FF"), BlueLight = WidgetColors.Brush("#2059AC");
    public static readonly Brush Peach = WidgetColors.Brush("#FFA677"), PeachLight = WidgetColors.Brush("#AC401A");
    private static readonly Brush Green = WidgetColors.Brush("#62DFC0"), GreenLight = WidgetColors.Brush("#006E57");
    private static readonly Brush AmberLight = WidgetColors.Brush("#905400"), RedLight = WidgetColors.Brush("#B42C33");
    private static readonly Brush GrayLight = WidgetColors.Brush("#536075");
    public static Brush Codex => Light ? BlueLight : Blue;
    public static Brush Claude => Light ? PeachLight : Peach;
    public static Brush Text => (Brush)Application.Current.Resources["TextBrush"];
    public static Brush Muted => Light ? GrayLight : WidgetColors.Muted;
    public static Brush Warning => Light ? AmberLight : WidgetColors.Warning;
    public static Brush Danger => Light ? RedLight : WidgetColors.Danger;
    public static Brush Balance(string? level, bool light) => level switch
    {
        "low" => light ? RedLight : WidgetColors.Danger,
        "medium" => light ? AmberLight : WidgetColors.Warning,
        "normal" => light ? GreenLight : Green,
        _ => light ? GrayLight : WidgetColors.Muted
    };
    internal static void Apply(bool light)
    {
        Light = light;
        var resources = Application.Current.Resources;
        resources["WindowBrush"] = WidgetColors.Brush(light ? "#FDFEFF" : "#191D26");
        resources["TextBrush"] = WidgetColors.Brush(light ? "#141C2B" : "#F5F8FF");
        resources["MutedBrush"] = Muted;
        resources["ExhaustedBrush"] = Danger;
        resources["AccentBrush"] = Codex;
        resources["EdgeBrush"] = WidgetColors.Brush(light ? "#CDD4E0" : "#3C424E");
        resources["LineBrush"] = WidgetColors.Brush(light ? "#E3E9F2" : "#323745");
        resources["TrackBrush"] = WidgetColors.Brush(light ? "#DDE5F0" : "#373F50");
        resources["ChipBrush"] = WidgetColors.Brush(light ? "#F1F4F9" : "#212632");
        resources["HoverBrush"] = WidgetColors.Brush(light ? "#DFE7F4" : "#303849");
    }
}

public sealed class BalanceColorConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        => Palette.Balance(values[0] as string, values[1] is true);
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
