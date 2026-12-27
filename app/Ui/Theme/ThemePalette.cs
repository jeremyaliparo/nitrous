using System.Windows;
using System.Windows.Media;

using Color = System.Windows.Media.Color;
using Brush = System.Windows.Media.Brush;
using Point = System.Windows.Point;
using ColorConverter = System.Windows.Media.ColorConverter;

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
/// fresh, unfrozen object. A frozen <see cref="Freezable"/> in a resource dictionary cannot be
/// recoloured in place, and WPF is free to freeze anything it likes.
/// </summary>
internal static class ThemePalette
{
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
    public static readonly Color TextMuted = Parse("#8A90A2");
    public static readonly Color TextPrimary = Parse("#F2F4F8");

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

    /// <summary>
    /// The v2 blueprint's structural colours: the shell, recessed wells, hairlines and card
    /// gradient. Kept apart from <see cref="ChromeColors"/> because the blueprint derives these
    /// from two inputs only (the window and the card), so a preset can still shift the whole set.
    /// </summary>
    private readonly record struct CanvasColors(
        Color Bg0,
        Color Bg1,
        Color Bg2,
        Color Bg3,
        Color Chrome,
        Color Chrome2,
        Color Well,
        Color Line,
        Color Line2,
        Color Track,
        Color Keycap,
        Color KeycapEdge,
        Color CardTop,
        Color CardMid,
        Color CardBottom);

    // The blueprint's base, straight from its :root block.
    private static readonly Color V2DarkWindow = Parse("#111319");
    private static readonly Color V2DarkCard = Parse("#15181F");
    private static readonly Color V2LightWindow = Parse("#EFF1F6");
    private static readonly Color V2LightCard = Parse("#FFFFFF");

    // What the shipped palette calls Midnight (dark) and Paper (light), so a preset can offset
    // from the blueprint's base and keep its own tint.
    private static readonly Color DarkWindowBase = Parse("#121214");
    private static readonly Color DarkCardBase = Parse("#1C1C1F");
    private static readonly Color LightWindowBase = Parse("#F2F2F5");
    private static readonly Color LightCardBase = Parse("#FFFFFF");

    /// <summary>
    /// The text and status colours for a mode. Accent limits are in WCAG luminance.
    ///
    /// The dark status colours and the lower accent floor come from the v2 blueprint: its crimson
    /// (#E60012) sits at 0.168 luminance, so a 0.22 floor would repaint it a lighter red than the
    /// design. Accent labels therefore sit just under 4.5:1 - the design's own trade, kept so the
    /// port matches. Light mode keeps its darker status colours because red on white needs them.
    /// </summary>
    public static DisplayColors Display(bool light) => light
        ? new DisplayColors(
            Parse("#16161A"), Parse("#2C2C33"), Parse("#3C3C45"), Parse("#5A5A64"),
            Parse("#6E6E78"), Parse("#8A8A94"), Parse("#B42318"), Parse("#9A5B00"),
            Parse("#1B7F3A"), Parse("#C2182E"), Parse("#66000000"), 0.08, 0.18)
        : new DisplayColors(
            TextPrimary, Parse("#E0E0E0"), Parse("#C8C8D0"), Parse("#A0A0A8"),
            TextMuted, Parse("#5A6072"), Parse("#FF1E32"), Parse("#F59E0B"),
            Parse("#10B981"), Parse("#FF5C7A"), Parse("#99000000"), 0.16, 0.70);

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

