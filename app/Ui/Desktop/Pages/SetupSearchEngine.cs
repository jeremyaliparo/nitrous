using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Nitrous.Localization;

namespace Nitrous.Ui.Desktop.Pages;

internal sealed record SetupSearchEntry(
    string Id,
    string Title,
    string Desc,
    string Category,
    string SubTab,
    string TargetName,
    string[] RelatedXamlKeys,
    string[] ExtraLocalizedKeys,
    string Keywords);

internal sealed record SetupSearchHit(
    SetupSearchEntry Entry,
    int Score,
    string? MatchedDetail);

internal readonly record struct HighlightSpan(int Start, int Length);

internal static class SetupSearchEngine
{
    private const int MaxQueryTokens = 8;
    private const int MaxDetailLength = 48;

    private static readonly char[] TokenSeparators =
    [
        ' ', '\t', '\r', '\n', '/', '·', '&', ',', '-', '_', ':', '(', ')', '—', '–', '.'
    ];

    private static readonly Dictionary<string, string> SpellingAliases = new(StringComparer.Ordinal)
    {
        ["colour"] = "color",
        ["colours"] = "color",
        ["licence"] = "license",
        ["licences"] = "license",
        ["behaviour"] = "behavior",
        ["behaviours"] = "behavior",
        ["minimise"] = "minimize",
        ["maximise"] = "maximize",
        ["centre"] = "center",
        ["optimise"] = "optimize"
    };

