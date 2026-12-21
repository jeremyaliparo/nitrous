using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.Linq;
using Microsoft.Win32;
using Nitrous.Localization;
using Nitrous.Managers;

namespace Nitrous.Ui;

[Flags]
internal enum MonitorMetric
{
    None = 0,
    CpuTemp = 1 << 0,
    CpuLoad = 1 << 1,
    CpuClock = 1 << 2,
    CpuFan = 1 << 3,
    GpuTemp = 1 << 4,
    GpuLoad = 1 << 5,
    GpuClock = 1 << 6,
    GpuPower = 1 << 7,
    GpuVram = 1 << 8,
    GpuFan = 1 << 9,
    Ram = 1 << 10,
    Battery = 1 << 11,
    PowerMode = 1 << 12,
    Fps = 1 << 13,
    FrameTime = 1 << 14,
    AverageFps = 1 << 15,
    LowFps1 = 1 << 16,
    LowFps01 = 1 << 17,
    FrameMetrics = Fps | FrameTime | AverageFps | LowFps1 | LowFps01
}

internal enum OverlayDesign
{
    Nitro,
    Card,
    Pill,
    Minimal,
    Meters
}

internal enum OverlayLayout
{
    Horizontal,
    Vertical
}

internal enum OverlayThemeMode
{
    MatchTheme,
    Dark,
    Light
}

internal readonly record struct OverlayPalette(
    bool IsLight,
    Color Background,
    Color SurfaceAlt,
    Color Border,
    Color Accent,
    Color GpuAccent,
    Color TextPrimary,
    Color TextMuted,
    Color Divider,
    Color Track,
    Color Warn,
    Color Danger,
    Color Success);

internal readonly record struct MonitorOverlayConfig(
    bool Enabled,
    OverlayDesign Design,
    OverlayLayout Layout,
    string Position,
    int SizePercent,
    int OpacityPercent,
    OverlayThemeMode ThemeMode,
    string FontChoice,
    int IntervalMs,
    bool ThermalColor,
    MonitorMetric Metrics);

/// <summary>
/// Persisted preferences, metric metadata, and zero-WPF theme/font resolution for the
/// hardware monitor overlay. Shared by the dashboard UI and the WinForms tray process.
/// </summary>
internal static class MonitorOverlayPreferences
{
    public const string EnabledKey = "MonitorOverlayEnabled";
    public const string DesignKey = "MonitorOverlayDesign";
    public const string LayoutKey = "MonitorOverlayLayout";
    public const string PositionKey = "MonitorOverlayPosition";
    public const string SizeKey = "MonitorOverlaySize";
    public const string OpacityKey = "MonitorOverlayOpacity";
    public const string ThemeKey = "MonitorOverlayTheme";
    public const string FontKey = "MonitorOverlayFont";
    public const string IntervalKey = "MonitorOverlayIntervalMs";
    public const string ThermalColorKey = "MonitorOverlayThermalColor";
    public const string MetricsKey = "MonitorOverlayMetrics";

    public const string FontMatchTheme = "match";
    public const string FontAuto = "auto";
    public const string DefaultMetricsString = "cpu_temp,cpu_load,gpu_temp,gpu_load,ram";

    public static readonly string[] Designs = ["Nitro", "Card", "Pill", "Minimal", "Meters"];
    public static string[] DesignLabels => Array.ConvertAll(Designs, Loc.T);
    public static readonly string[] Layouts = ["Horizontal", "Vertical"];
    public static string[] LayoutLabels => Array.ConvertAll(Layouts, Loc.T);
    public static readonly string[] Positions =
        ["Top left", "Top centre", "Top right", "Bottom left", "Bottom centre", "Bottom right"];
    public static string[] PositionLabels => Array.ConvertAll(Positions, Loc.T);
    public static readonly int[] Sizes = [80, 90, 100, 110, 125, 150];
    public static readonly string[] ThemeModes = ["Match theme", "Dark", "Light"];
    public static string[] ThemeModeLabels => Array.ConvertAll(ThemeModes, Loc.T);
    public static readonly int[] IntervalsMs = [500, 1000, 2000, 5000];
    public static string[] IntervalLabels =>
        [Loc.T("0.5 seconds"), Loc.T("1 second"), Loc.T("2 seconds"), Loc.T("5 seconds")];

