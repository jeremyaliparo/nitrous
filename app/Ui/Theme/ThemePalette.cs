using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

using Color = System.Windows.Media.Color;
using Brush = System.Windows.Media.Brush;
using Point = System.Windows.Point;
using ColorConverter = System.Windows.Media.ColorConverter;
using WpfSystemColors = System.Windows.SystemColors;

namespace Nitrous.Ui.Theme;

/// <summary>
/// Every themeable colour in the UI, in one place.
///
/// This is appearance only. Nothing here decides what a control does, which controls are
/// available, or what gets written to hardware - it only decides what the user sees. Status
/// colours (danger, warn, success) are deliberately fixed per mode: a temperature crossing a
/// threshold must look the same whatever accent the user picked.
///
/// Brushes are rebuilt rather than mutated so that <c>DynamicResource</c> consumers always get a
/// fresh object. Each brush is frozen after construction; theme changes replace the dictionary
/// instead of recolouring an existing brush.
/// </summary>
internal static class ThemePalette
{
    public enum BackdropMode
    {
        Mica,
        Acrylic,
        Solid
    }

    /// <summary>The accent Nitrous ships with. Also the fallback when Windows cannot be asked.</summary>
    public static readonly Color DefaultAccent = Parse("#B388FF");

    /// <summary>
    /// Curated accents. Every entry clears 4.5:1 against the dark chrome at its normal size, and
    /// the light palette darkens them until they clear the same bar on white. Red is deliberately
    /// absent: it would be indistinguishable from the danger colour on a temperature warning.
    /// </summary>
    public static readonly (string Name, string Hex)[] Choices =
    [
        ("Violet", "#B388FF"),
        ("Blue", "#5B9DFF"),
        ("Cyan", "#2FD4E6"),
        ("Green", "#34C759"),
        ("Amber", "#FFB020"),
        ("Orange", "#FF8A3D"),
        ("Pink", "#FF6FB5"),
    ];

    // Fixed chrome for the shipped dark theme. The light palette builds its own.
    public static readonly Color WindowBg = Parse("#121214");
    public static readonly Color PanelDeep = Parse("#141416");
    public static readonly Color TextMuted = Parse("#888890");
    public static readonly Color TextPrimary = Parse("#FFFFFF");

    /// <summary>
    /// The window background. Presets rather than a colour picker: the text, border and hover
    /// shades have to be built around whatever the window colour is, and an arbitrary pick could
    /// not keep them readable.
    /// </summary>
    public enum ThemeSurface
    {
        /// <summary>The shipped dark grey.</summary>
        Midnight,

        /// <summary>Pure black, for OLED panels and anyone who wants the window to vanish.</summary>
        Black,

        /// <summary>A lighter charcoal, between midnight and the cards of the shipped palette.</summary>
        Graphite,

        /// <summary>Cool blue-grey.</summary>
        Slate,

        /// <summary>Deep blue.</summary>
        Navy,

        /// <summary>The default light paper surface.</summary>
        Paper,

        /// <summary>A clean white window.</summary>
        White,

        /// <summary>Warm off-white.</summary>
        Warm,

        /// <summary>Cool pale blue-grey.</summary>
        Cool
    }

    /// <summary>
    /// The card surface - the "sections" - chosen separately from the window. <see cref="Default"/>
    /// keeps each window preset's tuned card; anything else lifts (dark) or shades (light) the
    /// hover, border and toggle shades off the chosen card so the controls stay visible.
    /// </summary>
    public enum ThemeCard
    {
        /// <summary>The card colour that belongs to the window preset.</summary>
        Default,

        Black,
        Graphite,
        Slate,

        /// <summary>White light-mode card.</summary>
        White,

        /// <summary>Warm light-mode card.</summary>
        Warm,

        /// <summary>Cool light-mode card.</summary>
        Cool
    }

    public readonly record struct DisplayColors(
        Color TextPrimary,
        Color TextStrong,
        Color TextBody,
        Color TextSecondary,
        Color TextMuted,
        Color TextDim,
        Color Danger,
        Color Warn,
        Color Success,
        Color Hot,
        Color Scrim,
        double AccentMin,
        double AccentMax);

    public readonly record struct ContrastAdjustment(
        string Key,
        string From,
        string To,
        double Ratio,
        double Minimum,
        bool Met);

    private readonly record struct ContrastRequirement(Color Surface, double Minimum);

    private readonly record struct SemanticPalette(
        Color Foreground,
        Color Background,
        Color SecondaryBase,
        Color TertiaryBase,
        Color Label1,
        Color Label2,
        Color Label3,
        Color Label4,
        Color Fill1,
        Color Fill2,
        Color Fill3,
        Color Separator,
        Color Elevated,
        Color Accent,
        Color Link,
        Color Warning,
        Color Critical,
        Color Success,
        Color Caution,
        bool IsDarkSide,
        IReadOnlyList<ContrastAdjustment> Adjustments);

    private readonly record struct ChromeColors(
        Color Window,
        Color Panel,
        Color RailHover,
        Color Card,
        Color SurfaceHover,
        Color SurfaceRaised,
        Color SurfaceActive,
        Color Border,
        Color Grid,
        Color Toggle,
        Color Divider);

