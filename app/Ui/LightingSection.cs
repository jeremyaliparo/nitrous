using System;
using System.Collections.Generic;
using System.Linq;
using Nitrous.Diagnostics;
using Nitrous.Enums;
using Nitrous.Localization;
using System.Windows.Threading;
using Nitrous.Managers;

namespace Nitrous.Ui;

/// <summary>
/// The keyboard lighting state the desktop LIGHT page edits: four zone colours, the keyboard effect,
/// brightness and speed, the global preset, the lid logo, and the sync/mode-flash settings the tray
/// worker honours.
///
/// Written for the desktop page; the compact LIGHT page still carries its own implementation because
/// it also hosts the auto-off and Fn-brightness plumbing. The hardware calls here are the same ones
/// it makes, and every write is saved only after the controller accepts it.
/// </summary>
internal sealed class LightingSection
{
    public const int LogoMaxSpeed = 5;

    /// <summary>Debounce for the auto-off re-arm, mirroring the compact dashboard's 600 ms timer.</summary>
    internal const int AutoOffRearmDelayMs = 600;

    /// <summary>True when a lighting write should re-arm the EC auto-off countdown.</summary>
    internal static bool ShouldRearmAutoOff(bool timeoutAvailable, int timeoutSeconds) =>
        timeoutAvailable && timeoutSeconds > 0;

    /// <summary>Five global steps, matched pairs: keyboard 1/3/5/7/9 with the lid 1/2/3/4/5.</summary>
    public static int KeyboardSpeedFor(int step) => Math.Clamp(((step - 1) * 2) + 1, 1, 9);

    /// <summary>Every effect a keyboard can be asked for, Static first. Global offers all of them.</summary>
    public static readonly (string Name, KeyboardEffect Effect)[] AllEffects =
    [
        ("Static", KeyboardEffect.Static),
        ("Breathing", KeyboardEffect.Breathing),
        ("Neon", KeyboardEffect.Neon),
        ("Wave", KeyboardEffect.Wave),
        ("Ripple", KeyboardEffect.Shifting),
        ("Zoom", KeyboardEffect.Zoom),
        ("Snake", KeyboardEffect.Meteor),
        ("Disco", KeyboardEffect.Twinkling)
    ];

    /// <summary>The animated effects only: Static writes zone colours and has its own panel.</summary>
    public static readonly (string Name, KeyboardEffect Effect)[] KeyboardEffects =
        AllEffects.Where(e => e.Effect != KeyboardEffect.Static).ToArray();

    public static readonly (string Name, KeyboardEffect Effect)[] LogoEffects =
    [
        ("Static", KeyboardEffect.Static),
        ("Breathing", KeyboardEffect.Breathing),
        ("Neon", KeyboardEffect.Neon)
    ];

    /// <summary>The display name saved for an effect (Ripple/Snake/Disco, not the enum's Shifting/Meteor/Twinkling).</summary>
    public static string EffectName(KeyboardEffect effect) =>
        AllEffects.FirstOrDefault(e => e.Effect == effect).Name ?? effect.ToString();

    private readonly List<KeyboardColor> _zones = new(4);

    // The auto-off lives on the EC (AcerWmiManager.Get/SetKeyboardBacklightTimeout); a lighting
    // write switches the backlight on but only a write carrying the timeout re-arms its countdown.
    private bool _timeoutAvailable;
    private DispatcherTimer? _rearmTimer;
    private int _pendingRearmBrightness = 100;

    public bool TimeoutAvailable => _timeoutAvailable;

    public bool Available { get; private set; }
    public bool Zoned { get; private set; }
    public bool LogoAvailable { get; private set; }

    public IReadOnlyList<KeyboardColor> Zones => _zones;
    public IReadOnlyList<(string Name, KeyboardEffect Effect)> DynamicEffects { get; private set; } = [];

    /// <summary>Static plus the animated effects this controller accepts: what the Global card offers.</summary>
    public IReadOnlyList<(string Name, KeyboardEffect Effect)> EffectChoices { get; private set; } = [];

    public string Status { get; private set; } = string.Empty;