    internal static readonly SetupSearchEntry[] Entries =
    [
        new(
            "battery_health",
            "Battery health",
            "Battery capacity, wear and charge cycles",
            "power",
            "",
            "SetupBatteryCard",
            ["S0488", "S0455", "S0704"],
            [],
            "battery health wear capacity cycles wh mwh degradation lifespan"),
        new(
            "charge_limit",
            "Charge limit",
            "Battery · stops charging at 80%",
            "power",
            "",
            "SetupChargeLimitRow",
            ["S0456", "S0489"],
            ["Charge to 100% once"],
            "charge limit 80% 100% charge once full charge battery cap conservation lifespan"),
        new(
            "usb_charging",
            "USB charging",
            "Power USB ports while off (10% / 20% / 30%)",
            "power",
            "",
            "SetupUsbChargingRow",
            ["S0490", "S0491", "S0492"],
            [],
            "usb charging off power off battery floor 10% 20% 30% phone port ports sleep"),
        new(
            "battery_calibration",
            "Battery calibration",
            "Drain to empty and recharge to 100%",
            "power",
            "",
            "BatteryCalibrationCard",
            ["S0493", "S0494", "S0495", "S0771", "S0772", "S0773"],
            [],
            "battery calibrate calibration drain empty full 100% capacity relearn cycle"),
        new(
            "auto_switch",
            "Auto-Switch Scene",
            "Switch scene on AC vs DC (battery)",
            "power",
            "",
            "SetupAutoSwitchCard",
            ["S0774", "S0070", "S0071", "S0748", "S0749"],
            [],
            "autoswitch auto switch scene power source ac dc plugged unplugged adapter charger battery automation profile"),
        new(
            "app_profiles",
            "App profiles",
            "Apply a scene while a chosen app runs",
            "power",
            "",
            "SetupAppProfilesCard",
            ["S0499", "S0500", "S0501", "S0502", "S0505", "S0506", "S0078"],
            [],
            "app profiles per-app per app rule rules exe game games program application pause automatic scene"),
        new(
            "deep_gpu",
            "Deep GPU telemetry",
            "NVIDIA clocks, load, VRAM and power",
            "system",
            "",
            "SetupDeepGpuRow",
            ["S0507", "S0508", "S0509"],
            [],
            "gpu dgpu nvidia nvml telemetry clocks load vram power watts driver sleep d3 sensor"),
        new(
            "deep_cpu",
            "Deep CPU telemetry",
            "Effective clock and PawnIO package power",
            "system",
            "",
            "SetupDeepCpuRow",
            ["S0507", "S0510", "S0511"],
            [],
            "cpu processor telemetry effective clock package power pawnio driver msr watts sensor"),
        new(
            "tray_history",
            "Tray telemetry history",
            "Keep 15 min of graph history while closed",
            "system",
            "",
            "SetupTrayHistoryRow",
            ["S0507", "S0672", "S0673"],
            [],
            "tray telemetry history graph chart 15 min 15m background closed recording thermal"),
        new(
            "run_on_startup",
            "Run on startup",
            "Start Nitrous in the tray at sign-in",
            "system",
            "",
            "SetupStartupCard",
            ["S0090", "S0512", "S0513"],
            [],
            "startup autostart auto start boot login logon sign-in sign in launch tray windows"),
        new(
            "boot_logo",
            "Boot logo",
            "Custom splash picture at power-on",
            "system",
            "",
            "BootLogoCard",
            ["S0514", "S0515", "S0516", "S0517"],
            [],
            "boot logo splash screen picture image jpg gif efi esp bios power-on acer logo custom"),
        new(
            "acer_services",
            "Acer services",
            "Disable or restore Acer OEM services",
            "system",
            "",
            "SetupAcerServicesCard",
            ["S0095", "S0518", "S0519", "S0520", "S0521", "S0522"],
            [],
            "acer oem services nitrosense bloat background tasks disable restore telemetry"),
        new(
            "diagnostics",
            "Diagnostics & EC probe",
            "Export zip bundle, EC probe, open logs",
            "system",
            "",
            "SetupDiagnosticsCard",
            ["S0523", "S0524", "S0525", "S0526", "S0527"],
            [],
            "diagnostics ec probe export zip bundle log logs folder debug report bug troubleshoot wmi firmware"),
        new(
            "global_hotkeys",
            "Global hotkeys",
            "Dashboard, Power Mode, Scenes, Fans, Mute, HUD, Sync",
            "keys",
            "",
            "SetupHotkeysCard",
            [
                "S0528", "S0529", "S0110", "S0111", "S0112", "S0113", "S0114", "S0115", "S0530",
                "S0663", "S0664", "S0117", "S0531", "S0119", "S0120", "S0121", "S0122", "S0123",
                "S0124", "S0532", "S0126", "S0127", "S0128", "S0533", "S0130", "S0534", "S0132", "S0535"
            ],
            [],
            "hotkey hotkeys shortcut shortcuts keybind keybinds keybinding bind macro mute mic overlay hud nvidia fan power mode scene next scene screen sync sound sync lighting effect"),
        new(
            "backlight_timeout",
            "Backlight auto-off",
            "Turn off keyboard backlight after inactivity",
            "keys",
            "",
            "SetupBacklightTimeoutRow",
            ["S0775", "S0537", "S0147"],
            [],
            "backlight auto-off auto off autooff timeout sleep inactivity timer keyboard light behavior behaviour 30s 1m 5m"),
        new(
            "win_key_lock",
            "Windows key lock",
            "Prevent Windows key opening Start",
            "keys",
            "",
            "WindowsKeyLockCard",
            ["S0661", "S0662"],
            [],
            "windows key win key winkey super key lock disable start menu gaming"),
        new(
            "sticky_keys",
            "Sticky Keys",
            "Windows accessibility setting",
            "keys",
            "",
            "SetupStickyKeysRow",
            ["S0134", "S0536"],
            [],
            "sticky keys shift accessibility ease of access beep shortcut windows"),
        new(
            "backlight_brightness",
            "Backlight brightness",
            "Sets the keyboard backlight where no lighting controller is reachable.",
            "keys",
            "",
            "SetupFirmwareBrightnessRow",
            ["S0776", "S0538", "S0137", "S0782", "S0783"],
            [],
            "firmware backlight brightness keyboard light level startup brightness apply at startup fn key non-rgb"),
        new(
            "pulse_with_sound",
            "Pulse with sound",
            "Pulses the backlight with the system audio. Uses the five brightness steps; no colour control on this keyboard.",
            "keys",
            "",
            "SetupFirmwareSoundPulseRow",
            ["S0776", "S0138", "S0139", "S0141", "S0142", "S0143", "S0144", "S0145"],
            [],
            "pulse with sound audio sync music keyboard backlight vibe beat peak sensitivity firmware"),
        new(
            "mic_guard",
            "Microphone guard",
            "Pin capture input level & mute per mic",
            "sound",
            "",
            "SetupMicGuardCard",
            ["S0581", "S0777", "S0582", "S0268"],
            [],
            "microphone mic guard audio input capture volume level gain lock pin mute recording voice discord auto adjust"),
        new(
            "theme_mode",
            "Theme mode, preset & accent",
            "Dark/Light/System, presets, colours",
            "theme",
            "look",
            "SetupAppearanceCard",
            ["S0152", "S0155", "S0158", "S0157", "S0051", "S0160", "S0541", "S0156", "S0161"],
            [],
            "appearance theme mode dark light system preset accent color colors colour colours violet palette custom"),
        new(
            "theme_surfaces",
            "Background & sections",
            "Window background and card section surfaces",
            "theme",
            "look",
            "SetupThemeSurfacesRow",
            ["S0162", "S0163", "S0156", "S0161"],
            [],
            "background backgrounds section sections surface surfaces card cards panel panels canvas midnight obsidian slate paper contrast color colour"),
        new(
            "font_corners_lang",
            "Font, corners & language",
            "Typography, radius, °C/°F, 9 languages",
            "theme",
            "look",
            "SetupThemeTypographyGroup",
            ["S0164", "S0170", "S0173", "S0174", "S0175", "S0542", "S0543", "S0544", "S0659", "S0660"],
            [],
            "font typography typeface corners radius rounded soft square temperature unit celsius fahrenheit c f language locale translation english russian german french spanish portuguese turkish ukrainian indonesian"),
        new(
            "show_scrollbars",
            "Show scrollbars",
            "The wheel always scrolls; this only shows the bar.",
            "theme",
            "look",
            "SetupThemeScrollbarsRow",
            ["S0545", "S0546"],
            [],
            "scrollbar scrollbars scroll bar hide show wheel"),
        new(
            "dashboard_mode",
            "Dashboard mode",
            "Switch between Compact and Desktop window",
            "theme",
            "look",
            "SetupDashboardModeRow",
            ["S0780", "S0148", "S0539", "S0540", "S0150", "S0151"],
            [],
            "dashboard mode compact desktop mini card full window switch layout ui interface"),
        new(
            "dashboard_cards",
            "Dashboard cards",
            "Show/hide Temperature, Power, Display, Fans",
            "theme",
            "look",
            "SetupDashboardCardsRow",
            ["S0780", "S0564", "S0012", "S0450", "S0031", "S0471"],
            [],
            "dashboard cards widgets sections panels show hide toggle visibility temperature power display fans home"),
        new(
            "window_scale_opacity",
            "UI scale & window opacity",
            "90–125% scale, 90–100% opacity, reset size",
            "theme",
            "look",
            "SetupWindowCard",
            ["S0547", "S0165", "S0183", "S0550"],
            [],
            "window ui scale scaling zoom dpi 90% 100% 110% 125% opacity transparency translucent alpha reset size dimensions"),
        new(
            "animations",
            "Animations & smooth scrolling",
            "Chart motion, scroll spring, transitions",
            "theme",
            "look",
            "SetupAnimationsCard",
            ["S0678", "S0679", "S0674", "S0675", "S0676", "S0677", "S0680", "S0681", "S0682", "S0683", "S0684", "S0685"],
            [],
            "animation animations motion smooth scroll scrolling spring snappy gentle chart transitions page tab icon hover window fade slide reduced motion"),
        new(
            "hardware_hud",
            "Hardware overlay (HUD) & FPS",
            "Click-through overlay, 18 CPU/GPU/SYS/FPS sensors",
            "theme",
            "hud",
            "HardwareOverlayCard",
            [
                "S0191", "S0552", "S0194", "S0195", "S0196", "S0197", "S0198", "S0199", "S0164",
                "S0200", "S0201", "S0202", "S0554", "S0555", "S0556", "S0557", "S0558", "S0559",
                "S0560", "S0561", "S0211", "S0562", "S0213", "S0488", "S0563", "S0666", "S0667",
                "S0668", "S0669", "S0670", "S0671"
            ],
            [],
            "hud osd overlay fps frame time frametime avg 1% low 0.1% low monitor rtss sensor sensors cpu gpu ram vram battery fan clock load temp temperature thermal alert color colour opacity click-through refresh rate design layout position size pill minimal meters"),
        new(
            "toast_tray",
            "Toast & tray colours",
            "Profile toast design, position, tray icon style",
            "theme",
            "hud",
            "SetupToastTrayCard",
            ["S0216", "S0217", "S0218", "S0223", "S0228", "S0233", "S0234", "S0665", "S0239", "S0596", "S0242"],
            [],
            "toast osd popup notification banner tray icon system tray taskbar temperature temp refresh color colors colour colours duration position design size profile mode reset"),
        new(
            "about",
            "About, licence & privacy",
            "MIT licence, GitHub, Discord, zero telemetry",
            "about",
            "",
            "SetupAboutCard",
            [
                "S0565", "S0566", "S0567", "S0576", "S0577", "S0578", "S0579", "S0580",
                "S0246", "S0249", "S0251", "S0253", "S0255", "S0257", "S0259"
            ],
            [],
            "about version build update mit license licence open source github source code issue bug report releases changelog third-party notices discord community privacy telemetry network offline export")
    ];

