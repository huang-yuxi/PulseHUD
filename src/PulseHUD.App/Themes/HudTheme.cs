using System.Windows.Media;
using PulseHUD.Core.Models;
using MediaColor = System.Windows.Media.Color;
using MediaBrush = System.Windows.Media.Brush;

namespace PulseHUD.App.Themes;

public sealed record HudTheme(
    string Name,
    MediaBrush PanelBackground,
    MediaBrush CardBackground,
    MediaBrush PanelBorder,
    MediaBrush DividerBrush,
    MediaBrush TextPrimary,
    MediaBrush TextMuted,
    MediaBrush FpsAccent,
    MediaBrush GpuAccent,
    MediaBrush CpuAccent,
    MediaBrush RamAccent,
    MediaBrush WarnBrush,
    MediaBrush CriticalBrush,
    MediaColor SparklineStrokeColor,
    MediaColor SparklineFillColor,
    MediaColor PowerSparkColor
)
{
    public MediaBrush ResolveAlertBrush(AlertSeverity severity, MediaBrush normalBrush) => severity switch
    {
        AlertSeverity.Critical => CriticalBrush,
        AlertSeverity.Warning => WarnBrush,
        _ => normalBrush
    };

    private static SolidColorBrush Freeze(string hex)
    {
        var color = (MediaColor)System.Windows.Media.ColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static MediaColor ParseColor(string hex) =>
        (MediaColor)System.Windows.Media.ColorConverter.ConvertFromString(hex);

    public static readonly IReadOnlyList<string> AvailableThemes = new[]
    {
        "Obsidian",
        "MidnightGlass",
        "Mono",
        "Amber"
    };

    public static HudTheme Get(string? name) => (name ?? "Obsidian") switch
    {
        "MidnightGlass" => new HudTheme(
            Name: "MidnightGlass",
            PanelBackground: Freeze("#CC0F172A"),
            CardBackground: Freeze("#801E293B"),
            PanelBorder: Freeze("#3894A3B8"),
            DividerBrush: Freeze("#3394A3B8"),
            TextPrimary: Freeze("#F8FAFC"),
            TextMuted: Freeze("#94A3B8"),
            FpsAccent: Freeze("#2DD4BF"),
            GpuAccent: Freeze("#38BDF8"),
            CpuAccent: Freeze("#818CF8"),
            RamAccent: Freeze("#CBD5E1"),
            WarnBrush: Freeze("#FBBF24"),
            CriticalBrush: Freeze("#F87171"),
            SparklineStrokeColor: ParseColor("#2DD4BF"),
            SparklineFillColor: ParseColor("#332DD4BF"),
            PowerSparkColor: ParseColor("#38BDF8")),

        "Mono" => new HudTheme(
            Name: "Mono",
            PanelBackground: Freeze("#CC09090B"),
            CardBackground: Freeze("#6618181B"),
            PanelBorder: Freeze("#33FFFFFF"),
            DividerBrush: Freeze("#2BFFFFFF"),
            TextPrimary: Freeze("#FAFAFA"),
            TextMuted: Freeze("#A1A1AA"),
            FpsAccent: Freeze("#FFFFFF"),
            GpuAccent: Freeze("#E4E4E7"),
            CpuAccent: Freeze("#D4D4D8"),
            RamAccent: Freeze("#A1A1AA"),
            WarnBrush: Freeze("#FBBF24"),
            CriticalBrush: Freeze("#F87171"),
            SparklineStrokeColor: ParseColor("#E4E4E7"),
            SparklineFillColor: ParseColor("#28FFFFFF"),
            PowerSparkColor: ParseColor("#A1A1AA")),

        "Amber" => new HudTheme(
            Name: "Amber",
            PanelBackground: Freeze("#D4120E0A"),
            CardBackground: Freeze("#77241B12"),
            PanelBorder: Freeze("#44F59E0B"),
            DividerBrush: Freeze("#33F59E0B"),
            TextPrimary: Freeze("#FEF3C7"),
            TextMuted: Freeze("#B49A74"),
            FpsAccent: Freeze("#FBBF24"),
            GpuAccent: Freeze("#FB923C"),
            CpuAccent: Freeze("#FDE68A"),
            RamAccent: Freeze("#D6C2A3"),
            WarnBrush: Freeze("#F97316"),
            CriticalBrush: Freeze("#EF4444"),
            SparklineStrokeColor: ParseColor("#FBBF24"),
            SparklineFillColor: ParseColor("#33F59E0B"),
            PowerSparkColor: ParseColor("#FB923C")),

        _ => new HudTheme(
            Name: "Obsidian",
            PanelBackground: Freeze("#D60A0D12"),
            CardBackground: Freeze("#78151A24"),
            PanelBorder: Freeze("#2CFFFFFF"),
            DividerBrush: Freeze("#26FFFFFF"),
            TextPrimary: Freeze("#F1F5F9"),
            TextMuted: Freeze("#8B95A5"),
            FpsAccent: Freeze("#34D399"),
            GpuAccent: Freeze("#38BDF8"),
            CpuAccent: Freeze("#A78BFA"),
            RamAccent: Freeze("#94A3B8"),
            WarnBrush: Freeze("#FBBF24"),
            CriticalBrush: Freeze("#F87171"),
            SparklineStrokeColor: ParseColor("#34D399"),
            SparklineFillColor: ParseColor("#3034D399"),
            PowerSparkColor: ParseColor("#38BDF8"))
    };
}