    /// <summary>The text and status colours for a mode. Accent limits are in WCAG luminance.</summary>
    public static DisplayColors Display(bool light) => light
        ? new DisplayColors(
            Parse("#16161A"), Parse("#2C2C33"), Parse("#3C3C45"), Parse("#5A5A64"),
            Parse("#6E6E78"), Parse("#8A8A94"), Parse("#B42318"), Parse("#9A5B00"),
            Parse("#1B7F3A"), Parse("#C2182E"), Parse("#66000000"), 0.08, 0.18)
        : new DisplayColors(
            TextPrimary, Parse("#E0E0E0"), Parse("#C8C8D0"), Parse("#A0A0A8"),
            TextMuted, Parse("#6E6E76"), Parse("#FF453A"), Parse("#FF9F0A"),
            Parse("#34C759"), Parse("#FF5C7A"), Parse("#99000000"), 0.22, 0.70);

    private static ChromeColors Chrome(ThemeSurface surface) => surface switch
    {
        ThemeSurface.Black => new ChromeColors(
            Parse("#000000"), Parse("#050506"), Parse("#08080A"), Parse("#0B0B0D"),
            Parse("#101012"), Parse("#141417"), Parse("#19191C"), Parse("#1F1F23"),
            Parse("#17171A"), Parse("#2A2A2F"), Parse("#3A3A40")),
        ThemeSurface.Graphite => new ChromeColors(
            Parse("#1A1A1D"), Parse("#1C1C1F"), Parse("#202024"), Parse("#242428"),
            Parse("#2A2A2F"), Parse("#2E2E33"), Parse("#35353B"), Parse("#333339"),
            Parse("#2C2C32"), Parse("#3E3E45"), Parse("#4E4E57")),
        ThemeSurface.Slate => new ChromeColors(
            Parse("#191C21"), Parse("#1B1E24"), Parse("#1F2329"), Parse("#23272E"),
            Parse("#292E36"), Parse("#2D323A"), Parse("#343A43"), Parse("#32373F"),
            Parse("#2B2F36"), Parse("#3C424C"), Parse("#4C535F")),
        ThemeSurface.Navy => new ChromeColors(
            Parse("#101828"), Parse("#121A2C"), Parse("#151E32"), Parse("#172033"),
            Parse("#1D273B"), Parse("#212C41"), Parse("#283349"), Parse("#263044"),
            Parse("#1E273A"), Parse("#303C54"), Parse("#414D67")),
        _ => new ChromeColors(
            WindowBg, PanelDeep, Parse("#17171A"), Parse("#1C1C1F"),
            Parse("#222226"), Parse("#26262A"), Parse("#2D2D32"), Parse("#2A2A30"),
            Parse("#232328"), Parse("#35353A"), Parse("#45454D"))
    };

    private static ChromeColors ChromeLight(ThemeSurface surface) => surface switch
    {
        ThemeSurface.White => new ChromeColors(
            Parse("#FCFCFD"), Parse("#FFFFFF"), Parse("#F4F4F7"), Parse("#FFFFFF"),
            Parse("#F3F3F7"), Parse("#EEEEF3"), Parse("#E6E6EC"), Parse("#D9D9E1"),
            Parse("#E7E7EE"), Parse("#C9C9D2"), Parse("#B8B8C4")),
        ThemeSurface.Warm => new ChromeColors(
            Parse("#F7F2EA"), Parse("#FFFDF8"), Parse("#F1EADF"), Parse("#FFFDF8"),
            Parse("#F5EFE5"), Parse("#EFE7DA"), Parse("#E6DDD0"), Parse("#DCCFC0"),
            Parse("#E8E0D5"), Parse("#CDBFAC"), Parse("#BCAB96")),
        ThemeSurface.Cool => new ChromeColors(
            Parse("#EEF3F8"), Parse("#F8FBFF"), Parse("#E5EDF5"), Parse("#F8FBFF"),
            Parse("#EFF5FA"), Parse("#E8F0F7"), Parse("#DFE8F1"), Parse("#D3DEE9"),
            Parse("#E2EAF3"), Parse("#C3D1E0"), Parse("#B3C3D4")),
        _ => new ChromeColors(
            Parse("#F2F2F5"), Parse("#FAFAFC"), Parse("#ECECF0"), Parse("#FFFFFF"),
            Parse("#F2F2F6"), Parse("#F7F7FA"), Parse("#EAEAF0"), Parse("#D8D8E0"),
            Parse("#E6E6EC"), Parse("#C9C9D2"), Parse("#B8B8C4"))
    };

    /// <summary>Replaces the card surface and re-derives the shades that sit on it.</summary>
    private static ChromeColors WithCard(ChromeColors chrome, ThemeCard card, bool light)
    {
        var colour = card switch
        {
            ThemeCard.Black => Parse("#0B0B0D"),
            ThemeCard.Graphite => Parse("#242428"),
            ThemeCard.Slate => Parse("#23272E"),
            ThemeCard.White => Parse("#FFFFFF"),
            ThemeCard.Warm => Parse("#FFF9F1"),
            ThemeCard.Cool => Parse("#F7FAFD"),
            _ => chrome.Card
        };

        if (card == ThemeCard.Default)
            return chrome;

        if (light)
        {
            return chrome with
            {
                Card = colour,
                SurfaceHover = Shade(colour, 6),
                SurfaceRaised = Shade(colour, 10),
                SurfaceActive = Shade(colour, 16),
                Border = Shade(colour, 24),
                Grid = Shade(colour, 10),
                Toggle = Shade(colour, 32),
                Divider = Shade(colour, 46)
            };
        }

        return chrome with
        {
            Card = colour,
            SurfaceHover = Lift(colour, 7),
            SurfaceRaised = Lift(colour, 11),
            SurfaceActive = Lift(colour, 18),
            Border = Lift(colour, 16),
            Grid = Lift(colour, 8),
            Toggle = Lift(colour, 27),
            Divider = Lift(colour, 44)
        };
    }