    // Localized tab labels (S0049 Power, S0051 System, S0053 Keyboard, S0055 Sound, S0057 Theme, S0059 About).
    internal static string CategoryLabel(string cat) => cat switch
    {
        "power" => Loc.X("S0049"),
        "system" => Loc.X("S0051"),
        "keys" => Loc.X("S0053"),
        "sound" => Loc.X("S0055"),
        "theme" => Loc.X("S0057"),
        "about" => Loc.X("S0059"),
        _ => cat
    };

    internal static string CategoryBreadcrumb(SetupSearchEntry entry)
    {
        var label = CategoryLabel(entry.Category);
        if (entry.Category == "theme")
        {
            var sub = Loc.X(entry.SubTab == "hud" ? "S0779" : "S0778");
            return $"{label} · {sub}";
        }
        return label;
    }

    internal static IReadOnlyList<string> DefaultSuggestionQueries() =>
    [
        Loc.X("S0214"),
        Loc.X("S0163"),
        Loc.X("S0053"),
        "HUD",
        Loc.X("S0512"),
        Loc.T("Microphone guard"),
        Loc.X("S0102"),
        Loc.X("S0164")
    ];

    private sealed record QueryToken(string Raw, string Canonical, string Compact);

    private readonly record struct FieldText(string Folded, string Compact, string[] Words, string[] CanonicalWords);