    /// <summary>
    /// The blueprint's structure, derived from the active window and card so every surface and
    /// section preset still works. Midnight and Paper reproduce the blueprint's hexes exactly;
    /// any other preset applies the same offsets to its own tint.
    /// </summary>
    private static CanvasColors Canvas(Color window, Color card, bool light)
    {
        var windowBase = light ? V2LightWindow : V2DarkWindow;
        var cardBase = light ? V2LightCard : V2DarkCard;

        // Presets are offsets from the blueprint's base, bounded: the Black surface is 18 levels
        // below Midnight, and an unbounded offset collapses the shell to one flat black (bg0,
        // chrome, well and track all clamp to 0). The bound keeps every layer distinguishable
        // while Midnight and Paper still reproduce the blueprint's hexes exactly.
        var windowDelta = ClampDelta(Delta(window, light ? LightWindowBase : DarkWindowBase));
        var cardDelta = ClampDelta(Delta(card, light ? LightCardBase : DarkCardBase));

        Color W(int r, int g, int b) => Offset(windowBase, windowDelta, r, g, b);
        Color C(int r, int g, int b) => Offset(cardBase, cardDelta, r, g, b);

        return light
            ? new CanvasColors(
                W(-6, -6, -5), W(0, 0, 0), C(0, 0, 0), C(-9, -8, -5),
                W(8, 7, 5), W(12, 10, 7), W(-2, -2, -1),
                C(-41, -36, -25), C(-62, -55, -39), C(-34, -29, -19),
                C(-23, -20, -12), C(-54, -47, -32),
                C(0, 0, 0), C(-5, -4, -2), C(-11, -9, -5))
            : new CanvasColors(
                W(-8, -9, -12), W(0, 0, 0), C(2, 2, 4), C(8, 9, 17),
                W(-6, -6, -7), W(-5, -5, -5), W(-4, -4, -4),
                C(16, 17, 23), C(29, 32, 41), C(13, 14, 20),
                C(5, 6, 9), C(21, 24, 33),
                C(5, 6, 9), C(0, 0, 0), C(-3, -4, -6));
    }

    private static (int R, int G, int B) Delta(Color a, Color b) =>
        (a.R - b.R, a.G - b.G, a.B - b.B);

    private static (int R, int G, int B) ClampDelta((int R, int G, int B) delta) =>
        (Math.Clamp(delta.R, -MaxDelta, MaxDelta),
         Math.Clamp(delta.G, -MaxDelta, MaxDelta),
         Math.Clamp(delta.B, -MaxDelta, MaxDelta));

    private const int MaxDelta = 12;

    private static Color Offset(Color basis, (int R, int G, int B) delta, int r, int g, int b) =>
        Color.FromRgb(
            (byte)Math.Clamp(basis.R + delta.R + r, 0, 255),
            (byte)Math.Clamp(basis.G + delta.G + g, 0, 255),
            (byte)Math.Clamp(basis.B + delta.B + b, 0, 255));

