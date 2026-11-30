using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Nitrous.Diagnostics;
using Nitrous.Managers;

using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using SystemFonts = System.Windows.SystemFonts;
using Application = System.Windows.Application;
using Brush = System.Windows.Media.Brush;

namespace Nitrous.Ui.Theme;

/// <summary>Light, dark, or follow the Windows app theme.</summary>
public enum AppTheme
{
    Dark,
    Light,
    System,
    DayNight
}

/// <summary>
/// Installs and swaps the appearance palette. Called once before the dashboard window exists,
/// then again whenever the user changes a theme choice or Windows flips its app theme.
///
/// Dark and light keep separate accent, background and card choices. The stored choice is either
/// "auto" (follow the Windows accent) or the hex of one of <see cref="ThemePalette.Choices"/>.
/// Appearance only - this never touches a hardware setting.
/// </summary>
internal static class ThemeManager
{
    private const string ChoiceKey = "AccentChoice";
    private const string SurfaceKey = "BackgroundChoice";
    private const string CardKey = "SectionsChoice";
    private const string FontKey = "FontChoice";
    private const string ModeKey = "AppTheme";
    private const string BackdropKey = "WindowBackdrop";
    private const string ImportedThemePathKey = "ImportedThemePath";
    private const string LightPrefix = "Light";
    private const string LightDefaultChoice = "#B388FF";
    private static readonly TimeSpan DayStart = TimeSpan.FromHours(7);
    private static readonly TimeSpan NightStart = TimeSpan.FromHours(19);
    public const string Auto = "auto";

    /// <summary>Stored when the font should be whatever Windows uses for its own UI text.</summary>
    public const string AutoFont = "auto";

    /// <summary>
    /// What a machine with no saved choice gets. Nitrous is violet: following the Windows accent is
    /// offered, not assumed, so a fresh install looks like the screenshots and the branding.
    /// </summary>
    public static readonly string DefaultChoice = ThemePalette.Hex(ThemePalette.DefaultAccent);

    private static ResourceDictionary? _installed;
    private static AppTheme _mode = AppTheme.Dark;
    private static bool _light;
    private static ThemePalette.BackdropMode _backdrop = ThemePalette.BackdropMode.Mica;
    private static ModeState _dark = new();
    private static ModeState _lightState = new();
    private static Color _accent = ThemePalette.DefaultAccent;
    private static Color _systemAccent = ThemePalette.DefaultAccent;
    private static ThemePalette.DisplayColors _display = ThemePalette.Display(false);
    private static string _font = AutoFont;
    private static ThemeFileDocument? _customTheme;

    /// <summary>One mode's saved choices. Surface and card belong to the same light/dark family.</summary>
    private sealed class ModeState
    {
        public string Choice = DefaultChoice;
        public ThemePalette.ThemeSurface Surface = ThemePalette.ThemeSurface.Black;
        public ThemePalette.ThemeCard Card = ThemePalette.ThemeCard.Default;
    }

    private static ModeState Active => _light ? _lightState : _dark;

    private static readonly (string Name, ThemePalette.ThemeSurface Surface)[] DarkSurfaces =
    [
        ("Black", ThemePalette.ThemeSurface.Black),
        ("Midnight", ThemePalette.ThemeSurface.Midnight),
        ("Graphite", ThemePalette.ThemeSurface.Graphite),
        ("Slate", ThemePalette.ThemeSurface.Slate),
        ("Navy", ThemePalette.ThemeSurface.Navy)
    ];

    private static readonly (string Name, ThemePalette.ThemeSurface Surface)[] LightSurfaces =
    [
        ("Paper", ThemePalette.ThemeSurface.Paper),
        ("White", ThemePalette.ThemeSurface.White),
        ("Warm", ThemePalette.ThemeSurface.Warm),
        ("Cool", ThemePalette.ThemeSurface.Cool)
    ];