    private readonly record struct RelatedLabel(string DisplayText, FieldText LocalizedField, FieldText EnglishField);

    private enum MatchKind
    {
        None = 0,
        Fuzzy = 1,
        Compound = 2,
        Substring = 3,
        Prefix = 4,
        ExactWord = 5
    }

    internal static IReadOnlyList<SetupSearchHit> Search(string query, Func<SetupSearchEntry, bool>? isVisible = null)
    {
        var trimmed = (query ?? string.Empty).Trim();
        if (trimmed.Length == 0) return [];

        var phraseFolded = FoldText(trimmed);
        var phraseCompact = CompactAlphanumeric(phraseFolded);
        var tokens = TokenizeQuery(phraseFolded);
        if (tokens.Count == 0) return [];

        var results = new List<(SetupSearchHit Hit, int Order)>();

        for (var i = 0; i < Entries.Length; i++)
        {
            var entry = Entries[i];
            if (isVisible is not null && !isVisible(entry))
                continue;

            var hit = EvaluateEntry(entry, phraseFolded, phraseCompact, tokens);
            if (hit is not null)
                results.Add((hit, i));
        }

        results.Sort((a, b) =>
        {
            var cmp = b.Hit.Score.CompareTo(a.Hit.Score);
            return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
        });

        var hits = new SetupSearchHit[results.Count];
        for (var i = 0; i < results.Count; i++)
            hits[i] = results[i].Hit;
        return hits;
    }