    /// <summary>The card interior gradient: CSS 158deg, i.e. down and slightly to the left.</summary>
    private static LinearGradientBrush CardGradient(CanvasColors canvas, int lift = 0)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.3125, 0.0365),
            EndPoint = new Point(0.6875, 0.9635)
        };

        brush.GradientStops.Add(new GradientStop(Nudge(canvas.CardTop, lift), 0));
        brush.GradientStops.Add(new GradientStop(Nudge(canvas.CardMid, lift), 0.46));
        brush.GradientStops.Add(new GradientStop(Nudge(canvas.CardBottom, lift), 1));
        return brush;
    }

    /// <summary>
    /// The GPU chart series. Cyan is the blueprint's series colour and is kept unless the accent is
    /// close to it; then the first candidate that clears a 40-degree hue gap wins, so the two
    /// series are never the same colour.
    /// </summary>
    private static Color SeriesGpu(Color accent)
    {
        var accentHue = ToHsl(accent).H * 360;

        Color? farthest = null;
        var farthestGap = -1.0;

        foreach (var candidate in SeriesCandidates)
        {
            var gap = Math.Abs((ToHsl(candidate).H * 360) - accentHue);
            gap = Math.Min(gap, 360 - gap);

            if (gap >= MinSeriesHueGap)
                return candidate;

            if (gap > farthestGap)
            {
                farthestGap = gap;
                farthest = candidate;
            }
        }

        return farthest ?? SeriesCandidates[0];
    }

    /// <summary>Degrees of hue that keep two series readable as different colours.</summary>
    private const double MinSeriesHueGap = 40;

    private static readonly Color[] SeriesCandidates =
        [Parse("#00E5FF"), Parse("#B388FF"), Parse("#F59E0B"), Parse("#10B981")];

    /// <summary>
    /// Guards the derivation: the blueprint's own window and card must reproduce the hexes in its
    /// :root block exactly. Checked once at startup so a tweaked offset cannot silently move the
    /// design. Returns the first mismatch, or null when everything matches.
    /// </summary>
    public static string? BlueprintDrift()
    {
        var dark = Canvas(DarkWindowBase, DarkCardBase, light: false);
        var light = Canvas(LightWindowBase, LightCardBase, light: true);

        (string Name, Color Actual, string Expected)[] expected =
        [
            ("dark bg1", dark.Bg1, "#111319"),
            ("dark bg0", dark.Bg0, "#090A0D"),
            ("dark bg2", dark.Bg2, "#171A23"),
            ("dark bg3", dark.Bg3, "#1D2130"),
            ("dark chrome", dark.Chrome, "#0B0D12"),
            ("dark chrome2", dark.Chrome2, "#0C0E14"),
            ("dark well", dark.Well, "#0D0F15"),
            ("dark line", dark.Line, "#252936"),
            ("dark line2", dark.Line2, "#323848"),
            ("dark track", dark.Track, "#222633"),
            ("dark keycap", dark.Keycap, "#1A1E28"),
            ("dark keycap edge", dark.KeycapEdge, "#2A3040"),
            ("dark card top", dark.CardTop, "#1A1E28"),
            ("dark card bottom", dark.CardBottom, "#121419"),
            ("light bg1", light.Bg1, "#EFF1F6"),
            ("light bg0", light.Bg0, "#E9EBF1"),
            ("light line2", light.Line2, "#C1C8D8"),
            ("light card bottom", light.CardBottom, "#F4F6FA")
        ];

        foreach (var (name, actual, expectedHex) in expected)
        {
            var hex = Hex(actual);
            if (!string.Equals(hex, expectedHex, StringComparison.OrdinalIgnoreCase))
                return $"{name} is {hex}, blueprint says {expectedHex}";
        }

        return null;
    }

    /// <summary>A positive amount lifts, a negative one shades: white cards cannot be lifted.</summary>
    private static Color Nudge(Color colour, int amount) =>
        amount >= 0 ? Lift(colour, amount) : Shade(colour, -amount);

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
        bool light)
    {
        var display = Display(light);
        var accent = ClampLuminance(requestedAccent, display.AccentMin, display.AccentMax);
        var chrome = WithCard(light ? ChromeLight(surface) : Chrome(surface), card, light);
        var canvas = Canvas(chrome.Window, chrome.Card, light);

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

        // --- chrome -------------------------------------------------------------------------
        Add(d, "WindowBgBrush", chrome.Window);
        Add(d, "PanelDeepBrush", chrome.Panel);
        Add(d, "RailHoverBrush", chrome.RailHover);
        Add(d, "CardBgBrush", chrome.Card);
        Add(d, "SurfaceHoverBrush", chrome.SurfaceHover);
        Add(d, "SurfaceRaisedBrush", chrome.SurfaceRaised);
        Add(d, "SurfaceActiveBrush", chrome.SurfaceActive);
        Add(d, "BorderSubtleBrush", chrome.Border);
        Add(d, "GridLineBrush", chrome.Grid);
        Add(d, "ToggleTrackBrush", chrome.Toggle);
        Add(d, "DividerBrush", chrome.Divider);

        // --- v2 structure -------------------------------------------------------------------
        // The blueprint's shell and card system. The older keys above stay until the last page
        // is ported; new markup uses these.
        Add(d, "Bg0Brush", canvas.Bg0);
        Add(d, "Bg1Brush", canvas.Bg1);
        Add(d, "Bg2Brush", canvas.Bg2);
        Add(d, "Bg3Brush", canvas.Bg3);
        Add(d, "ChromeBrush", canvas.Chrome);
        Add(d, "Chrome2Brush", canvas.Chrome2);
        Add(d, "WellBrush", canvas.Well);
        Add(d, "LineBrush", canvas.Line);
        Add(d, "Line2Brush", canvas.Line2);
        Add(d, "TrackBrush", canvas.Track);
        Add(d, "KeycapBrush", canvas.Keycap);
        Add(d, "KeycapEdgeBrush", canvas.KeycapEdge);
        d["CardGradBrush"] = CardGradient(canvas);
        d["CardHoverGradBrush"] = CardGradient(canvas, light ? -4 : 5);

        // The shell's own gradients: the titlebar fades from the chrome into the body, the brand
        // glyph runs accent to near-black, and the underline under the titlebar fades out.
        d["TitleGradBrush"] = new LinearGradientBrush(canvas.Chrome, canvas.Bg1, 90);
        d["BrandGradBrush"] = new LinearGradientBrush(accent, Color.FromArgb(158, 0, 0, 0), 60);
        d["TitleUnderlineBrush"] = new LinearGradientBrush(accent, Colors.Transparent, 0);

        // --- text ---------------------------------------------------------------------------
        Add(d, "TextPrimaryBrush", display.TextPrimary);
        Add(d, "TextStrongBrush", display.TextStrong);
        Add(d, "TextBodyBrush", display.TextBody);
        Add(d, "TextSecondaryBrush", display.TextSecondary);
        Add(d, "TextMutedBrush", display.TextMuted);
        Add(d, "TextDimBrush", display.TextDim);

        // --- accent -------------------------------------------------------------------------
        Add(d, "AccentBrush", accent);
        Add(d, "AccentHoverBrush", accentHover);
        Add(d, "AccentDeepBrush", accentDeep);
        Add(d, "AccentWashBrush", accentWash);
        Add(d, "AccentSoftBrush", Color.FromArgb(41, accent.R, accent.G, accent.B));
        // Text sits on AccentDeepBrush, so pick ink by WCAG contrast against that fill.
        var onAccentInk = Parse("#0A0B0E");
        Add(d, "OnAccentBrush", Contrast(onAccentInk, accentDeep) > Contrast(Colors.White, accentDeep) ? onAccentInk : Colors.White);

        // --- fixed status -------------------------------------------------------------------
        Add(d, "DangerBrush", display.Danger);
        Add(d, "WarnBrush", display.Warn);
        Add(d, "SuccessBrush", display.Success);
        Add(d, "HotBrush", hot);
        Add(d, "CyanBrush", light ? Parse("#0E7490") : Parse("#00E5FF"));
        var seriesGpu = ClampLuminance(SeriesGpu(accent), display.AccentMin, display.AccentMax);
        Add(d, "SeriesGpuBrush", seriesGpu);
        Add(d, "SeriesGpuSoftBrush", Color.FromArgb(36, seriesGpu.R, seriesGpu.G, seriesGpu.B));
        Add(d, "CyanSoftBrush", Color.FromArgb(light ? (byte)22 : (byte)26, 0x00, 0xE5, 0xFF));
        Add(d, "QuietModeBrush", light ? Parse("#64748B") : Parse("#E2E8F0"));
        d["GridHatchBrush"] = new SolidColorBrush(light
            ? Color.FromArgb(0x07, 0x14, 0x1A, 0x28)
            : Color.FromArgb(0x04, 0xFF, 0xFF, 0xFF));
        d["GridLineOverlayBrush"] = new SolidColorBrush(light
            ? Color.FromArgb(0x09, 0x14, 0x1A, 0x28)
            : Color.FromArgb(0x05, 0xFF, 0xFF, 0xFF));
        Add(d, "DangerSoftBrush", Color.FromArgb(20, display.Danger.R, display.Danger.G, display.Danger.B));
        Add(d, "WarnSoftBrush", Color.FromArgb(20, display.Warn.R, display.Warn.G, display.Warn.B));
        Add(d, "SuccessSoftBrush", Color.FromArgb(20, display.Success.R, display.Success.G, display.Success.B));
        Add(d, "ScrimBrush", display.Scrim);

        // --- desktop redesign semantic tokens ----------------------------------------------
        // Layered on top of Canvas(...) so BlueprintDrift() remains exact. Adapts smoothly
        // across all Dark and Light surface/card/accent choices.
        var isMidnightDefault = !light && surface == ThemeSurface.Midnight && card == ThemeCard.Default;
        var desktopBg = isMidnightDefault ? Parse("#0C0C13") : (light ? canvas.Bg1 : Shade(canvas.Bg1, 4));
        var desktopPanel = isMidnightDefault ? Parse("#13131D") : (light ? canvas.CardTop : Nudge(canvas.CardBottom, 2));
        var desktopPanelInner = isMidnightDefault ? Parse("#191926") : (light ? Shade(desktopPanel, 9) : Lift(desktopPanel, 6));
        var desktopPanelHover = isMidnightDefault ? Parse("#1B1B29") : (light ? Nudge(desktopPanel, -12) : Lift(desktopPanel, 8));
        var desktopLine = isMidnightDefault ? Parse("#24243A") : canvas.Line;
        var desktopLine2 = isMidnightDefault ? Parse("#2F2F4A") : canvas.Line2;
        var accentActiveBg = light
            ? Tint(accent, saturation: 0.35, lightness: 0.92)
            : Blend(desktopPanelInner, accent, 0.22);
        var gpuSleepBg = light
            ? Tint(Parse("#0891B2"), saturation: 0.38, lightness: 0.93)
            : Parse("#0E2530");
        var gpuSleepBorder = light
            ? Parse("#67C5D6")
            : Parse("#164E63");
        var successSoftBorder = light
            ? Blend(display.Success, Colors.White, 0.55)
            : Parse("#14532D");
        var warnBannerBg = light
            ? Parse("#FEF7E6")
            : Parse("#251D10");
        var warnBannerBorder = light
            ? Parse("#E7C67A")
            : Parse("#6B4E16");
        var warnBannerText = light
            ? Parse("#92400E")
            : Parse("#FCD34D");
        var dangerBannerBg = light
            ? Parse("#FEECEE")
            : Parse("#2A0F17");
        var dangerBannerBorder = light
            ? Parse("#F2A8B2")
            : Parse("#7F1D1D");
        var dangerBannerText = light
            ? Parse("#B91C1C")
            : Parse("#FCA5A5");

        Add(d, "DesktopBgBrush", desktopBg);
        Add(d, "DesktopPanelBrush", desktopPanel);
        Add(d, "DesktopPanelInnerBrush", desktopPanelInner);
        Add(d, "DesktopPanelHoverBrush", desktopPanelHover);
        Add(d, "DesktopLineBrush", desktopLine);
        Add(d, "DesktopLine2Brush", desktopLine2);
        Add(d, "AccentActiveBgBrush", accentActiveBg);
        Add(d, "GpuSleepBgBrush", gpuSleepBg);
        Add(d, "GpuSleepBorderBrush", gpuSleepBorder);
        Add(d, "SuccessSoftBorderBrush", successSoftBorder);
        Add(d, "WarnBannerBgBrush", warnBannerBg);
        Add(d, "WarnBannerBorderBrush", warnBannerBorder);
        Add(d, "WarnBannerTextBrush", warnBannerText);
        Add(d, "DangerBannerBgBrush", dangerBannerBg);
        Add(d, "DangerBannerBorderBrush", dangerBannerBorder);
        Add(d, "DangerBannerTextBrush", dangerBannerText);
        d["GpuSleepGradBrush"] = new LinearGradientBrush(gpuSleepBg, desktopPanel, 45);
        d["AccentGradCardBrush"] = new LinearGradientBrush(
            light ? accentWash : Blend(desktopPanel, accent, 0.16), desktopPanel, 0);

        // --- fan curve ramp -----------------------------------------------------------------
        var ramp = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        ramp.GradientStops.Add(new GradientStop(ramp0, 0.0));
        ramp.GradientStops.Add(new GradientStop(ramp1, 0.35));
        ramp.GradientStops.Add(new GradientStop(ramp2, 0.70));
        ramp.GradientStops.Add(new GradientStop(hot, 1.0));
        d["FanRampBrush"] = ramp;

        return d;
    }

    // -- helpers -----------------------------------------------------------------------------

    private static void Add(ResourceDictionary d, string key, Color c) =>
        d[key] = new SolidColorBrush(c);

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

    /// <summary>WCAG contrast ratio between two colours.</summary>
    private static double Contrast(Color a, Color b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>Dark ink or white, whichever contrasts more with <paramref name="bg"/>
    /// (chosen by luminance, so it is safe against any badge/fill colour in either theme).</summary>
    public static Color ReadableForeground(Color bg) =>
        Contrast(Parse("#0A0B0E"), bg) >= Contrast(Colors.White, bg) ? Parse("#0A0B0E") : Colors.White;

    /// <summary>Pulls a user colour into the display accent luminance window for the current
    /// light/dark mode, so it stays readable as a label/border on the button surface.</summary>
    public static Color ReadableLabel(Color raw, bool light)
    {
        var display = Display(light);
        return ClampLuminance(raw, display.AccentMin, display.AccentMax);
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

    /// <summary>Keeps the accent's hue but resets saturation and lightness, which is how the
    /// original hand-picked wash (#1A1225) was made. A plain blend does not reproduce it.</summary>
    private static Color Tint(Color accent, double saturation, double lightness)
    {
        var (h, s, _) = ToHsl(accent);
        return FromHsl(h, Math.Min(s, saturation), lightness);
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