    private static readonly (string Name, ThemePalette.ThemeCard Card)[] DarkCards =
    [
        ("Default", ThemePalette.ThemeCard.Default),
        ("Black", ThemePalette.ThemeCard.Black),
        ("Graphite", ThemePalette.ThemeCard.Graphite),
        ("Slate", ThemePalette.ThemeCard.Slate)
    ];

    private static readonly (string Name, ThemePalette.ThemeCard Card)[] LightCards =
    [
        ("Default", ThemePalette.ThemeCard.Default),
        ("White", ThemePalette.ThemeCard.White),
        ("Warm", ThemePalette.ThemeCard.Warm),
        ("Cool", ThemePalette.ThemeCard.Cool)
    ];

    /// <summary>The window background presets for the active mode, in SETUP list order.</summary>
    public static (string Name, ThemePalette.ThemeSurface Surface)[] Surfaces =>
        _light ? LightSurfaces : DarkSurfaces;

    /// <summary>The card ("sections") presets for the active mode, in SETUP list order.</summary>
    public static (string Name, ThemePalette.ThemeCard Card)[] Cards =>
        _light ? LightCards : DarkCards;

    /// <summary>
    /// Font candidates, in display order, split into UI faces and code faces. Only the ones this
    /// machine actually has are offered - see <see cref="FontFamilies"/> - so the list can never
    /// show a choice that would quietly fall back to the Windows font.
    /// </summary>
    private static readonly (string Name, string Family)[] FontCandidates =
    [
        ("Segoe UI Variable Text", "Segoe UI Variable Text"),
        ("Segoe UI Variable Display", "Segoe UI Variable Display"),
        ("Segoe UI", "Segoe UI"),
        ("Bahnschrift", "Bahnschrift"),
        ("Calibri", "Calibri"),
        ("Tahoma", "Tahoma"),
        ("Trebuchet MS", "Trebuchet MS"),
        ("Inter", "Inter"),

        // Code faces. Wider than the UI faces at the same size, so they look best in the SETUP
        // list rather than on the dense fan cards.
        ("Cascadia Code", "Cascadia Code"),
        ("Cascadia Mono", "Cascadia Mono"),
        ("Consolas", "Consolas"),
        ("JetBrains Mono", "JetBrains Mono"),
        ("Iosevka NF", "Iosevka NF"),
        ("Fira Code", "Fira Code")
    ];

    private static (string Name, string Family)[]? _fonts;

    /// <summary>Windows default, then every candidate family this machine has installed.</summary>
    public static (string Name, string Family)[] FontFamilies => _fonts ??= BuildFonts();

    /// <summary>Raised after the palette has been replaced, so code that caches a brush can refresh.</summary>
    public static event Action? Changed;

    public static AppTheme Mode => _mode;

    public static bool IsLight => _customTheme?.Colors.Background is Color background
        ? ThemePalette.Luminance(background) >= 0.18
        : _light;

    public static bool IsSystem => _mode == AppTheme.System;

    public static string? ImportedThemeName => _customTheme?.Name;

    public static string Choice => _customTheme?.Colors.Accent is Color importedAccent
        ? ThemePalette.Hex(importedAccent)
        : Active.Choice;

    public static Color Accent => _accent;

    public static ThemePalette.ThemeSurface Surface => Active.Surface;

    public static ThemePalette.ThemeCard Card => Active.Card;

    public static ThemePalette.BackdropMode Backdrop => ThemePalette.BackdropMode.Solid;

    public static bool HighContrastActive => SystemParameters.HighContrast;

    public static string FontChoice => _font;

    /// <summary>The family the windows inherit. Resolved on every install, never cached.</summary>
    public static FontFamily FontFamily => ResolveFont(_font);

    public static FontFamily DisplayFontFamily => ResolveDisplayFont(_font);

    /// <summary>Hex strings for the view-model properties that bind directly to a brush.</summary>
    public static string AccentHex => ThemePalette.Hex(_accent);