    public void Load()
    {
        Available = KeyboardLighting.IsAvailable();
        if (!Available)
        {
            Zoned = false;
            LogoAvailable = false;
            Status = Loc.T("This model has no keyboard lighting controller.");
            return;
        }

        // SMBIOS says whether the keyboard is single-colour; a single-colour backlight still lights,
        // so only the zone pickers are withheld.
        Zoned = AcerCapabilitiesProvider.Current.Smbios.KeyboardColor is not 1;

        _zones.Clear();
        for (var index = 0; index < AcerKeyboard.ZoneCount; index++)
        {
            var fallback = index switch
            {
                0 => "#B388FF",
                1 => "#B388FF",
                2 => "#B388FF",
                _ => "#B388FF"
            };

            _zones.Add(KeyboardColor.FromHex(SettingsManager.Get($"KbZone{index + 1}", fallback)));
        }

        DynamicEffects = KeyboardEffects.Where(e => KeyboardLighting.SupportsEffect(e.Effect)).ToArray();
        EffectChoices = AllEffects
            .Where(e => e.Effect == KeyboardEffect.Static || KeyboardLighting.SupportsEffect(e.Effect))
            .ToArray();
        LogoAvailable = KeyboardLighting.HasLidDevice && SettingsManager.Get("KbLogoAvailable", -1) == 1;
        // Mirror compact: a controller that refuses the timeout is remembered, not retried each load.
        _timeoutAvailable = SettingsManager.Get("KbTimeoutRefused", 0) != 1 &&
                            AcerWmiManager.GetKeyboardBacklightTimeout() is not null;
        Status = string.Empty;
    }

    // --- area: keyboard ----------------------------------------------------------------------

    public KeyboardColor Zone(int index) =>
        _zones.Count == 0 ? KeyboardColor.FromHex("#B388FF") : _zones[Math.Clamp(index, 0, _zones.Count - 1)];

    public bool SetZone(int index, KeyboardColor colour, int brightness)
    {
        if (!PersistZone(index, colour)) return false;

        return ApplyZones(brightness);
    }

    /// <summary>Sets every zone to one colour with a single hardware write (not one per zone).</summary>
    public bool SetAllZones(KeyboardColor colour, int brightness)
    {
        if (!Available) return false;
        for (var i = 0; i < _zones.Count; i++)
            if (!PersistZone(i, colour)) return false;

        return ApplyZones(brightness);
    }

    /// <summary>Saves a zone colour without writing hardware, e.g. while sync owns the LEDs.</summary>
    public bool PersistZone(int index, KeyboardColor colour)
    {
        if (!Available || _zones.Count == 0) return false;

        // A single-colour keyboard has one zone: keep all four in step so the preview cannot lie.
        if (!Zoned)
        {
            for (var i = 0; i < _zones.Count; i++) _zones[i] = colour;
            SettingsManager.Save("KbZone1", colour.ToHex());
            SettingsManager.Save("KbZone2", colour.ToHex());
            SettingsManager.Save("KbZone3", colour.ToHex());
            SettingsManager.Save("KbZone4", colour.ToHex());
        }
        else
        {
            _zones[index] = colour;
            SettingsManager.Save($"KbZone{index + 1}", colour.ToHex());
        }

        return true;
    }

    public bool ApplyZones(int brightness)
    {
        if (!Available) return false;

        bool applied;
        try
        {
            applied = KeyboardLighting.SetZoneColors(_zones, brightness);
            Status = applied ? string.Empty : Loc.T("The keyboard refused the change.");
            SettingsManager.Save("KbLightingSource", "Area");
        }
        catch (Exception ex)
        {
            Logger.Warn("Keyboard: the zone colours could not be written.", ex);
            Status = Loc.T("Lighting change failed.");
            applied = false;
        }

        ScheduleAutoOffRearm(brightness);
        return applied;
    }

    public bool ApplyEffect(KeyboardEffect effect, int brightness, int speed)
    {
        if (!Available) return false;

        bool applied;
        try
        {
            applied = KeyboardLighting.SetEffect(effect, brightness, speed, leftwards: false, _zones[0]);
            Status = applied ? string.Empty : Loc.T("The keyboard refused the change.");
            SettingsManager.Save("KbEffect", EffectName(effect));
            SettingsManager.Save("KbLightingSource", "Area");
        }
        catch (Exception ex)
        {
            Logger.Warn("Keyboard: the effect could not be written.", ex);
            Status = Loc.T("Lighting change failed.");
            applied = false;
        }

        ScheduleAutoOffRearm(brightness);
        return applied;
    }

