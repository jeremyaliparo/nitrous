using Nitrous.Localization;
using Nitrous.Managers;
using Nitrous.Ui.Charts;

namespace Nitrous.Ui;

/// <summary>
/// Choice lists and reads shared by the dashboard, the OSD and the tray. The dashboard writes
/// these preferences; the tray and OSD are separate windows and read them when they draw.
/// </summary>
internal static class UiPreferences
{
    public static readonly string[] OsdPositions =
        ["Bottom centre", "Top centre", "Bottom right", "Bottom left"];

    public static string[] OsdPositionLabels => Array.ConvertAll(OsdPositions, Loc.T);

    public static readonly int[] OsdDurations = [1, 2, 3, 4];
    public static readonly int[] OsdSizes = [80, 90, 100, 110, 120];

    public static readonly string[] OsdDesigns = ["Card", "Compact", "Minimal", "Nitro"];

    public static string[] OsdDesignLabels => Array.ConvertAll(OsdDesigns, Loc.T);

    public enum ToastDesign
    {
        Card,
        Compact,
        Minimal,
        Nitro
    }

    public static ToastDesign OsdDesign
    {
        get
        {
            var saved = SettingsManager.Get("OsdDesign", nameof(ToastDesign.Card));
            return Enum.TryParse<ToastDesign>(saved, ignoreCase: true, out var design)
                ? design
                : ToastDesign.Card;
        }
    }

    /// <summary>The design's authored size; the toast scale and the user's size choice work from it.</summary>
    public static (int Width, int Height) SizeOf(ToastDesign design) => design switch
    {
        ToastDesign.Compact => (300, 76),
        ToastDesign.Minimal => (240, 60),
        _ => (360, 96)
    };

    public static readonly string[] TrayIconStyles = ["logo", "nitrous-mono", "nitro-mono", "mode", "temperature"];
    public static string[] TrayIconLabels =>
        [Loc.T("Nitrous"), Loc.T("Nitrous monochrome"), Loc.T("Nitro monochrome"), Loc.T("Mode colour"), Loc.T("CPU + GPU temperatures")];

    public static readonly ChartMotionMode[] ChartAnimationModes =
    [
        ChartMotionMode.Smooth,
        ChartMotionMode.Balanced,
        ChartMotionMode.PowerSaving,
        ChartMotionMode.Off
    ];

    public static string[] ChartAnimationLabels =>
    [
        Loc.T("Smooth"),
        Loc.T("Balanced"),
        Loc.T("Power saving"),
        Loc.T("Off")
    ];

    public static readonly SmoothScrollMode[] SmoothScrollModes =
    [
        SmoothScrollMode.Smooth,
        SmoothScrollMode.Snappy,
        SmoothScrollMode.Gentle,
        SmoothScrollMode.Off
    ];

    public static string[] SmoothScrollLabels =>
    [
        Loc.T("Smooth"),
        Loc.T("Snappy"),
        Loc.T("Gentle"),
        Loc.T("Off")
    ];

    public static readonly int[] TrayRefreshOptions = [1, 2, 3, 4, 5];
    public static string[] TrayRefreshLabels => Array.ConvertAll(TrayRefreshOptions, seconds => seconds == 1 ? Loc.T("1 second") : Loc.F("{0} seconds", seconds));
    public static int TrayRefreshSeconds => Nearest(SettingsManager.Get("TrayRefreshSeconds", 3), TrayRefreshOptions);

    public static string OsdPosition
    {
        get
        {
            var saved = SettingsManager.Get("OsdPosition", OsdPositions[0]);
            return Array.IndexOf(OsdPositions, saved) >= 0 ? saved : OsdPositions[0];
        }
    }

    public static int OsdDurationSeconds => Nearest(SettingsManager.Get("OsdDuration", 2), OsdDurations);

    public static int OsdSizePercent => Nearest(SettingsManager.Get("OsdSize", 100), OsdSizes);

    public static string TrayIconStyle
    {
        get
        {
            var saved = SettingsManager.Get("TrayIconStyle", TrayIconStyles[0]);
            return Array.IndexOf(TrayIconStyles, saved) >= 0 ? saved : TrayIconStyles[0];
        }
    }

    /// <summary>Closest allowed choice, so a hand-edited registry value cannot scale the OSD absurdly.</summary>
    private static int Nearest(int value, int[] allowed)
    {
        var best = allowed[0];
        foreach (var candidate in allowed)
        {
            if (Math.Abs(candidate - value) < Math.Abs(best - value))
                best = candidate;
        }

        return best;
    }
}