    public static string AccentDeepHex =>
        ThemePalette.Hex(ThemePalette.Blend(_accent, Colors.Black, 0.12));

    public static string TextPrimaryHex => ThemePalette.Hex(_display.TextPrimary);

    public static string TextMutedHex => ThemePalette.Hex(_display.TextMuted);

    public static string DangerHex => ThemePalette.Hex(_display.Danger);

    public static string WarnHex => ThemePalette.Hex(_display.Warn);

    public static string SuccessHex => ThemePalette.Hex(_display.Success);

    /// <summary>The accent as it is actually drawn in this mode, after the readability clamp.</summary>
    public static Color DisplayAccent(string choice) =>
        ThemePalette.ClampLuminance(Resolve(choice), _display.AccentMin, _display.AccentMax);

    /// <summary>Loads the saved choices and installs the palette. Safe to call twice.</summary>
    public static void Initialise(Application app)
    {
        _mode = ReadMode(SettingsManager.Get(ModeKey, nameof(AppTheme.Dark)));
        _dark = LoadState(light: false);
        _lightState = LoadState(light: true);
        _font = ReadFont(SettingsManager.Get(FontKey, AutoFont));
        _backdrop = ReadBackdrop(SettingsManager.Get(BackdropKey, nameof(ThemePalette.BackdropMode.Mica)));
        _systemAccent = ReadWindowsAccent();
        _customTheme = ThemeFileManager.LoadStored(SettingsManager.Get(ImportedThemePathKey, string.Empty));
        _light = ResolveLight(_mode);
        if (_customTheme?.Colors.Background is Color importedBackground)
            _light = ThemePalette.Luminance(importedBackground) >= 0.18;
        Install(app);

        // Diagnostics answer "why don't I see Inter?" without a round trip: it lists what this
        // machine offered and what the saved choice resolved to.
        Logger.Info($"Font: saved '{_font}' resolved to '{FontFamily.Source}'; " +
                    $"{FontFamilies.Length - 1} of {FontCandidates.Length} candidate families installed.");
        Logger.Info($"Theme: mode {_mode} resolved to {(_light ? "light" : "dark")}; " +
                    $"accent {ThemePalette.Hex(_accent)}.");

        // The user can change the Windows accent while Nitrous is open.
        SystemParameters.StaticPropertyChanged += (_, e) =>
        {
            var highContrastChanged = e.PropertyName == nameof(SystemParameters.HighContrast);
            var accentMayHaveChanged = e.PropertyName is nameof(SystemParameters.WindowGlassColor) or "";
            if (!highContrastChanged && !(accentMayHaveChanged && Active.Choice == Auto)) return;

            app.Dispatcher.BeginInvoke(() =>
            {
                if (!highContrastChanged && Active.Choice != Auto) return;
                _systemAccent = ReadWindowsAccent();
                Install(app);
                Changed?.Invoke();
            });
        };

        // Windows' light/dark app theme can flip while Nitrous is open. The event arrives on
        // SystemEvents' own thread, so marshal it to the application.
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == Microsoft.Win32.UserPreferenceCategory.Accessibility)
            {
                app.Dispatcher.BeginInvoke(() =>
                {
                    Install(app);
                    Changed?.Invoke();
                });
                return;
            }

            if (e.Category is not (Microsoft.Win32.UserPreferenceCategory.General
                or Microsoft.Win32.UserPreferenceCategory.VisualStyle
                or Microsoft.Win32.UserPreferenceCategory.Color))
            {
                return;
            }