    // --- global ------------------------------------------------------------------------------

    /// <summary>
    /// One effect for the keyboard and the lid. A mode the lid does not implement (Wave, Ripple,
    /// Zoom, Snake, Disco) is left out of the lid write, which is what the OEM software does.
    /// </summary>
    public bool ApplyGlobal(KeyboardEffect effect, KeyboardColor colour, int brightness, int step)
    {
        if (!Available) return false;

        bool appliedAll;
        try
        {
            var keyboardSpeed = KeyboardSpeedFor(step);

            var keyboardApplied = effect == KeyboardEffect.Static
                ? KeyboardLighting.SetZoneColors(
                    Enumerable.Repeat(colour, AcerKeyboard.ZoneCount).ToArray(), brightness)
                : KeyboardLighting.SetEffect(effect, brightness, keyboardSpeed, leftwards: false, colour);

            var logoApplied = true;
            if (LogoAvailable && LogoEffectFor(effect) is { } logoEffect)
            {
                logoApplied = AcerKeyboard.SetEffect(
                    logoEffect, brightness, Math.Clamp(step, 1, LogoMaxSpeed),
                    leftwards: false, colour, AcerKeyboard.LidDevice);
            }

            Status = keyboardApplied && logoApplied ? string.Empty : Loc.T("A device refused the change.");
            SettingsManager.Save("KbGlobal_Effect", EffectName(effect));
            SettingsManager.Save("KbGlobal_Color", colour.ToHex());
            SettingsManager.Save("KbGlobal_Brightness", brightness);
            SettingsManager.Save("KbGlobal_Speed", Math.Clamp(step, 1, LogoMaxSpeed));
            SettingsManager.Save("KbLightingSource", "Global");
            appliedAll = keyboardApplied && logoApplied;
        }
        catch (Exception ex)
        {
            Logger.Warn("Keyboard: the global preset could not be written.", ex);
            Status = Loc.T("Lighting change failed.");
            appliedAll = false;
        }

        ScheduleAutoOffRearm(brightness);
        return appliedAll;
    }

    /// <summary>Static keeps the picker; Breathing and Neon cycle their own palette.</summary>
    public static KeyboardEffect? LogoEffectFor(KeyboardEffect effect) => effect switch
    {
        KeyboardEffect.Static => KeyboardEffect.Static,
        KeyboardEffect.Breathing => KeyboardEffect.Breathing,
        KeyboardEffect.Neon => KeyboardEffect.Neon,
        _ => null
    };

    // --- area: lid ---------------------------------------------------------------------------

    public bool ApplyLogo(KeyboardEffect effect, KeyboardColor colour, int brightness, int speed)
    {
        if (!Available || !LogoAvailable) return false;

        try
        {
            var applied = AcerKeyboard.SetEffect(
                effect, brightness, Math.Clamp(speed, 1, LogoMaxSpeed),
                leftwards: false, colour, AcerKeyboard.LidDevice);

            Status = applied ? string.Empty : Loc.T("The cover logo refused the change.");
            SettingsManager.Save("KbLogo_Effect", EffectName(effect));
            SettingsManager.Save("KbLogo_Color", colour.ToHex());
            SettingsManager.Save("KbLogo_Brightness", brightness);
            SettingsManager.Save("KbLogo_Speed", Math.Clamp(speed, 1, LogoMaxSpeed));
            SettingsManager.Save("KbLightingSource", "Area");
            return applied;
        }
        catch (Exception ex)
        {
            Logger.Warn("Keyboard: the cover-logo change failed.", ex);
            Status = Loc.T("Cover-logo change failed.");
            return false;
        }
    }