    public static readonly (MonitorMetric Flag, string Id, string Label, string ShortGroup)[] MetricDefinitions =
    [
        (MonitorMetric.CpuTemp, "cpu_temp", "CPU TEMP", "CPU"),
        (MonitorMetric.CpuLoad, "cpu_load", "CPU LOAD", "CPU"),
        (MonitorMetric.CpuClock, "cpu_clock", "CPU CLOCK", "CPU"),
        (MonitorMetric.CpuFan, "cpu_fan", "CPU FAN", "CPU"),
        (MonitorMetric.GpuTemp, "gpu_temp", "GPU TEMP", "GPU"),
        (MonitorMetric.GpuLoad, "gpu_load", "GPU LOAD", "GPU"),
        (MonitorMetric.GpuClock, "gpu_clock", "GPU CLOCK", "GPU"),
        (MonitorMetric.GpuPower, "gpu_power", "GPU POWER", "GPU"),
        (MonitorMetric.GpuVram, "gpu_vram", "GPU VRAM", "GPU"),
        (MonitorMetric.GpuFan, "gpu_fan", "GPU FAN", "GPU"),
        (MonitorMetric.Ram, "ram", "RAM", "SYS"),
        (MonitorMetric.Battery, "battery", "BATTERY", "SYS"),
        (MonitorMetric.PowerMode, "power_mode", "POWER MODE", "SYS"),
        (MonitorMetric.Fps, "fps", "FPS", "FRAMES"),
        (MonitorMetric.FrameTime, "frame_time", "FRAME TIME", "FRAMES"),
        (MonitorMetric.AverageFps, "average_fps", "AVG FPS", "FRAMES"),
        (MonitorMetric.LowFps1, "low_fps_1", "1% LOW FPS", "FRAMES"),
        (MonitorMetric.LowFps01, "low_fps_01", "0.1% LOW FPS", "FRAMES")
    ];

    private static readonly (string Name, string Hex)[] NamedAccents =
    [
        ("Violet", "#B388FF"),
        ("Blue", "#5B9DFF"),
        ("Cyan", "#2FD4E6"),
        ("Green", "#34C759"),
        ("Amber", "#FFB020"),
        ("Orange", "#FF8A3D"),
        ("Pink", "#FF6FB5")
    ];

    private static HashSet<string>? _installedFonts;
    private static string? _defaultUiFont;
    private static readonly object FontLock = new();

    public static bool Enabled
    {
        get => SettingsManager.Get(EnabledKey, 0) == 1;
        set => SettingsManager.Save(EnabledKey, value ? 1 : 0);
    }

    public static OverlayDesign Design
    {
        get
        {
            var saved = SettingsManager.Get(DesignKey, nameof(OverlayDesign.Nitro));
            return Enum.TryParse<OverlayDesign>(saved, ignoreCase: true, out var design)
                ? design
                : OverlayDesign.Nitro;
        }
    }

    public static OverlayLayout Layout
    {
        get
        {
            var saved = SettingsManager.Get(LayoutKey, nameof(OverlayLayout.Horizontal));
            return Enum.TryParse<OverlayLayout>(saved, ignoreCase: true, out var layout)
                ? layout
                : OverlayLayout.Horizontal;
        }
    }

    public static string Position
    {
        get
        {
            var saved = SettingsManager.Get(PositionKey, Positions[0]);
            return Array.IndexOf(Positions, saved) >= 0 ? saved : Positions[0];
        }
    }

    public static int SizePercent => Nearest(SettingsManager.Get(SizeKey, 100), Sizes);

    public static int OpacityPercent => Math.Clamp(SettingsManager.Get(OpacityKey, 85), 0, 100);

    public static OverlayThemeMode ThemeMode
    {
        get
        {
            var saved = SettingsManager.Get(ThemeKey, ThemeModes[0]);
            if (string.Equals(saved, "Dark", StringComparison.OrdinalIgnoreCase))
                return OverlayThemeMode.Dark;
            if (string.Equals(saved, "Light", StringComparison.OrdinalIgnoreCase))
                return OverlayThemeMode.Light;
            return OverlayThemeMode.MatchTheme;
        }
    }

    public static string ThemeModeLabel(OverlayThemeMode mode) => mode switch
    {
        OverlayThemeMode.Dark => ThemeModes[1],
        OverlayThemeMode.Light => ThemeModes[2],
        _ => ThemeModes[0]
    };

    public static string FontChoice
    {
        get
        {
            var saved = SettingsManager.Get(FontKey, FontMatchTheme);
            return string.IsNullOrWhiteSpace(saved) ? FontMatchTheme : saved.Trim();
        }
    }

    public static int IntervalMs => Nearest(SettingsManager.Get(IntervalKey, 1000), IntervalsMs);

    public static bool ThermalColor => SettingsManager.Get(ThermalColorKey, 1) == 1;