    private static SetupSearchHit? EvaluateEntry(
        SetupSearchEntry entry,
        string phraseFolded,
        string phraseCompact,
        List<QueryToken> tokens)
    {
        var locTitle = Loc.T(entry.Title);
        var locDesc = Loc.T(entry.Desc);
        var locTitleField = BuildField(locTitle);
        var enTitleField = BuildField(entry.Title);
        var locDescField = BuildField(locDesc);
        var enDescField = BuildField(entry.Desc);
        var catField = BuildField(CategoryBreadcrumb(entry) + " " + entry.Category + " " + entry.SubTab);
        var kwField = BuildField(entry.Keywords);

        var relatedLabels = BuildRelatedLabels(entry);

        var score = 0;

        // Phrase-level bonuses on title and description.
        score += ScorePhraseOnTitle(locTitleField, enTitleField, phraseFolded, phraseCompact);
        if (phraseFolded.Length >= 3 &&
            (locDescField.Folded.Contains(phraseFolded, StringComparison.Ordinal) ||
             enDescField.Folded.Contains(phraseFolded, StringComparison.Ordinal)))
        {
            score += 220;
        }

        string? bestDetail = null;
        var bestDetailScore = 0;

        foreach (var token in tokens)
        {
            var tokenMatched = false;

            var titleMatch = BestMatch(MatchToken(locTitleField, token), MatchToken(enTitleField, token));
            if (titleMatch != MatchKind.None)
            {
                tokenMatched = true;
                score += ScoreForKind(titleMatch, 120, 95, 65, 55, 30);
            }

            var bestRelMatch = MatchKind.None;
            for (var r = 0; r < relatedLabels.Count; r++)
            {
                var rel = relatedLabels[r];
                var relMatch = BestMatch(MatchToken(rel.LocalizedField, token), MatchToken(rel.EnglishField, token));
                if (relMatch == MatchKind.None) continue;

                bestRelMatch = BestMatch(bestRelMatch, relMatch);
                var relScore = ScoreForKind(relMatch, 90, 70, 50, 45, 25);

                if (relScore > bestDetailScore &&
                    rel.DisplayText.Length is > 0 and <= MaxDetailLength &&
                    !IsAlreadyInTitleOrDesc(rel.DisplayText, locTitle, locDesc, rel.LocalizedField, token))
                {
                    bestDetailScore = relScore;
                    bestDetail = rel.DisplayText;
                }
            }
            if (bestRelMatch != MatchKind.None)
            {
                tokenMatched = true;
                score += ScoreForKind(bestRelMatch, 90, 70, 50, 45, 25);

                if (tokens.Count == 1 && bestRelMatch == MatchKind.ExactWord)
                {
                    for (var r = 0; r < relatedLabels.Count; r++)
                    {
                        var rel = relatedLabels[r];
                        if (string.Equals(rel.LocalizedField.Folded, token.Raw, StringComparison.Ordinal) ||
                            string.Equals(rel.EnglishField.Folded, token.Raw, StringComparison.Ordinal))
                        {
                            score += 380;
                            break;
                        }
                    }
                }
            }

            var descMatch = BestMatch(MatchToken(locDescField, token), MatchToken(enDescField, token));
            if (descMatch != MatchKind.None)
            {
                tokenMatched = true;
                score += ScoreForKind(descMatch, 70, 55, 40, 35, 18);
            }

            var catMatch = MatchToken(catField, token, allowFuzzy: false);
            if (catMatch != MatchKind.None)
            {
                tokenMatched = true;
                score += ScoreForKind(catMatch, 50, 40, 25, 20, 0);
            }

            var kwMatch = MatchToken(kwField, token);
            if (kwMatch != MatchKind.None)
            {
                tokenMatched = true;
                score += ScoreForKind(kwMatch, 45, 35, 20, 20, 12);
            }

            // AND semantics: every query token must match at least one field.
            if (!tokenMatched)
                return null;
        }

        // If the query phrase itself matches a related label verbatim (multi-word), boost it.
        if (tokens.Count > 1)
        {
            for (var r = 0; r < relatedLabels.Count; r++)
            {
                var rel = relatedLabels[r];
                if (string.Equals(rel.LocalizedField.Folded, phraseFolded, StringComparison.Ordinal) ||
                    string.Equals(rel.EnglishField.Folded, phraseFolded, StringComparison.Ordinal))
                {
                    score += 380;
                    break;
                }
            }
        }

        // Clear detail if the title/desc itself already matched verbatim on the full phrase.
        if (bestDetail is not null &&
            (locTitleField.Folded.Contains(phraseFolded, StringComparison.Ordinal) ||
             locDescField.Folded.Contains(phraseFolded, StringComparison.Ordinal)))
        {
            bestDetail = null;
        }

        return new SetupSearchHit(entry, score, bestDetail);
    }