    private static Color Lift(Color colour, int amount) => Color.FromRgb(
        (byte)Math.Min(255, colour.R + amount),
        (byte)Math.Min(255, colour.G + amount),
        (byte)Math.Min(255, colour.B + amount));

    private static Color Shade(Color colour, int amount) => Color.FromRgb(
        (byte)Math.Max(0, colour.R - amount),
        (byte)Math.Max(0, colour.G - amount),
        (byte)Math.Max(0, colour.B - amount));

    public static ResourceDictionary Build(
        Color requestedAccent,
        ThemeSurface surface,
        ThemeCard card,
        bool light) =>
        Build(requestedAccent, surface, card, light, BackdropMode.Mica, SystemParameters.HighContrast, null, out _);

    public static ResourceDictionary Build(
        Color requestedAccent,
        ThemeSurface surface,
        ThemeCard card,
        bool light,
        BackdropMode backdropMode,
        bool highContrast,
        ThemeFileColors? customColors,
        out IReadOnlyList<ContrastAdjustment> contrastAdjustments)
    {
        var chrome = WithCard(light ? ChromeLight(surface) : Chrome(surface), card, light);
        var colors = highContrast || customColors is null
            ? null
            : MakeOpaque(customColors, chrome.Window);
        if (colors?.Background is Color importedBackground)
        {
            var importedIsLight = Luminance(importedBackground) >= 0.18;
            if (importedIsLight != light)
            {
                light = importedIsLight;
                chrome = WithCard(light ? ChromeLight(surface) : Chrome(surface), card, light);
                colors = MakeOpaque(customColors!, chrome.Window);
            }
        }

        var display = Display(light);
        if (colors is not null && (colors.Background.HasValue || colors.Elevated.HasValue))
            chrome = WithCustomBackground(chrome, colors.Background ?? chrome.Window, colors.Elevated, light);

        var accentRequest = colors?.Accent ?? requestedAccent;
        var accent = ClampLuminance(accentRequest, display.AccentMin, display.AccentMax);
        var semantic = ResolveSemanticPalette(display, chrome, accent, colors);
        if (colors is not null)
        {
            display = display with
            {
                TextPrimary = colors.Foreground.HasValue ? semantic.Foreground : display.TextPrimary,
                TextStrong = colors.Foreground.HasValue ? semantic.Foreground : display.TextStrong,
                TextBody = colors.Secondary.HasValue ? semantic.SecondaryBase : display.TextBody,
                TextSecondary = colors.Secondary.HasValue ? semantic.SecondaryBase : display.TextSecondary,
                TextMuted = colors.Secondary.HasValue ? semantic.SecondaryBase : display.TextMuted,
                TextDim = colors.Tertiary.HasValue ? semantic.TertiaryBase : display.TextDim,
                Danger = colors.Critical.HasValue ? semantic.Critical : display.Danger,
                Warn = colors.Warning.HasValue ? semantic.Warning : display.Warn,
                Success = colors.Success.HasValue ? semantic.Success : display.Success
            };
        }
        // The deeper accent is used as text (hotkey box) and as a fill, so it has to stay legible
        // on the card surface as well.
        var accentDeep = ClampLuminance(
            Blend(accent, Colors.Black, 0.12), display.AccentMin, display.AccentMax);
        var accentHover = light
            ? Blend(accent, Colors.Black, 0.18)
            : Blend(accent, Colors.White, 0.22);
        var accentWash = light
            ? Tint(accent, saturation: 0.30, lightness: 0.93)
            : Tint(accent, saturation: 0.45, lightness: 0.09);

        // The fan-curve ramp reads cool -> hot. Three stops follow the accent; the hot end stays
        // red because it means heat, not brand.
        var ramp0 = accent;
        var ramp1 = light ? Blend(accent, Colors.Black, 0.18) : Blend(accent, Colors.White, 0.20);
        var ramp2 = light ? Blend(accent, Colors.Black, 0.32) : Blend(accent, Colors.White, 0.45);
        var hot = display.Hot;

        var d = new ResourceDictionary();
        var backdrop = CreateBackdropBrush(chrome.Window, accent, display.TextPrimary, 0xFF);
        var glassBackdrop = CreateBackdropBrush(
            chrome.Window, accent, display.TextPrimary,
            backdropMode == BackdropMode.Acrylic ? (byte)0x88 : (byte)0xB8);
        var opaqueFallback = CreateSolidBrush(WithAlpha(chrome.Window, byte.MaxValue));
        var glassCardAlpha = backdropMode switch
        {
            BackdropMode.Acrylic => (byte)0x70,
            BackdropMode.Solid => byte.MaxValue,
            _ => (byte)0x80
        };
        var popupSurface = Composite(chrome.Card, glassCardAlpha / 255.0, chrome.Window);
        var paletteAdjustments = new List<ContrastAdjustment>(semantic.Adjustments);
        var popupBackground = CorrectContrast(
            "popup-background",
            popupSurface,
            [new ContrastRequirement(display.TextStrong, 4.5)],
            1.0,
            paletteAdjustments);
        contrastAdjustments = highContrast ? Array.Empty<ContrastAdjustment>() : paletteAdjustments;

        // --- chrome -------------------------------------------------------------------------
        Add(d, "WindowBgBrush", chrome.Window);
        Add(d, "PanelDeepBrush", chrome.Panel);
        Add(d, "RailHoverBrush", chrome.RailHover);
        Add(d, "CardBgBrush", chrome.Card);
        d["DesignCardBrush"] = CreateCardFillBrush(chrome.Card);
        d["DesignCardBorderBrush"] = CreateCardBorderBrush();
        d["ControlFillBrush"] = CreateSolidBrush(Color.FromArgb(0x0F, 255, 255, 255));
        d["ControlBorderBrush"] = CreateSolidBrush(Color.FromArgb(0x17, 255, 255, 255));
        d["ControlHoverBrush"] = CreateSolidBrush(Color.FromArgb(0x1A, 255, 255, 255));
        d["SegmentedTrackBrush"] = CreateSolidBrush(Color.FromArgb(0x4D, 0, 0, 0));
        d["SegmentedBorderBrush"] = CreateSolidBrush(Color.FromArgb(0x0F, 255, 255, 255));
        d["SegmentedSelectedBrush"] = CreateSolidBrush(Color.FromArgb(0x1A, 255, 255, 255));
        d["SegmentedSelectedBorderBrush"] = CreateSolidBrush(Color.FromArgb(0x8C, accent.R, accent.G, accent.B));
        d["ToggleOffBrush"] = CreateSolidBrush(Color.FromArgb(0x24, 255, 255, 255));
        Add(d, "PopupBgBrush", popupBackground);
        d["AppBackdropBrush"] = backdrop;
        d["GlassWindowBrush"] = glassBackdrop;
        d["OpaqueWindowFallbackBrush"] = opaqueFallback;
        Add(d, "GlassCardBrush", WithAlpha(chrome.Card, glassCardAlpha));
        d["GlassRimBrush"] = backdropMode == BackdropMode.Solid
            ? CreateSolidBrush(Colors.Transparent)
            : CreateRimBrush(light);
        Add(d, "SurfaceHoverBrush", chrome.SurfaceHover);
        Add(d, "SurfaceRaisedBrush", chrome.SurfaceRaised);
        Add(d, "SurfaceActiveBrush", chrome.SurfaceActive);
        Add(d, "BorderSubtleBrush", chrome.Border);
        Add(d, "GridLineBrush", chrome.Grid);
        Add(d, "ToggleTrackBrush", chrome.Toggle);
        Add(d, "DividerBrush", chrome.Divider);

        // --- text ---------------------------------------------------------------------------
        Add(d, "TextPrimaryBrush", display.TextPrimary);
        Add(d, "TextStrongBrush", display.TextStrong);
        Add(d, "TextBodyBrush", display.TextBody);
        Add(d, "TextSecondaryBrush", display.TextSecondary);
        Add(d, "TextMutedBrush", display.TextMuted);
        Add(d, "TextDimBrush", display.TextDim);

        // Semantic tokens used by the rebuilt dashboard. The original resources remain available
        // until later phases replace their consumers; every brush here is frozen by Add().
        Add(d, "ThemeForegroundBrush", semantic.Foreground);
        Add(d, "ThemeBackgroundBrush", semantic.Background);
        Add(d, "Label1Brush", semantic.Label1);
        Add(d, "Label2Brush", semantic.Label2);
        Add(d, "Label3Brush", semantic.Label3);
        Add(d, "Label4Brush", semantic.Label4);
        Add(d, "Fill1Brush", semantic.Fill1);
        Add(d, "Fill2Brush", semantic.Fill2);
        Add(d, "Fill3Brush", semantic.Fill3);
        Add(d, "SeparatorBrush", semantic.Separator);
        Add(d, "ElevatedBrush", semantic.Elevated);
        Add(d, "ThemeAccentBrush", semantic.Accent);
        Add(d, "LinkBrush", semantic.Link);
        Add(d, "WarningBrush", semantic.Warning);
        Add(d, "CriticalBrush", semantic.Critical);
        Add(d, "ThemeSuccessBrush", semantic.Success);
        Add(d, "CautionBrush", semantic.Caution);
        d["ThemeIsDarkSide"] = semantic.IsDarkSide;

        // --- accent -------------------------------------------------------------------------
        Add(d, "AccentBrush", accent);
        Add(d, "AccentHoverBrush", accentHover);
        Add(d, "AccentDeepBrush", accentDeep);
        Add(d, "AccentWashBrush", accentWash);
        d["ProfileSelectedBrush"] = CreateProfileSelectedBrush(chrome.Card, accent);
        Add(d, "OnAccentBrush", Colors.White);
        d["NavPillBrush"] = CreateSolidBrush(Color.FromArgb(0x1A, 255, 255, 255));
        d["NavPillBorderBrush"] = CreateSolidBrush(Color.FromArgb(0x8C, accent.R, accent.G, accent.B));
        d["PageGlowPrimaryBrush"] = CreateAccentGlowBrush(accent, 0x3D, new Point(0.15, -0.22), 0.90, 0.68);
        d["PageGlowSecondaryBrush"] = CreateAccentGlowBrush(accent, 0x1A, new Point(1.0, 0.0), 0.76, 0.58);
        var accentGradient = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1)
        };
        accentGradient.GradientStops.Add(new GradientStop(accent, 0));
        accentGradient.GradientStops.Add(new GradientStop(Blend(accent, Colors.White, 0.55), 1));
        accentGradient.Freeze();
        d["AccentGradientBrush"] = accentGradient;
        Add(d, "OnAccentInkBrush", Parse("#0A0A10"));

        // --- fixed status -------------------------------------------------------------------
        Add(d, "DangerBrush", display.Danger);
        Add(d, "GaugeHotBrush", Parse("#FF6F7D"));
        Add(d, "WarnBrush", display.Warn);
        Add(d, "SuccessBrush", display.Success);
        Add(d, "HotBrush", hot);
        Add(d, "ScrimBrush", display.Scrim);

        // --- fan curve ramp -----------------------------------------------------------------
        var ramp = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        ramp.GradientStops.Add(new GradientStop(ramp0, 0.0));
        ramp.GradientStops.Add(new GradientStop(ramp1, 0.35));
        ramp.GradientStops.Add(new GradientStop(ramp2, 0.70));
        ramp.GradientStops.Add(new GradientStop(hot, 1.0));
        ramp.Freeze();
        d["FanRampBrush"] = ramp;

        if (highContrast)
            ApplyHighContrastResources(d);

        return d;
    }

    // -- helpers -----------------------------------------------------------------------------

    private static LinearGradientBrush CreateBackdropBrush(
        Color surface, Color accent, Color textPrimary, byte baseAlpha)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1)
        };
        brush.GradientStops.Add(new GradientStop(WithAlpha(surface, baseAlpha), 0.0));
        brush.GradientStops.Add(new GradientStop(WithAlpha(surface, baseAlpha), 0.48));
        brush.GradientStops.Add(new GradientStop(
            WithAlpha(Blend(surface, accent, 0.16), (byte)(baseAlpha * 0.84)), 0.68));
        brush.GradientStops.Add(new GradientStop(
            WithAlpha(textPrimary, (byte)(baseAlpha * 0.12)), 0.82));
        brush.GradientStops.Add(new GradientStop(WithAlpha(surface, baseAlpha), 1.0));
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush CreateRimBrush(bool light)
    {
        var bright = light ? (byte)0xE6 : (byte)0xB3;
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1)
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(bright, 255, 255, 255), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x18, 255, 255, 255), 0.48));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x55, 255, 255, 255), 1.0));
        brush.Freeze();
        return brush;
    }

    private static RadialGradientBrush CreateAccentGlowBrush(
        Color accent, byte centerAlpha, Point center, double radiusX, double radiusY)
    {
        var brush = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
            Center = center,
            GradientOrigin = center,
            RadiusX = radiusX,
            RadiusY = radiusY,
            SpreadMethod = GradientSpreadMethod.Pad
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(centerAlpha, accent.R, accent.G, accent.B), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(centerAlpha / 3), accent.R, accent.G, accent.B), 0.62));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 1));
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush CreateCardFillBrush(Color card)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1)
        };
        brush.GradientStops.Add(new GradientStop(Composite(Colors.White, 0.06, card), 0));
        brush.GradientStops.Add(new GradientStop(Composite(Colors.White, 0.025, card), 1));
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush CreateCardBorderBrush()
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1)
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x18, 255, 255, 255), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x12, 255, 255, 255), 1));
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush CreateProfileSelectedBrush(Color card, Color accent)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1)
        };
        brush.GradientStops.Add(new GradientStop(Composite(accent, 0.24, card), 0));
        brush.GradientStops.Add(new GradientStop(Composite(accent, 0.08, card), 1));
        brush.Freeze();
        return brush;
    }

    private static void ApplyHighContrastResources(ResourceDictionary resources)
    {
        var window = WpfSystemColors.WindowColor;
        var windowText = WpfSystemColors.WindowTextColor;
        var control = WpfSystemColors.ControlColor;
        var controlText = WpfSystemColors.ControlTextColor;
        var highlight = WpfSystemColors.HighlightColor;
        var highlightText = WpfSystemColors.HighlightTextColor;
        var grayText = WpfSystemColors.GrayTextColor;
        var hotTrack = WpfSystemColors.HotTrackColor;

        Set(resources, window, "WindowBgBrush", "ThemeBackgroundBrush");
        Set(resources, control, "PanelDeepBrush", "RailHoverBrush", "CardBgBrush", "DesignCardBrush", "GlassCardBrush", "PopupBgBrush",
            "SurfaceHoverBrush", "SurfaceRaisedBrush", "SurfaceActiveBrush", "Fill1Brush", "Fill2Brush",
            "Fill3Brush", "ElevatedBrush", "AccentWashBrush", "ProfileSelectedBrush", "ScrimBrush", "ControlFillBrush", "ControlHoverBrush",
            "SegmentedTrackBrush", "SegmentedSelectedBrush", "ToggleOffBrush");
        Set(resources, window, "AppBackdropBrush", "GlassWindowBrush", "OpaqueWindowFallbackBrush");
        Set(resources, controlText, "TextPrimaryBrush", "TextStrongBrush", "TextBodyBrush",
            "TextSecondaryBrush", "ThemeForegroundBrush", "Label1Brush", "Label2Brush", "Label3Brush",
            "DangerBrush", "GaugeHotBrush", "WarnBrush",
            "SuccessBrush", "HotBrush", "WarningBrush", "CriticalBrush", "ThemeSuccessBrush", "CautionBrush");
        Set(resources, grayText, "TextMutedBrush", "TextDimBrush", "Label4Brush", "GridLineBrush");
        Set(resources, windowText, "SeparatorBrush", "BorderSubtleBrush", "DividerBrush", "ToggleTrackBrush",
            "DesignCardBorderBrush", "ControlBorderBrush", "SegmentedBorderBrush", "SegmentedSelectedBorderBrush");
        Set(resources, highlight, "AccentBrush", "AccentHoverBrush", "AccentDeepBrush", "ThemeAccentBrush", "AccentGradientBrush");
        resources["NavPillBrush"] = CreateSolidBrush(highlight);
        resources["NavPillBorderBrush"] = CreateSolidBrush(windowText);
        resources["PageGlowPrimaryBrush"] = CreateSolidBrush(Colors.Transparent);
        resources["PageGlowSecondaryBrush"] = CreateSolidBrush(Colors.Transparent);
        Set(resources, highlightText, "OnAccentBrush", "OnAccentInkBrush");
        Set(resources, hotTrack, "LinkBrush");
        resources["GlassRimBrush"] = CreateSolidBrush(windowText);
        resources["FanRampBrush"] = CreateSolidBrush(highlight);
        resources["ThemeIsDarkSide"] = Luminance(window) < 0.18;
    }

    private static void Set(ResourceDictionary resources, Color color, params string[] keys)
    {
        var brush = CreateSolidBrush(color);
        foreach (var key in keys)
            resources[key] = brush;
    }

    private static void Add(ResourceDictionary d, string key, Color c) =>
        d[key] = CreateSolidBrush(c);

    private static SolidColorBrush CreateSolidBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Color WithAlpha(Color color, byte alpha) =>
        Color.FromArgb(alpha, color.R, color.G, color.B);

    public static Color Parse(string hex)
    {
        var c = (Color)ColorConverter.ConvertFromString(hex);
        c.A = 255;
        return c;
    }

    public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>WCAG relative luminance, used both for the clamp and for documenting contrast.</summary>
    public static double Luminance(Color c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(c.R)) + (0.7152 * Channel(c.G)) + (0.0722 * Channel(c.B));
    }

    public static Color Blend(Color from, Color to, double t)
    {
        t = Math.Clamp(t, 0, 1);
        byte Mix(byte a, byte b) => (byte)Math.Round(a + ((b - a) * t));

        return Color.FromRgb(Mix(from.R, to.R), Mix(from.G, to.G), Mix(from.B, to.B));
    }

    /// <summary>
    /// Pulls a colour into a luminance window by blending towards white or black. Binary search
    /// because relative luminance is not linear in the sRGB channels.
    /// </summary>
    public static Color ClampLuminance(Color c, double min, double max)
    {
        var l = Luminance(c);
        if (l >= min && l <= max)
            return c;

        var target = l < min ? Colors.White : Colors.Black;

        double lo = 0, hi = 1;
        for (var i = 0; i < 24; i++)
        {
            var mid = (lo + hi) / 2;
            var candidate = Blend(c, target, mid);
            var cl = Luminance(candidate);

            if (l < min)
            {
                if (cl < min) lo = mid;
                else hi = mid;
            }
            else
            {
                if (cl > max) lo = mid;
                else hi = mid;
            }
        }

        return Blend(c, target, hi);
    }

    private static SemanticPalette ResolveSemanticPalette(
        DisplayColors display,
        ChromeColors chrome,
        Color accent,
        ThemeFileColors? customColors)
    {
        var background = customColors?.Background ?? chrome.Window;
        var darkSide = Luminance(background) < 0.18;
        var label1Alpha = darkSide ? 0.96 : 1.0;
        var label2Alpha = darkSide ? 0.58 : 0.68;
        var label3Alpha = darkSide ? 0.34 : 0.56;
        var label4Alpha = darkSide ? 0.18 : 0.30;
        var fill1Alpha = darkSide ? 0.06 : 0.04;
        var fill2Alpha = darkSide ? 0.10 : 0.07;
        var fill3Alpha = darkSide ? 0.16 : 0.12;
        var separatorAlpha = darkSide ? 0.08 : 0.10;
        var foreground = customColors?.Foreground ?? display.TextPrimary;
        var elevated = darkSide
            ? customColors?.Elevated ?? Parse("#1c1c1e")
            : customColors?.Elevated ?? Blend(background, Colors.White, 0.8);

        var fill1Surface = Composite(foreground, fill1Alpha, background);
        var fill2Surface = Composite(foreground, fill2Alpha, background);
        var fill3Surface = Composite(foreground, fill3Alpha, background);
        var adjustments = new List<ContrastAdjustment>();

        var primary = CorrectContrast("foreground", foreground,
        [
            new ContrastRequirement(background, 7.0),
            new ContrastRequirement(elevated, 7.0),
            new ContrastRequirement(fill3Surface, 4.5)
        ], label1Alpha, adjustments);

        var secondary = CorrectContrast("secondary", customColors?.Secondary ?? foreground,
        [
            new ContrastRequirement(background, 4.5),
            new ContrastRequirement(elevated, 4.5),
            new ContrastRequirement(fill1Surface, 4.5),
            new ContrastRequirement(fill2Surface, 4.5)
        ], label2Alpha, adjustments);

        var tertiary = CorrectContrast("tertiary", customColors?.Tertiary ?? foreground,
        [
            new ContrastRequirement(background, 2.8),
            new ContrastRequirement(elevated, 2.8),
            new ContrastRequirement(fill1Surface, 2.8)
        ], label3Alpha, adjustments);

        var link = CorrectContrast("link", customColors?.Link ?? Parse(darkSide ? "#419cff" : "#0066cc"),
        [
            new ContrastRequirement(background, 3.0),
            new ContrastRequirement(elevated, 3.0)
        ], 1.0, adjustments);

        var readableAccent = CorrectContrast("accent", accent,
        [
            new ContrastRequirement(background, 3.0),
            new ContrastRequirement(elevated, 3.0)
        ], 1.0, adjustments);

        var warning = CorrectContrast("warning", customColors?.Warning ?? Parse(darkSide ? "#ff9f0a" : "#9c6a00"),
            [new ContrastRequirement(background, 4.5)], 1.0, adjustments);
        var critical = CorrectContrast("critical", customColors?.Critical ?? Parse(darkSide ? "#ff453a" : "#d1343b"),
            [new ContrastRequirement(background, 4.5)], 1.0, adjustments);
        var success = CorrectContrast("success", customColors?.Success ?? Parse(darkSide ? "#30d158" : "#23843b"),
            [new ContrastRequirement(background, 4.5)], 1.0, adjustments);
        var caution = CorrectContrast("yellow", Parse(darkSide ? "#ffd60a" : "#8a6d00"),
            [new ContrastRequirement(background, 3.0)], 1.0, adjustments);

        return new SemanticPalette(
            primary,
            background,
            secondary,
            tertiary,
            WithAlpha(primary, ToAlpha(label1Alpha)),
            WithAlpha(secondary, ToAlpha(label2Alpha)),
            WithAlpha(tertiary, ToAlpha(label3Alpha)),
            WithAlpha(foreground, ToAlpha(label4Alpha)),
            WithAlpha(foreground, ToAlpha(fill1Alpha)),
            WithAlpha(foreground, ToAlpha(fill2Alpha)),
            WithAlpha(foreground, ToAlpha(fill3Alpha)),
            WithAlpha(foreground, ToAlpha(separatorAlpha)),
            elevated,
            readableAccent,
            link,
            warning,
            critical,
            success,
            caution,
            darkSide,
            adjustments);
    }

    private static ThemeFileColors MakeOpaque(ThemeFileColors colors, Color baseBackground)
    {
        var background = colors.Background is Color sourceBackground
            ? Composite(sourceBackground, 1.0, baseBackground)
            : (Color?)null;
        var surface = background ?? baseBackground;
        return colors with
        {
            Background = background,
            Foreground = Opaque(colors.Foreground, surface),
            Secondary = Opaque(colors.Secondary, surface),
            Tertiary = Opaque(colors.Tertiary, surface),
            Accent = Opaque(colors.Accent, surface),
            Link = Opaque(colors.Link, surface),
            Warning = Opaque(colors.Warning, surface),
            Critical = Opaque(colors.Critical, surface),
            Success = Opaque(colors.Success, surface),
            Elevated = Opaque(colors.Elevated, surface)
        };
    }

    private static Color? Opaque(Color? color, Color background) =>
        color is Color foreground ? Composite(foreground, 1.0, background) : null;

    private static ChromeColors WithCustomBackground(
        ChromeColors chrome,
        Color background,
        Color? elevated,
        bool light)
    {
        var card = elevated ?? Blend(background, light ? Colors.Black : Colors.White, light ? 0.035 : 0.07);
        var panel = Blend(background, light ? Colors.Black : Colors.White, light ? 0.025 : 0.04);
        return chrome with
        {
            Window = background,
            Panel = panel,
            RailHover = Blend(panel, light ? Colors.Black : Colors.White, light ? 0.025 : 0.06),
            Card = card,
            SurfaceHover = light ? Shade(card, 4) : Lift(card, 7),
            SurfaceRaised = light ? Shade(card, 9) : Lift(card, 13),
            SurfaceActive = light ? Shade(card, 15) : Lift(card, 20),
            Border = light ? Blend(background, Colors.Black, 0.12) : Blend(background, Colors.White, 0.14),
            Grid = light ? Blend(background, Colors.Black, 0.06) : Blend(background, Colors.White, 0.08),
            Toggle = light ? Shade(card, 28) : Lift(card, 27),
            Divider = light ? Blend(background, Colors.Black, 0.23) : Blend(background, Colors.White, 0.22)
        };
    }

    private static Color CorrectContrast(
        string key,
        Color requested,
        IReadOnlyList<ContrastRequirement> requirements,
        double opacity,
        List<ContrastAdjustment> adjustments)
    {
        var corrected = EnsureContrast(
            requested, requirements, opacity, out var ratio, out var minimum, out var met);

        if (corrected != requested || !met)
        {
            adjustments.Add(new ContrastAdjustment(
                key,
                Hex(requested),
                Hex(corrected),
                ratio,
                minimum,
                met));
        }

        return corrected;
    }

    /// <summary>
    /// Keeps a passing colour unchanged. Otherwise it scans HSL lightness in both directions,
    /// bisects the first passing range, and chooses the smallest change while retaining hue and
    /// saturation. If no candidate passes every surface, it returns the best worst-case result.
    /// </summary>
    private static Color EnsureContrast(
        Color foreground,
        IReadOnlyList<ContrastRequirement> requirements,
        double opacity,
        out double ratio,
        out double minimum,
        out bool met)
    {
        var original = EvaluateContrast(foreground, requirements, opacity);
        if (original.Met)
        {
            ratio = original.Ratio;
            minimum = original.Minimum;
            met = true;
            return foreground;
        }

        var (hue, saturation, lightness) = ToHsl(foreground);
        var best = foreground;
        var bestEvaluation = original;
        var nearestPassDistance = double.PositiveInfinity;
        Color? nearestPass = null;

        foreach (var direction in new[] { -1.0, 1.0 })
        {
            var previousLightness = lightness;
            for (var step = 1; step <= 256; step++)
            {
                var candidateLightness = Math.Clamp(lightness + (direction * step / 256.0), 0.0, 1.0);
                if (candidateLightness == previousLightness) continue;

                var candidate = FromHsl(hue, saturation, candidateLightness);
                var evaluation = EvaluateContrast(candidate, requirements, opacity);
                if (evaluation.Score > bestEvaluation.Score)
                {
                    best = candidate;
                    bestEvaluation = evaluation;
                }

                if (evaluation.Met)
                {
                    var failingLightness = previousLightness;
                    var passingLightness = candidateLightness;
                    for (var iteration = 0; iteration < 12; iteration++)
                    {
                        var middle = (failingLightness + passingLightness) / 2.0;
                        var middleColor = FromHsl(hue, saturation, middle);
                        if (EvaluateContrast(middleColor, requirements, opacity).Met)
                            passingLightness = middle;
                        else
                            failingLightness = middle;
                    }

                    var passingColor = FromHsl(hue, saturation, passingLightness);
                    var distance = Math.Abs(passingLightness - lightness);
                    if (distance < nearestPassDistance)
                    {
                        nearestPassDistance = distance;
                        nearestPass = passingColor;
                    }

                    break;
                }

                previousLightness = candidateLightness;
            }
        }

        var result = nearestPass ?? best;
        var finalEvaluation = EvaluateContrast(result, requirements, opacity);
        ratio = finalEvaluation.Ratio;
        minimum = finalEvaluation.Minimum;
        met = finalEvaluation.Met;
        return result;
    }

    private static (bool Met, double Ratio, double Minimum, double Score) EvaluateContrast(
        Color foreground,
        IReadOnlyList<ContrastRequirement> requirements,
        double opacity)
    {
        var met = true;
        var worstScore = double.PositiveInfinity;
        var worstRatio = double.PositiveInfinity;
        var limitingMinimum = 0.0;

        foreach (var requirement in requirements)
        {
            var visibleForeground = Composite(foreground, opacity, requirement.Surface);
            var contrast = ContrastRatio(visibleForeground, requirement.Surface);
            var score = contrast / requirement.Minimum;
            if (score < worstScore)
            {
                worstScore = score;
                worstRatio = contrast;
                limitingMinimum = requirement.Minimum;
            }

            if (contrast < requirement.Minimum)
                met = false;
        }

        return (met, worstRatio, limitingMinimum, worstScore);
    }

    private static double ContrastRatio(Color foreground, Color background)
    {
        var foregroundLuminance = Luminance(foreground);
        var backgroundLuminance = Luminance(background);
        var lighter = Math.Max(foregroundLuminance, backgroundLuminance);
        var darker = Math.Min(foregroundLuminance, backgroundLuminance);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static Color Composite(Color foreground, double opacity, Color background)
    {
        var alpha = Math.Clamp(opacity * foreground.A / 255.0, 0.0, 1.0);
        static byte Mix(byte front, byte back, double alpha) =>
            (byte)Math.Round((front * alpha) + (back * (1.0 - alpha)));

        return Color.FromRgb(
            Mix(foreground.R, background.R, alpha),
            Mix(foreground.G, background.G, alpha),
            Mix(foreground.B, background.B, alpha));
    }

    private static byte ToAlpha(double opacity) => (byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255);

    /// <summary>Keeps the accent's hue but resets saturation and lightness, which is how the
    /// original hand-picked wash (#1A1225) was made. A plain blend does not reproduce it.</summary>
    private static Color Tint(Color accent, double saturation, double lightness)
    {
        var (h, _, _) = ToHsl(accent);
        return FromHsl(h, saturation, lightness);
    }

    private static (double H, double S, double L) ToHsl(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2;
        double h = 0, s = 0;

        if (max != min)
        {
            var d = max - min;
            s = l > 0.5 ? d / (2 - max - min) : d / (max + min);

            if (max == r) h = ((g - b) / d) + (g < b ? 6 : 0);
            else if (max == g) h = ((b - r) / d) + 2;
            else h = ((r - g) / d) + 4;

            h /= 6;
        }

        return (h, s, l);
    }

    private static Color FromHsl(double h, double s, double l)
    {
        if (s == 0)
        {
            var v = (byte)Math.Round(l * 255);
            return Color.FromRgb(v, v, v);
        }

        static double Hue(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1.0 / 6) return p + ((q - p) * 6 * t);
            if (t < 1.0 / 2) return q;
            if (t < 2.0 / 3) return p + ((q - p) * 6 * (2.0 / 3 - t));
            return p;
        }

        var q = l < 0.5 ? l * (1 + s) : l + s - (l * s);
        var p = (2 * l) - q;

        return Color.FromRgb(
            (byte)Math.Round(Hue(p, q, h + (1.0 / 3)) * 255),
            (byte)Math.Round(Hue(p, q, h) * 255),
            (byte)Math.Round(Hue(p, q, h - (1.0 / 3)) * 255));
    }
}