            app.Dispatcher.BeginInvoke(() =>
            {
                _systemAccent = ReadWindowsAccent();
                if (_mode != AppTheme.System) return;
                var wasLight = _light;
                _light = ResolveLight(_mode);
                if (_light == wasLight) return;

                Install(app);
                Changed?.Invoke();
            });
        };
    }

    /// <summary>Applies a new accent choice to the active mode, persists it, and reports the change.</summary>
    public static void Set(Application? app, string choice)
    {
        if (app is null)
            return;

        ClearImportedTheme();
        Active.Choice = choice;
        Install(app);
        SaveActive(ChoiceKey, Active.Choice);
        Changed?.Invoke();
    }

    /// <summary>Switches the window background preset and keeps everything else.</summary>
    public static void SetBackground(Application? app, ThemePalette.ThemeSurface surface)
    {
        if (app is null)
            return;

        ClearImportedTheme();
        Active.Surface = surface;
        Install(app);
        SaveActive(SurfaceKey, surface.ToString());
        Changed?.Invoke();
    }

    /// <summary>Switches the card ("sections") preset and keeps everything else.</summary>
    public static void SetSections(Application? app, ThemePalette.ThemeCard card)
    {
        if (app is null)
            return;

        ClearImportedTheme();
        Active.Card = card;
        Install(app);
        SaveActive(CardKey, card.ToString());
        Changed?.Invoke();
    }

    /// <summary>Switches the window backdrop without changing the selected color theme.</summary>
    public static void SetBackdrop(Application? app, ThemePalette.BackdropMode backdrop)
    {
        if (app is null)
            return;

        _backdrop = backdrop;
        Install(app);
        SettingsManager.Save(BackdropKey, backdrop.ToString());
        Changed?.Invoke();
    }

    /// <summary>Switches the UI font family and keeps everything else.</summary>
    public static void SetFont(Application? app, string family)
    {
        if (app is null)
            return;

        _font = ReadFont(family);
        Install(app);
        SettingsManager.Save(FontKey, _font);
        Changed?.Invoke();
    }

    /// <summary>Switches light, dark or system and installs the matching saved choices.</summary>
    public static void SetMode(Application? app, AppTheme mode)
    {
        if (app is null)
            return;

        ClearImportedTheme();
        _mode = mode;
        _light = ResolveLight(mode);
        Install(app);
        SettingsManager.Save(ModeKey, mode.ToString());
        Changed?.Invoke();
    }

    /// <summary>
    /// Applies a named preset: accent, window background and card surface at once, so the
    /// dashboard is rebuilt once rather than three times.
    /// </summary>
    public static void SetPreset(
        Application? app,
        string choice,
        ThemePalette.ThemeSurface surface,
        ThemePalette.ThemeCard card)
    {
        if (app is null)
            return;

        ClearImportedTheme();
        Active.Surface = surface;
        Active.Card = card;
        Active.Choice = choice;
        Install(app);
        SaveActive(ChoiceKey, Active.Choice);
        SaveActive(SurfaceKey, surface.ToString());
        SaveActive(CardKey, card.ToString());
        Changed?.Invoke();
    }

    /// <summary>Refreshes registry-backed theme inputs when the appearance selector is opened.</summary>
    public static void RefreshForOpen(Application? app)
    {
        if (app is null) return;

        var wasLight = _light;
        if (_customTheme is null)
            _light = ResolveLight(_mode);

        var previousAccent = _systemAccent;
        _systemAccent = ReadWindowsAccent();
        var autoAccentActive = (_customTheme?.Colors.Accent is null) && Active.Choice == Auto;
        if (_light == wasLight && (!autoAccentActive || _systemAccent == previousAccent)) return;

        Install(app);
        Changed?.Invoke();
    }

    public static void SetImportedTheme(Application? app, ThemeFileDocument theme)
    {
        if (app is null || string.IsNullOrWhiteSpace(theme.FilePath)) return;

        _customTheme = theme;
        if (theme.Colors.Background is Color background)
            _light = ThemePalette.Luminance(background) >= 0.18;
        else
            _light = ResolveLight(_mode);

        SettingsManager.Save(ImportedThemePathKey, theme.FilePath);
        Install(app);
        Changed?.Invoke();
    }

    public static ThemeFileDocument CreateExportDocument()
    {
        var suffix = IsLight ? "light" : "dark";
        var colors = new ThemeFileColors
        {
            Background = InstalledColor("ThemeBackgroundBrush"),
            Foreground = InstalledColor("ThemeForegroundBrush"),
            Secondary = InstalledColor("TextSecondaryBrush"),
            Tertiary = InstalledColor("TextDimBrush"),
            Accent = InstalledColor("ThemeAccentBrush"),
            Link = InstalledColor("LinkBrush"),
            Warning = InstalledColor("WarningBrush"),
            Critical = InstalledColor("CriticalBrush"),
            Success = InstalledColor("ThemeSuccessBrush"),
            Elevated = InstalledColor("ElevatedBrush")
        };
        return new ThemeFileDocument(
            1, $"nitrous-{suffix}-{Guid.NewGuid():N}",
            _customTheme?.Name ?? $"Nitrous {suffix}", colors,
            Description: "Exported from Nitrous.", ClosedNotch: "black");
    }

    private static ModeState LoadState(bool light)
    {
        var prefix = light ? LightPrefix : "";
        var defaultSurface = light
            ? ThemePalette.ThemeSurface.Paper
            : ThemePalette.ThemeSurface.Black;

        return new ModeState
        {
            Choice = SettingsManager.Get(prefix + ChoiceKey, light ? LightDefaultChoice : DefaultChoice),
            Surface = ReadSurface(
                SettingsManager.Get(prefix + SurfaceKey, defaultSurface.ToString()), light),
            Card = ReadCard(SettingsManager.Get(prefix + CardKey, nameof(ThemePalette.ThemeCard.Default)), light)
        };
    }

    /// <summary>Writes to the keys of the resolved mode, so System edits the theme you can see.</summary>
    private static void SaveActive(string key, string value) =>
        SettingsManager.Save((_light ? LightPrefix : "") + key, value);

    private static AppTheme ReadMode(string? saved) =>
        Enum.TryParse<AppTheme>(saved, ignoreCase: true, out var mode) ? mode : AppTheme.Dark;

    private static ThemePalette.BackdropMode ReadBackdrop(string? saved) =>
        Enum.TryParse<ThemePalette.BackdropMode>(saved, ignoreCase: true, out var backdrop)
            ? backdrop
            : ThemePalette.BackdropMode.Mica;

    private static bool ResolveLight(AppTheme mode) => mode switch
    {
        AppTheme.Light => true,
        AppTheme.Dark => false,
        AppTheme.DayNight => IsDayNightLight(),
        _ => WindowsUsesLightTheme()
    };

    private static bool IsDayNightLight()
    {
        var localTime = DateTime.Now.TimeOfDay;
        return localTime >= DayStart && localTime < NightStart;
    }

    private static bool WindowsUsesLightTheme()
    {
        try
        {
            var value = Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 0);
            return value is int i && i != 0;
        }
        catch
        {
            return false;
        }
    }

    private static string ReadFont(string? saved)
    {
        if (string.IsNullOrWhiteSpace(saved) ||
            string.Equals(saved, AutoFont, StringComparison.OrdinalIgnoreCase))
            return AutoFont;

        // Only a curated family is accepted, so a stale or hand-edited settings value cannot put
        // the UI on a font that was never tested.
        foreach (var (_, family) in FontFamilies)
        {
            if (string.Equals(family, saved, StringComparison.OrdinalIgnoreCase))
                return family;
        }

        return AutoFont;
    }

    /// <summary>
    /// The family for a choice. Anything that is not installed falls back to the Windows UI font
    /// rather than letting WPF substitute a random one.
    /// </summary>
    private static FontFamily ResolveFont(string choice)
    {
        if (choice != AutoFont && IsInstalled(choice))
            return new FontFamily(choice);

        if (IsInstalled("Segoe UI Variable Text"))
            return new FontFamily("Segoe UI Variable Text");

        return SystemFonts.MessageFontFamily;
    }

    private static FontFamily ResolveDisplayFont(string choice)
    {
        if (choice != AutoFont && IsInstalled(choice))
            return new FontFamily(choice);

        return IsInstalled("Segoe UI Variable Display")
            ? new FontFamily("Segoe UI Variable Display")
            : ResolveFont(choice);
    }

    private static HashSet<string>? _installedFamilies;

    /// <summary>Every family WPF reports, read once per process.</summary>
    private static HashSet<string> InstalledFamilies =>
        _installedFamilies ??= new HashSet<string>(
            Fonts.SystemFontFamilies.Select(f => f.Source), StringComparer.OrdinalIgnoreCase);

    private static (string Name, string Family)[] BuildFonts()
    {
        var list = new List<(string Name, string Family)> { ("Automatic", AutoFont) };

        foreach (var candidate in FontCandidates)
        {
            if (InstalledFamilies.Contains(candidate.Family))
                list.Add(candidate);
        }

        return [.. list];
    }

    private static bool IsInstalled(string family) => InstalledFamilies.Contains(family);

    private static bool IsLightSurface(ThemePalette.ThemeSurface surface) =>
        surface is ThemePalette.ThemeSurface.Paper or ThemePalette.ThemeSurface.White
            or ThemePalette.ThemeSurface.Warm or ThemePalette.ThemeSurface.Cool;

    private static bool IsLightCard(ThemePalette.ThemeCard card) =>
        card is ThemePalette.ThemeCard.White or ThemePalette.ThemeCard.Warm
            or ThemePalette.ThemeCard.Cool;

    private static ThemePalette.ThemeSurface ReadSurface(string? saved, bool light)
    {
        if (!Enum.TryParse<ThemePalette.ThemeSurface>(saved, ignoreCase: true, out var surface))
            return light ? ThemePalette.ThemeSurface.Paper : ThemePalette.ThemeSurface.Black;

        // A stale value from the other family is not shown in this mode's list; fall back.
        if (IsLightSurface(surface) != light)
            return light ? ThemePalette.ThemeSurface.Paper : ThemePalette.ThemeSurface.Black;

        return surface;
    }

    private static ThemePalette.ThemeCard ReadCard(string? saved, bool light)
    {
        if (!Enum.TryParse<ThemePalette.ThemeCard>(saved, ignoreCase: true, out var card))
            return ThemePalette.ThemeCard.Default;

        if (card == ThemePalette.ThemeCard.Default)
            return card;

        if (IsLightCard(card) != light)
            return ThemePalette.ThemeCard.Default;

        return card;
    }

    /// <summary>The accent a choice resolves to right now.</summary>
    public static Color Resolve(string choice)
    {
        if (string.IsNullOrWhiteSpace(choice))
            return ThemePalette.DefaultAccent;

        if (choice == Auto)
            return WindowsAccent();

        foreach (var (name, hex) in ThemePalette.Choices)
        {
            if (string.Equals(hex, choice, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, choice, StringComparison.OrdinalIgnoreCase))
                return ThemePalette.Parse(hex);
        }

        // A colour the user picked themselves. Anything else falls back to the shipped accent.
        return TryParseHex(choice, out var custom) ? custom : ThemePalette.DefaultAccent;
    }

    /// <summary>
    /// <c>#RRGGBB</c>, the same form <see cref="ThemePalette.Hex"/> writes. Kept strict so a bad
    /// saved value can never reach the palette.
    /// </summary>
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

        colour = ThemePalette.Parse(s);
        return true;
    }

    private static void Install(Application app)
    {
        var state = Active;
        var requested = _customTheme?.Colors.Accent ?? Resolve(state.Choice);

        // Normalises anything unrecognised back to the shipped accent rather than persisting a bad
        // value. Kept in step with Resolve above so the stored choice and the applied accent agree.
        state.Choice = MatchChoice(state.Choice);
        var paletteLight = IsLight;
        _display = ThemePalette.Display(paletteLight);
        _accent = ThemePalette.ClampLuminance(requested, _display.AccentMin, _display.AccentMax);

        var next = ThemePalette.Build(
            _accent, state.Surface, state.Card, paletteLight, ThemePalette.BackdropMode.Solid, SystemParameters.HighContrast,
            _customTheme?.Colors,
            out var contrastAdjustments);
        _display = _display with
        {
            TextPrimary = PaletteColor(next, "TextPrimaryBrush") ?? _display.TextPrimary,
            TextMuted = PaletteColor(next, "TextMutedBrush") ?? _display.TextMuted,
            Danger = PaletteColor(next, "DangerBrush") ?? _display.Danger,
            Warn = PaletteColor(next, "WarnBrush") ?? _display.Warn,
            Success = PaletteColor(next, "SuccessBrush") ?? _display.Success
        };
        foreach (var adjustment in contrastAdjustments)
        {
            Logger.Info($"Theme contrast: {adjustment.Key} {adjustment.From} -> {adjustment.To}; " +
                $"ratio={adjustment.Ratio:0.00}:1 minimum={adjustment.Minimum:0.0}:1 met={adjustment.Met}.");
        }

        var merged = app.Resources.MergedDictionaries;

        if (_installed is not null)
            merged.Remove(_installed);

        // Inherited by every control in the window, and by the fan-curve window too.
        next["AppFontFamily"] = ResolveFont(_font);
        next["AppDisplayFontFamily"] = ResolveDisplayFont(_font);

        merged.Add(next);
        _installed = next;
    }

    private static string MatchChoice(string choice)
    {
        if (string.IsNullOrWhiteSpace(choice))
            return DefaultChoice;

        if (choice == Auto)
            return Auto;

        foreach (var (name, hex) in ThemePalette.Choices)
        {
            if (string.Equals(hex, choice, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, choice, StringComparison.OrdinalIgnoreCase))
                return hex;
        }

        // A colour picked by the user is stored as-is, normalised through the same formatter.
        if (TryParseHex(choice, out var custom))
            return ThemePalette.Hex(custom);

        return DefaultChoice;
    }

    /// <summary>The registry-backed OS accent is refreshed when Appearance opens or Windows changes it.</summary>
    private static Color WindowsAccent() => _systemAccent;

    private static Color ReadWindowsAccent()
    {
        try
        {
            var value = Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "ColorizationColor", null);
            var argb = value switch
            {
                int signed => unchecked((uint)signed),
                uint unsigned => unsigned,
                long signedLong when signedLong is >= 0 and <= uint.MaxValue => (uint)signedLong,
                _ => 0u
            };
            if (argb != 0)
                return Color.FromRgb((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
        }
        catch
        {
            // Try the live WPF color, then the shipped accent.
        }

        try
        {
            var glass = SystemParameters.WindowGlassColor;
            if (glass.A > 0 && (glass.R + glass.G + glass.B) > 0)
                return Color.FromRgb(glass.R, glass.G, glass.B);
        }
        catch
        {
            // Fall through to the shipped accent rather than showing an unthemed window.
        }

        return ThemePalette.DefaultAccent;
    }

    private static void ClearImportedTheme()
    {
        if (_customTheme is null) return;
        _customTheme = null;
        _light = ResolveLight(_mode);
        SettingsManager.Save(ImportedThemePathKey, string.Empty);
    }

    private static Color? InstalledColor(string key) =>
        _installed is not null && _installed[key] is SolidColorBrush brush ? brush.Color : null;

    private static Color? PaletteColor(ResourceDictionary palette, string key) =>
        palette[key] is SolidColorBrush brush ? brush.Color : null;
}