    /// <summary>Debounced re-arm of the EC auto-off after a keyboard lighting write (not ApplyLogo).</summary>
    private void ScheduleAutoOffRearm(int brightness)
    {
        if (!_timeoutAvailable) return;
        _pendingRearmBrightness = brightness;
        _rearmTimer ??= CreateRearmTimer();
        _rearmTimer.Stop();
        _rearmTimer.Start();
    }

    private DispatcherTimer CreateRearmTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(AutoOffRearmDelayMs)
        };
        timer.Tick += (_, _) => RearmKeyboardAutoOff();
        return timer;
    }

    private void RearmKeyboardAutoOff()
    {
        _rearmTimer?.Stop();
        var seconds = SettingsManager.Get("KbBacklightTimeout", 0);
        if (!ShouldRearmAutoOff(_timeoutAvailable, seconds)) return;

        try
        {
            if (AcerWmiManager.SetKeyboardBacklightTimeout(seconds, _pendingRearmBrightness))
                Logger.Info($"Keyboard: auto-off re-armed for {seconds}s at {_pendingRearmBrightness}% after a lighting change.");
            else
                Logger.Warn("Keyboard: could not re-arm the auto-off after a lighting change.");
        }
        catch (Exception ex)
        {
            Logger.Warn("Keyboard: could not re-arm the auto-off.", ex);
        }
    }

    // Settings-only saves for while sync owns the LEDs: the tray worker reads these live, so a
    // firmware write here would only be overwritten by the next sync frame.
    public void SaveEffectSettings(KeyboardEffect effect)
    {
        SettingsManager.Save("KbEffect", EffectName(effect));
        SettingsManager.Save("KbLightingSource", "Area");
    }

    public void SaveGlobalSettings(KeyboardEffect effect, KeyboardColor colour, int brightness, int step)
    {
        SettingsManager.Save("KbGlobal_Effect", EffectName(effect));
        SettingsManager.Save("KbGlobal_Color", colour.ToHex());
        SettingsManager.Save("KbGlobal_Brightness", brightness);
        SettingsManager.Save("KbGlobal_Speed", Math.Clamp(step, 1, LogoMaxSpeed));
        SettingsManager.Save("KbLightingSource", "Global");
    }

    public void SaveLogoSettings(KeyboardEffect effect, KeyboardColor colour, int brightness, int speed)
    {
        SettingsManager.Save("KbLogo_Effect", EffectName(effect));
        SettingsManager.Save("KbLogo_Color", colour.ToHex());
        SettingsManager.Save("KbLogo_Brightness", brightness);
        SettingsManager.Save("KbLogo_Speed", Math.Clamp(speed, 1, LogoMaxSpeed));
        SettingsManager.Save("KbLightingSource", "Area");
    }

    // --- sync and flash (settings the tray worker honours) -----------------------------------

    public bool SyncEnabled => SettingsManager.Get("KbSyncEnabled", 0) == 1;

    public string SyncSource => LightingSync.Normalize(
        SettingsManager.Get("KbSyncSource", LightingSync.SourceScreen));

    public bool ScreenPulse => SettingsManager.Get("KbScreenPulse", 0) == 1;

    public int SyncFloor => Math.Clamp(SettingsManager.Get("KbSyncFloor", 0), 0, 10);

    public int SoundSensitivity => Math.Clamp(SettingsManager.Get("KbSoundSensitivity", 4), 1, 10);

    public int Saturation => Math.Clamp(SettingsManager.Get("KbSyncSaturation", 100), 0, 200);

    public void SetScreenPulse(bool on) => SettingsManager.Save("KbScreenPulse", on ? 1 : 0);

    public void SetSyncFloor(int percent) => SettingsManager.Save("KbSyncFloor", Math.Clamp(percent, 0, 10));

    public void SetSensitivity(int value) => SettingsManager.Save("KbSoundSensitivity", Math.Clamp(value, 1, 10));

    public void SetSaturation(int percent) => SettingsManager.Save("KbSyncSaturation", Math.Clamp(percent, 0, 200));

    public bool BlinkOnMode => SettingsManager.Get("KbBlinkOnMode", true);

    public void SetBlinkOnMode(bool on) => SettingsManager.Save("KbBlinkOnMode", on ? 1 : 0);

    private static void Log(string message) => Logger.Info($"Keyboard: {message}");
}