    private static bool IsAlreadyInTitleOrDesc(
        string displayText,
        string locTitle,
        string locDesc,
        FieldText relLocalized,
        QueryToken token)
    {
        if (locTitle.Contains(displayText, StringComparison.OrdinalIgnoreCase) ||
            locDesc.Contains(displayText, StringComparison.OrdinalIgnoreCase))
            return true;

        var titleFolded = FoldText(locTitle);
        var descFolded = FoldText(locDesc);
        if (titleFolded.Contains(relLocalized.Folded, StringComparison.Ordinal) ||
            descFolded.Contains(relLocalized.Folded, StringComparison.Ordinal))
            return true;

        // Avoid showing a localized detail that didn't match the token unless English matched.
        _ = token;
        return false;
    }

    private static int ScorePhraseOnTitle(FieldText locTitle, FieldText enTitle, string phraseFolded, string phraseCompact)
    {
        var best = Math.Max(
            ScoreSingleTitlePhrase(locTitle, phraseFolded, phraseCompact),
            ScoreSingleTitlePhrase(enTitle, phraseFolded, phraseCompact));
        return best;
    }

    private static int ScoreSingleTitlePhrase(FieldText title, string phraseFolded, string phraseCompact)
    {
        if (string.Equals(title.Folded, phraseFolded, StringComparison.Ordinal))
            return 1000;
        if (title.Folded.StartsWith(phraseFolded, StringComparison.Ordinal))
            return 700;
        var idx = title.Folded.IndexOf(phraseFolded, StringComparison.Ordinal);
        if (idx >= 0)
        {
            var wordBoundary = idx == 0 || !char.IsLetterOrDigit(title.Folded[idx - 1]);
            return wordBoundary ? 500 : 400;
        }
        if (phraseCompact.Length >= 4 && title.Compact.Contains(phraseCompact, StringComparison.Ordinal))
            return 320;
        return 0;
    }

    private static int ScoreForKind(MatchKind kind, int exact, int prefix, int sub, int compound, int fuzzy) => kind switch
    {
        MatchKind.ExactWord => exact,
        MatchKind.Prefix => prefix,
        MatchKind.Substring => sub,
        MatchKind.Compound => compound,
        MatchKind.Fuzzy => fuzzy,
        _ => 0
    };

    private static MatchKind BestMatch(MatchKind a, MatchKind b) => (int)a >= (int)b ? a : b;

    private static List<RelatedLabel> BuildRelatedLabels(SetupSearchEntry entry)
    {
        var list = new List<RelatedLabel>(entry.RelatedXamlKeys.Length + entry.ExtraLocalizedKeys.Length);

        foreach (var id in entry.RelatedXamlKeys)
        {
            if (!XamlKeys.TryGet(id, out var english)) continue;
            var localized = Loc.T(english);
            list.Add(new RelatedLabel(localized, BuildField(localized), BuildField(english)));
        }

        foreach (var english in entry.ExtraLocalizedKeys)
        {
            var localized = Loc.T(english);
            list.Add(new RelatedLabel(localized, BuildField(localized), BuildField(english)));
        }

        return list;
    }