    public static MonitorMetric Metrics
    {
        get
        {
            return SettingsManager.TryGet<string>(MetricsKey, out var saved)
                ? ParseMetrics(saved)
                : ParseMetrics(DefaultMetricsString);
        }
    }

    public static MonitorOverlayConfig CurrentConfig() => new(
        Enabled,
        Design,
        Layout,
        Position,
        SizePercent,
        OpacityPercent,
        ThemeMode,
        FontChoice,
        IntervalMs,
        ThermalColor,
        Metrics);

    public static MonitorMetric ParseMetrics(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return MonitorMetric.None;

        var result = MonitorMetric.None;
        var tokens = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var token in tokens)
        {
            foreach (var def in MetricDefinitions)
            {
                if (string.Equals(def.Id, token, StringComparison.OrdinalIgnoreCase))
                {
                    result |= def.Flag;
                    break;
                }
            }
        }

        return result;
    }

    public static string SerializeMetrics(MonitorMetric metrics)
    {
        if (metrics == MonitorMetric.None)
            return string.Empty;

        var parts = new List<string>(MetricDefinitions.Length);
        foreach (var def in MetricDefinitions)
        {
            if ((metrics & def.Flag) != 0)
                parts.Add(def.Id);
        }

        return string.Join(",", parts);
    }

    /// <summary>
    /// Resolves colours from the active dashboard's saved theme keys (or forced Dark/Light)
    /// without importing WPF.
    /// </summary>
    public static OverlayPalette ResolveThemePalette(OverlayThemeMode mode, int backgroundOpacityPercent)
    {
        var prefix = DashboardModes.IsDesktop ? "Desktop" : string.Empty;
        var isLight = mode switch
        {
            OverlayThemeMode.Light => true,
            OverlayThemeMode.Dark => false,
            _ => ResolveDashboardLight(prefix)
        };

        var surfaceKey = prefix + (isLight ? "LightBackgroundChoice" : "BackgroundChoice");
        var surfaceName = SettingsManager.Get(surfaceKey, string.Empty);
        if (string.IsNullOrWhiteSpace(surfaceName))
            surfaceName = SettingsManager.Get(isLight ? "LightBackgroundChoice" : "BackgroundChoice", string.Empty);

        var accentKey = prefix + (isLight ? "LightAccentChoice" : "AccentChoice");
        var accentChoice = SettingsManager.Get(accentKey, string.Empty);
        if (string.IsNullOrWhiteSpace(accentChoice))
            accentChoice = SettingsManager.Get(isLight ? "LightAccentChoice" : "AccentChoice", string.Empty);

        var rawAccent = ResolveAccentColor(accentChoice, isLight);
        var accent = isLight
            ? ClampLuminance(rawAccent, 0.08, 0.18)
            : ClampLuminance(rawAccent, 0.16, 0.70);

        var gpuAccent = ResolveGpuAccent(accent, isLight);
        var opacity = Math.Clamp(backgroundOpacityPercent, 0, 100);
        var alpha = (byte)Math.Round(255.0 * opacity / 100.0);
        var altAlpha = (byte)Math.Round(255.0 * Math.Min(100, opacity + 4) / 100.0);
        var borderAlpha = opacity == 0 ? (byte)0 : (byte)Math.Max(22, Math.Round((isLight ? 48.0 : 54.0) * opacity / 100.0));

        var bgRgb = isLight ? LightSurfaceRgb(surfaceName) : DarkSurfaceRgb(surfaceName);
        var altRgb = isLight ? Shade(bgRgb, 8) : Lift(bgRgb, 7);
        var borderRgb = isLight ? Color.FromArgb(0, 0, 0) : Color.FromArgb(255, 255, 255);

        return new OverlayPalette(
            IsLight: isLight,
            Background: Color.FromArgb(alpha, bgRgb.R, bgRgb.G, bgRgb.B),
            SurfaceAlt: Color.FromArgb(altAlpha, altRgb.R, altRgb.G, altRgb.B),
            Border: Color.FromArgb(borderAlpha, borderRgb.R, borderRgb.G, borderRgb.B),
            Accent: accent,
            GpuAccent: gpuAccent,
            TextPrimary: isLight ? Color.FromArgb(255, 22, 22, 26) : Color.FromArgb(255, 242, 244, 248),
            TextMuted: isLight ? Color.FromArgb(255, 104, 106, 118) : Color.FromArgb(255, 142, 148, 166),
            Divider: isLight ? Color.FromArgb(55, 22, 22, 26) : Color.FromArgb(46, 255, 255, 255),
            Track: isLight ? Color.FromArgb(70, 22, 22, 26) : Color.FromArgb(55, 255, 255, 255),
            Warn: isLight ? Color.FromArgb(255, 154, 91, 0) : Color.FromArgb(255, 245, 158, 11),
            Danger: isLight ? Color.FromArgb(255, 180, 35, 24) : Color.FromArgb(255, 255, 58, 74),
            Success: isLight ? Color.FromArgb(255, 27, 127, 58) : Color.FromArgb(255, 16, 185, 129));
    }

    public static (string LabelFont, string ValueFont) ResolveFontFamilies() =>
        ResolveFontFamilies(FontChoice);

    public static (string LabelFont, string ValueFont) ResolveFontFamilies(string fontChoice)
    {
        var choice = string.IsNullOrWhiteSpace(fontChoice) ? FontMatchTheme : fontChoice.Trim();
        var isDesktop = DashboardModes.IsDesktop;
        var prefix = isDesktop ? "Desktop" : string.Empty;

        if (string.Equals(choice, FontMatchTheme, StringComparison.OrdinalIgnoreCase))
        {
            choice = SettingsManager.Get(prefix + "FontChoice", FontAuto);
            if (string.IsNullOrWhiteSpace(choice))
                choice = FontAuto;
        }

        if (!string.Equals(choice, FontAuto, StringComparison.OrdinalIgnoreCase))
        {
            var matched = FindInstalledFont(choice);
            if (matched is not null)
                return (matched, matched);
        }

        if (isDesktop)
        {
            var ui = FindInstalledFont("Bahnschrift") ?? DefaultUiFont();
            var num = FindInstalledFont("Cascadia Mono") ?? FindInstalledFont("Consolas") ?? ui;
            return (ui, num);
        }

        var systemUi = DefaultUiFont();
        return (systemUi, systemUi);
    }

    /// <summary>
    /// Creates a GDI+ Font while checking style availability so single-weight user fonts
    /// never throw ArgumentException on FontStyle.Bold.
    /// </summary>
    public static Font CreateSafeFont(string familyName, float pixelSize, FontStyle preferredStyle)
    {
        FontFamily family;
        try
        {
            family = new FontFamily(familyName);
        }
        catch
        {
            family = new FontFamily("Segoe UI");
        }

        try
        {
            var style = preferredStyle;
            if (!family.IsStyleAvailable(style))
            {
                if (family.IsStyleAvailable(FontStyle.Regular))
                    style = FontStyle.Regular;
                else if (family.IsStyleAvailable(FontStyle.Bold))
                    style = FontStyle.Bold;
                else
                {
                    family.Dispose();
                    family = new FontFamily("Segoe UI");
                    style = family.IsStyleAvailable(preferredStyle) ? preferredStyle : FontStyle.Regular;
                }
            }

            return new Font(family, Math.Max(6f, pixelSize), style, GraphicsUnit.Pixel);
        }
        finally
        {
            family.Dispose();
        }
    }

    private static string DefaultUiFont()
    {
        if (_defaultUiFont is not null)
            return _defaultUiFont;

        string? name;
        using (var msgFont = SystemFonts.MessageBoxFont)
            name = msgFont?.Name;

        var resolved = !string.IsNullOrWhiteSpace(name) && FindInstalledFont(name) is { } installed
            ? installed
            : "Segoe UI";

        _defaultUiFont = resolved;
        return resolved;
    }

    private static string? FindInstalledFont(string family)
    {
        EnsureInstalledFonts();
        return _installedFonts!.TryGetValue(family, out var actual) ? actual : null;
    }

    private static void EnsureInstalledFonts()
    {
        if (_installedFonts is not null) return;

        lock (FontLock)
        {
            if (_installedFonts is not null) return;
            using var collection = new InstalledFontCollection();
            var families = collection.Families;
            var set = new HashSet<string>(families.Length, StringComparer.OrdinalIgnoreCase);
            foreach (var fontFamily in families)
            {
                try
                {
                    set.Add(fontFamily.Name);
                }
                finally
                {
                    fontFamily.Dispose();
                }
            }

            _installedFonts = set;
        }
    }

    private static bool ResolveDashboardLight(string prefix)
    {
        var saved = SettingsManager.Get(prefix + "AppTheme", "Dark");
        if (string.Equals(saved, "Light", StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(saved, "Dark", StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            var value = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 0);
            return value is int i && i != 0;
        }
        catch
        {
            return false;
        }
    }

    private static Color ResolveAccentColor(string choice, bool isLight)
    {
        if (string.IsNullOrWhiteSpace(choice))
            return Color.FromArgb(255, 179, 136, 255);

        if (string.Equals(choice, "auto", StringComparison.OrdinalIgnoreCase))
            return ReadWindowsAccent();

        foreach (var (name, hex) in NamedAccents)
        {
            if (string.Equals(name, choice, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(hex, choice, StringComparison.OrdinalIgnoreCase))
                return ParseHex(hex);
        }

        if (TryParseHex(choice, out var custom))
            return custom;

        return isLight
            ? Color.FromArgb(255, 130, 88, 220)
            : Color.FromArgb(255, 179, 136, 255);
    }

    private static Color ReadWindowsAccent()
    {
        try
        {
            var value = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM",
                "ColorizationColor", null);
            if (value is int argb)
            {
                var r = (byte)((argb >> 16) & 0xFF);
                var g = (byte)((argb >> 8) & 0xFF);
                var b = (byte)(argb & 0xFF);
                if (r + g + b > 0)
                    return Color.FromArgb(255, r, g, b);
            }
        }
        catch { }

        return Color.FromArgb(255, 179, 136, 255);
    }

    private static Color DarkSurfaceRgb(string surface) => surface.ToLowerInvariant() switch
    {
        "black" => Color.FromArgb(255, 5, 5, 7),
        "graphite" => Color.FromArgb(255, 26, 26, 29),
        "slate" => Color.FromArgb(255, 25, 28, 33),
        "navy" => Color.FromArgb(255, 16, 24, 40),
        _ => Color.FromArgb(255, 17, 19, 25)
    };

    private static Color LightSurfaceRgb(string surface) => surface.ToLowerInvariant() switch
    {
        "white" => Color.FromArgb(255, 252, 252, 253),
        "warm" => Color.FromArgb(255, 247, 242, 234),
        "cool" => Color.FromArgb(255, 238, 243, 248),
        _ => Color.FromArgb(255, 242, 242, 245)
    };

    private static Color Lift(Color c, int delta) => Color.FromArgb(
        c.A,
        Math.Clamp(c.R + delta, 0, 255),
        Math.Clamp(c.G + delta, 0, 255),
        Math.Clamp(c.B + delta, 0, 255));

    private static Color Shade(Color c, int delta) => Color.FromArgb(
        c.A,
        Math.Clamp(c.R - delta, 0, 255),
        Math.Clamp(c.G - delta, 0, 255),
        Math.Clamp(c.B - delta, 0, 255));

    internal static Color ResolveGpuAccent(Color accent, bool isLight)
    {
        var cyan = isLight ? Color.FromArgb(255, 8, 145, 178) : Color.FromArgb(255, 47, 212, 230);
        if (HueDistance(accent, cyan) >= 40.0)
            return cyan;

        return isLight ? Color.FromArgb(255, 194, 110, 0) : Color.FromArgb(255, 255, 176, 32);
    }

    private static double HueDistance(Color a, Color b)
    {
        var diff = Math.Abs(a.GetHue() - b.GetHue());
        return diff > 180.0 ? 360.0 - diff : diff;
    }

    private static Color ClampLuminance(Color colour, double min, double max)
    {
        var lum = RelativeLuminance(colour);
        if (lum >= min && lum <= max) return colour;

        var target = lum < min ? min : max;
        var towardsWhite = lum < target;
        double lo = 0, hi = 1;
        var best = colour;

        for (var i = 0; i < 16; i++)
        {
            var mid = (lo + hi) * 0.5;
            var mixed = Blend(colour, towardsWhite ? Color.White : Color.Black, mid);
            var mixedLum = RelativeLuminance(mixed);
            best = mixed;

            if ((towardsWhite && mixedLum < target) || (!towardsWhite && mixedLum > target))
                lo = mid;
            else
                hi = mid;
        }

        return best;
    }

    private static Color Blend(Color a, Color b, double t) => Color.FromArgb(
        255,
        (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t),
        (byte)Math.Round(a.B + (b.B - a.B) * t));

    private static double RelativeLuminance(Color c) =>
        0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);

    private static double Linear(byte v)
    {
        var s = v / 255.0;
        return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
    }

    private static Color ParseHex(string hex) => ColorTranslator.FromHtml(hex);

    private static bool TryParseHex(string? value, out Color colour)
    {
        colour = default;
        var s = value?.Trim();
        if (s is not { Length: 7 } || s[0] != '#')
            return false;

        for (var i = 1; i < s.Length; i++)
        {
            if (!Uri.IsHexDigit(s[i]))
                return false;
        }

        colour = ParseHex(s);
        return true;
    }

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