    private static FieldText BuildField(string text)
    {
        var folded = FoldText(text);
        var compact = CompactAlphanumeric(folded);
        var rawParts = folded.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries);
        var words = new string[rawParts.Length];
        var canon = new string[rawParts.Length];
        for (var i = 0; i < rawParts.Length; i++)
        {
            words[i] = rawParts[i];
            canon[i] = CanonicalizeToken(rawParts[i]);
        }
        return new FieldText(folded, compact, words, canon);
    }

    private static List<QueryToken> TokenizeQuery(string phraseFolded)
    {
        var parts = phraseFolded.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries);
        var tokens = new List<QueryToken>(Math.Min(parts.Length, MaxQueryTokens));
        for (var i = 0; i < parts.Length && tokens.Count < MaxQueryTokens; i++)
        {
            var raw = parts[i];
            if (raw.Length == 0) continue;
            var canonical = CanonicalizeToken(raw);
            var compact = CompactAlphanumeric(raw);
            tokens.Add(new QueryToken(raw, canonical, compact));
        }
        return tokens;
    }

    private static MatchKind MatchToken(FieldText field, QueryToken token, bool allowFuzzy = true)
    {
        var best = MatchKind.None;
        var raw = token.Raw;
        var canon = token.Canonical;

        for (var i = 0; i < field.Words.Length; i++)
        {
            var w = field.Words[i];
            var cw = field.CanonicalWords[i];

            if (string.Equals(w, raw, StringComparison.Ordinal) ||
                string.Equals(cw, canon, StringComparison.Ordinal))
            {
                return MatchKind.ExactWord;
            }

            if (w.StartsWith(raw, StringComparison.Ordinal) ||
                cw.StartsWith(canon, StringComparison.Ordinal))
            {
                best = BestMatch(best, MatchKind.Prefix);
                continue;
            }

            if (raw.Length >= 2 &&
                (w.Contains(raw, StringComparison.Ordinal) || cw.Contains(canon, StringComparison.Ordinal)))
            {
                best = BestMatch(best, MatchKind.Substring);
                continue;
            }

            if (allowFuzzy && raw.Length >= 4)
            {
                if (IsFuzzyWordMatch(raw, w) || (canon != raw && IsFuzzyWordMatch(canon, cw)))
                    best = BestMatch(best, MatchKind.Fuzzy);
            }
        }

        if (best == MatchKind.None && token.Compact.Length >= 4 &&
            field.Compact.Contains(token.Compact, StringComparison.Ordinal))
        {
            best = MatchKind.Compound;
        }

        return best;
    }

    private static bool IsFuzzyWordMatch(string query, string word)
    {
        var len = query.Length;
        if (len <= 3) return false;

        var maxDist = len <= 6 ? 1 : 2;
        if (Math.Abs(len - word.Length) > maxDist) return false;

        if (len <= 6)
        {
            if (word.Length == 0) return false;
            var firstMatches = query[0] == word[0];
            var firstTwoTransposed = word.Length >= 2 && query[0] == word[1] && query[1] == word[0];
            if (!firstMatches && !firstTwoTransposed) return false;
        }

        return DamerauLevenshtein(query, word, maxDist) <= maxDist;
    }

    private static int DamerauLevenshtein(string a, string b, int limit)
    {
        var n = a.Length;
        var m = b.Length;
        if (Math.Abs(n - m) > limit) return limit + 1;

        var prevPrev = new int[m + 1];
        var prev = new int[m + 1];
        var curr = new int[m + 1];

        for (var j = 0; j <= m; j++)
            prev[j] = j;

        for (var i = 1; i <= n; i++)
        {
            curr[0] = i;
            var rowMin = curr[0];

            for (var j = 1; j <= m; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                var val = Math.Min(
                    Math.Min(curr[j - 1] + 1, prev[j] + 1),
                    prev[j - 1] + cost);

                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    val = Math.Min(val, prevPrev[j - 2] + 1);

                curr[j] = val;
                if (val < rowMin) rowMin = val;
            }

            if (rowMin > limit) return limit + 1;

            var tmp = prevPrev;
            prevPrev = prev;
            prev = curr;
            curr = tmp;
        }

        return prev[m];
    }

    internal static string FoldText(string input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;

        var decomposed = input.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        for (var i = 0; i < decomposed.Length; i++)
        {
            var c = decomposed[i];
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    private static string CompactAlphanumeric(string folded)
    {
        var sb = new StringBuilder(folded.Length);
        for (var i = 0; i < folded.Length; i++)
        {
            var c = folded[i];
            if (char.IsLetterOrDigit(c))
                sb.Append(c);
        }
        return sb.ToString();
    }

    private static string CanonicalizeToken(string foldedToken)
    {
        if (SpellingAliases.TryGetValue(foldedToken, out var alias))
            return alias;

        // Light ASCII-only plural stemming so "scrollbars" <-> "scrollbar", "colors" <-> "color", etc.
        var isAsciiLetters = foldedToken.Length >= 4;
        if (isAsciiLetters)
        {
            for (var i = 0; i < foldedToken.Length; i++)
            {
                var c = foldedToken[i];
                if (c is < 'a' or > 'z')
                {
                    isAsciiLetters = false;
                    break;
                }
            }
        }

        if (!isAsciiLetters)
            return foldedToken;

        if (foldedToken.Length >= 5 && foldedToken.EndsWith("ies", StringComparison.Ordinal))
            return foldedToken[..^3] + "y";

        if (foldedToken.EndsWith('s') &&
            !foldedToken.EndsWith("ss", StringComparison.Ordinal) &&
            !foldedToken.EndsWith("us", StringComparison.Ordinal) &&
            !foldedToken.EndsWith("is", StringComparison.Ordinal))
        {
            var stemmed = foldedToken[..^1];
            return SpellingAliases.TryGetValue(stemmed, out var stemmedAlias) ? stemmedAlias : stemmed;
        }

        return foldedToken;
    }

    internal static IReadOnlyList<HighlightSpan> FindHighlightSpans(string text, string query)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrWhiteSpace(query))
            return [];

        var phraseFolded = FoldText(query.Trim());
        if (phraseFolded.Length == 0) return [];

        // Build folded string alongside original start/end index map (safe for FormD combining marks).
        var foldedChars = new StringBuilder(text.Length);
        var origStart = new List<int>(text.Length);
        var origEnd = new List<int>(text.Length);

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            var chunk = ch.ToString().Normalize(NormalizationForm.FormD);
            var added = false;
            for (var j = 0; j < chunk.Length; j++)
            {
                var fc = chunk[j];
                if (CharUnicodeInfo.GetUnicodeCategory(fc) == UnicodeCategory.NonSpacingMark)
                    continue;
                foldedChars.Append(char.ToLowerInvariant(fc));
                origStart.Add(i);
                origEnd.Add(i + 1);
                added = true;
            }
            if (!added && origEnd.Count > 0)
                origEnd[^1] = i + 1;
        }

        var folded = foldedChars.ToString();
        if (folded.Length == 0) return [];

        var rawSpans = new List<HighlightSpan>();

        // 1. Phrase occurrences.
        AddSubstringSpans(folded, phraseFolded, origStart, origEnd, rawSpans);

        // 2. Per-token occurrences (including UK/US and plural canonical forms on whole words).
        var tokens = TokenizeQuery(phraseFolded);
        foreach (var token in tokens)
        {
            AddSubstringSpans(folded, token.Raw, origStart, origEnd, rawSpans);
            AddCanonicalWordSpans(folded, token.Canonical, origStart, origEnd, rawSpans);
        }

        if (rawSpans.Count <= 1) return rawSpans;

        rawSpans.Sort((a, b) =>
        {
            var cmp = a.Start.CompareTo(b.Start);
            return cmp != 0 ? cmp : b.Length.CompareTo(a.Length);
        });

        var merged = new List<HighlightSpan>(rawSpans.Count) { rawSpans[0] };
        for (var i = 1; i < rawSpans.Count; i++)
        {
            var prev = merged[^1];
            var curr = rawSpans[i];
            var prevEnd = prev.Start + prev.Length;
            var currEnd = curr.Start + curr.Length;
            if (curr.Start <= prevEnd)
            {
                if (currEnd > prevEnd)
                    merged[^1] = new HighlightSpan(prev.Start, currEnd - prev.Start);
            }
            else
            {
                merged.Add(curr);
            }
        }

        return merged;
    }

    private static void AddSubstringSpans(
        string folded,
        string needle,
        List<int> origStart,
        List<int> origEnd,
        List<HighlightSpan> spans)
    {
        if (needle.Length == 0) return;
        var pos = 0;
        while (pos <= folded.Length - needle.Length)
        {
            var idx = folded.IndexOf(needle, pos, StringComparison.Ordinal);
            if (idx < 0) break;
            var start = origStart[idx];
            var end = origEnd[idx + needle.Length - 1];
            if (end > start)
                spans.Add(new HighlightSpan(start, end - start));
            pos = idx + needle.Length;
        }
    }

    private static void AddCanonicalWordSpans(
        string folded,
        string canonicalNeedle,
        List<int> origStart,
        List<int> origEnd,
        List<HighlightSpan> spans)
    {
        if (canonicalNeedle.Length < 3) return;
        var i = 0;
        while (i < folded.Length)
        {
            while (i < folded.Length && Array.IndexOf(TokenSeparators, folded[i]) >= 0) i++;
            var wordStart = i;
            while (i < folded.Length && Array.IndexOf(TokenSeparators, folded[i]) < 0) i++;
            if (i <= wordStart) continue;

            var word = folded[wordStart..i];
            var canon = CanonicalizeToken(word);
            if (string.Equals(canon, canonicalNeedle, StringComparison.Ordinal) ||
                canon.StartsWith(canonicalNeedle, StringComparison.Ordinal))
            {
                var matchLen = Math.Min(word.Length, origEnd[i - 1] - origStart[wordStart]);
                if (matchLen > 0)
                    spans.Add(new HighlightSpan(origStart[wordStart], origEnd[i - 1] - origStart[wordStart]));
            }
        }
    }
}
