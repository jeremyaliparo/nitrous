using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Threading;
using System.Threading.Tasks;
using Nitrous.Diagnostics;
using Nitrous.Enums;
using Nitrous.Helpers;

namespace Nitrous.Managers;

/// <summary>Power-off USB charging: on or off, and the battery level it stops at (null: none).</summary>
public readonly record struct UsbChargingState(bool On, int? Floor);

public static class AcerWmiManager
{
    private static readonly object Gate = new();
    internal const string WmiMutexName = @"Local\NitrousAcerWmi";
    private static readonly TimeSpan WmiLockTimeout = TimeSpan.FromSeconds(3);
    private static readonly Mutex? CrossProcessGate = OpenWmiMutex();
    [ThreadStatic] private static int _crossProcessLockDepth;
    private static long _lastWmiLockTimeoutLogTick;

    // A cached WMI instance avoids creating a searcher + collection for every sensor read
    // (the old code did that up to six times every two seconds, in two processes).
    private static ManagementObjectSearcher? _gamingSearcher;
    private static ManagementObjectCollection? _gamingCollection;
    private static ManagementObject? _gaming;

    private static ManagementObjectSearcher? _batterySearcher;
    private static ManagementObjectCollection? _batteryCollection;
    private static ManagementObject? _battery;

    private static ManagementObjectSearcher? _actionSearcher;
    private static ManagementObjectCollection? _actionCollection;
    private static ManagementObject? _action;

    private static bool? _hardwareSupported;
    private static bool _telemetryFailureLogged;
    private static bool _cpuTempFailureLogged;
    private static bool _gpuTempFailureLogged;
    private static bool _batteryFailureLogged;

    private static Mutex? OpenWmiMutex()
    {
        try
        {
            return new Mutex(false, WmiMutexName);
        }
        catch (UnauthorizedAccessException)
        {
            try
            {
                return Mutex.TryOpenExisting(WmiMutexName, out var existing) ? existing : null;
            }
            catch
            {
                return null;
            }
        }
        catch
        {
            return null;
        }
    }

    internal static bool TryWithCrossProcessMutex(Mutex? mutex, TimeSpan timeout, Action action)
    {
        if (mutex is null)
        {
            action();
            return true;
        }

        if (_crossProcessLockDepth > 0)
        {
            _crossProcessLockDepth++;
            try
            {
                action();
            }
            finally
            {
                _crossProcessLockDepth--;
            }
            return true;
        }

        var acquired = false;
        try
        {
            acquired = mutex.WaitOne(timeout);
        }
        catch (AbandonedMutexException)
        {
            // Previous holder exited mid-call; WaitOne still grants ownership on abandonment.
            acquired = true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }

        if (!acquired)
        {
            var now = Environment.TickCount64;
            var prev = Interlocked.Read(ref _lastWmiLockTimeoutLogTick);
            if (prev == 0 || now - prev >= 60_000)
            {
                if (Interlocked.CompareExchange(ref _lastWmiLockTimeoutLogTick, now, prev) == prev)
                    Logger.Warn("WMI: timed out waiting for the cross-process WMI lock; skipping call.");
            }
            return false;
        }

        _crossProcessLockDepth = 1;
        try
        {
            action();
            return true;
        }
        finally
        {
            _crossProcessLockDepth = 0;
            try { mutex.ReleaseMutex(); } catch { }
        }
    }

    private static T TryWithWmiLock<T>(Func<T> action, T fallback)
    {
        lock (Gate)
        {
            var result = fallback;
            return TryWithCrossProcessMutex(CrossProcessGate, WmiLockTimeout, () => { result = action(); })
                ? result
                : fallback;
        }
    }

    private static bool TryWithWmiLock(Action action)
    {
        lock (Gate)
            return TryWithCrossProcessMutex(CrossProcessGate, WmiLockTimeout, action);
    }

    public static bool IsHardwareSupported()
    {
        if (_hardwareSupported is { } cached) return cached;

        return TryWithWmiLock(() =>
        {
            if (_hardwareSupported.HasValue) return _hardwareSupported.Value;

            try
            {
                _hardwareSupported = GetGamingInstanceLocked() != null;
            }
            catch (Exception ex)
            {
                Logger.Warn("WMI: AcerGamingFunction is not available.", ex);
                InvalidateGamingLocked();
                _hardwareSupported = false;
            }

            if (_hardwareSupported == false)
                Logger.Warn("WMI: Acer gaming WMI interface not found (unsupported model, or not elevated).");

            return _hardwareSupported.Value;
        }, fallback: false);
    }

    /// <summary>
    /// Whether Turbo can be selected here. Asked of the capability probe, so it agrees with the
    /// channel the mode write actually uses: the WMI mask alone hid Turbo on models whose
    /// controller lists the mode but whose register does not advertise it.
    /// </summary>
    public static bool IsTurboModeSupported()
    {
        try
        {
            var capabilities = AcerCapabilitiesProvider.Current;
            var supported =
                (capabilities.PowerModeChannel is PowerModeChannel.EcHid or PowerModeChannel.Wmi) &&
                capabilities.SupportsTurbo;

            // An empty WMI mask is more often a read that failed once than a model with no modes,
            // so ask again rather than caching "no Turbo" for the session.
            if (!supported &&
                capabilities.PowerModeChannel == PowerModeChannel.Wmi &&
                capabilities.Wmi.SupportedProfiles.Count == 0)
            {
                supported = AcerCapabilitiesProvider.Refresh().SupportsTurbo;
            }

            return supported;
        }
        catch (Exception ex)
        {
            Logger.Warn("Capabilities: could not determine whether Turbo is supported.", ex);
            AcerCapabilitiesProvider.Invalidate();
            return false;
        }
    }

    /// <summary>
    /// Whether Eco can be selected here, asked of the same channel the write uses. Eco is the fifth
    /// mode on Acer's five-mode controller and bit 6 of the WMI supported-profiles mask.
    /// </summary>
    public static bool IsEcoModeSupported()
    {
        try
        {
            var capabilities = AcerCapabilitiesProvider.Current;
            var supported =
                (capabilities.PowerModeChannel is PowerModeChannel.EcHid or PowerModeChannel.Wmi) &&
                capabilities.SupportsEco;

            if (!supported &&
                capabilities.PowerModeChannel == PowerModeChannel.Wmi &&
                capabilities.Wmi.SupportedProfiles.Count == 0)
            {
                supported = AcerCapabilitiesProvider.Refresh().SupportsEco;
            }

            return supported;
        }
        catch (Exception ex)
        {
            Logger.Warn("Capabilities: could not determine whether Eco is supported.", ex);
            AcerCapabilitiesProvider.Invalidate();
            return false;
        }
    }

    /// <summary>The power modes the UI offers, in Acer's order (Eco first, Turbo last where present).</summary>
    public static IReadOnlyList<PowerProfile> SupportedProfileChoices()
    {
        var choices = new List<PowerProfile>(5);
        if (IsEcoModeSupported()) choices.Add(PowerProfile.Eco);
        choices.Add(PowerProfile.Quiet);
        choices.Add(PowerProfile.Balanced);
        choices.Add(PowerProfile.Performance);
        if (IsTurboModeSupported()) choices.Add(PowerProfile.Turbo);
        return choices;
    }

    /// <summary>
    /// The modes the current power source allows, in Acer's order. On battery that is Eco/Quiet/
    /// Balanced (Quiet/Balanced where the controller's rules apply); on a limited AC supply it is
    /// Quiet/Balanced; otherwise every mode the firmware lists.
    /// </summary>
    public static IReadOnlyList<PowerProfile> AllowedProfileChoices(bool isOnline)
    {
        var allowed = AcerCapabilitiesProvider.Current.AllowedModes(isOnline);
        var order = new[]
        {
            PowerProfile.Eco, PowerProfile.Quiet, PowerProfile.Balanced,
            PowerProfile.Performance, PowerProfile.Turbo
        };
        return order.Where(allowed.Contains).ToArray();
    }

    public static bool IsModeAllowed(PowerProfile profile, bool isOnline) =>
        AllowedProfileChoices(isOnline).Contains(profile);

    /// <summary>The profile to run on this source: an unlisted mode becomes Balanced (or Quiet).</summary>
    public static PowerProfile ClampModeForSource(PowerProfile profile, bool isOnline)
    {
        if (IsModeAllowed(profile, isOnline)) return profile;
        var allowed = AllowedProfileChoices(isOnline);
        return allowed.Contains(PowerProfile.Balanced) ? PowerProfile.Balanced : PowerProfile.Quiet;
    }

    /// <summary>Eco keeps the fans on Auto, as Acer's software does.</summary>
    public static bool FansLockedForMode(PowerProfile profile) =>
        profile == PowerProfile.Eco;

    public static Task<bool> SetPowerModeAsync(PowerProfile profile)
    {
        return Task.Run(() =>
        {
            var capabilities = AcerCapabilitiesProvider.Current;
            if (capabilities.PowerModesConfigurationOnly)
            {
                // Firmware answered status 0x1 to the supported-profiles query: the mode register
                // is not implemented, so the selection is only a Nitrous settings baseline.
                Logger.Info(
                    $"Power mode {profile} selected as a configuration baseline: the firmware has " +
                    "no Acer power-mode register, so no WMI mode write was sent.");
                return true;
            }

            var applied = false;

            if (capabilities.PowerModeChannel == PowerModeChannel.EcHid &&
                capabilities.EcHid is { Modes.Count: > 0 } ecHid &&
                TrySetPowerModeViaEcHid(profile, ecHid))
            {
                applied = true;
            }
            else
            {
                applied = TryWithWmiLock(
                    () => SetPowerModeViaWmiLocked(profile, capabilities.Profile),
                    fallback: false);
            }

            if (!applied)
            {
                if (capabilities.PowerModeChannel == PowerModeChannel.ActionFunction7)
                {
                    Logger.Warn(
                        $"Power mode {profile} was not applied: this model keeps the mode on APGeAction " +
                        "function 7, which Nitrous does not write yet.");
                    return false;
                }

                Logger.Warn($"WMI: failed to set power mode {profile}.");
                return false;
            }

            // A WMI fallback can report success while the EC keeps the previous mode. The EC is the
            // authority, so a readback that disagrees fails the write truthfully.
            if (capabilities.EcHid is { Modes.Count: > 0 })
            {
                var actual = GetEcPowerMode();
                if (actual is { } seen && seen != profile)
                {
                    Logger.Warn($"Power mode {profile} was accepted but the EC reads back {seen}.");
                    return false;
                }
            }

            // Only once the mode is confirmed. This tells nvtopps that a client asked for
            // WhisperMode when the mode is Quiet or Eco, which is what the NVIDIA App reads before
            // it offers its WhisperMode controls. It does not move the power cap: the EC owns that.
            WhisperMode.Apply(profile is PowerProfile.Quiet or PowerProfile.Eco);

            // The firmware lights the keyboard when the mode changes, even when the saved state is
            // off (reported on an ANV16-41, BIOS V1.04), and on models with a controller the
            // acknowledgement flash leaves its colour behind. Controller models re-apply the saved
            // preset to undo that flash once it has settled; brightness-only backlights are left to
            // the Fn keys. Detached: a mode change must not wait two seconds for cosmetics.
            _ = Task.Run(async () =>
            {
                await Task.Delay(2000).ConfigureAwait(false);
                if (!LightingSync.CanReapplySavedPreset) return;
                Logger.Info($"Lighting: re-applying the saved preset after the mode change to {profile}.");
                LightingSync.ReapplySavedPreset();
            });

            // The acknowledgement flash the OEM software plays on a mode change. Cosmetic only, so
            // it is skipped when the mode did not actually move (the view model re-applies a mode
            // on profile clicks and the tray re-applies on AC/DC changes). The last flashed mode is
            // persisted because the dashboard and the tray are separate processes: the dashboard
            // must not skip a flash just because the tray was the one that moved the mode.
            var lastBlinked = SettingsManager.Get("LastBlinkedMode", "");
            if (!string.Equals(lastBlinked, profile.ToString(), StringComparison.OrdinalIgnoreCase) &&
                SettingsManager.Get("KbBlinkOnMode", true))
            {
                SettingsManager.Save("LastBlinkedMode", profile.ToString());

                // Detached: the flash holds its worker for the visible duration, and the caller
                // still has CPU and GPU profile work to do. It is cosmetic, so it must not delay
                // that.
                var flashed = profile;
                _ = Task.Run(() => FlashForMode(flashed));
            }

            return true;
        });
    }

    /// <summary>
    /// CoolBoost is offered only where APGeAction function 7's own marker says that function is
    /// CoolBoost. On firmware where it is the operating mode instead, writing CoolBoost would
    /// change the power mode, so the capability is the gate and an unknown answer means no.
    /// </summary>
    public static bool CoolBoostSupported =>
        AcerCapabilitiesProvider.Current.Wmi.ActionFunction == AcerActionFunction.CoolBoost;

    /// <summary>CoolBoost as the firmware holds it; null when this model does not have it.</summary>
    public static bool? GetCoolBoost()
    {
        if (!CoolBoostSupported) return null;
        if (!TryReadActionFunction(AcerWmiProtocol.CoolBoostRead, out var raw)) return null;

        return ((raw >> 8) & 0xFF) == 1;
    }

    /// <summary>
    /// Turns CoolBoost on or off and confirms what the firmware kept. A write that reports success
    /// but leaves the state unchanged is treated as a refusal, so the UI can revert truthfully.
    /// </summary>
    public static bool SetCoolBoost(bool on)
    {
        if (!CoolBoostSupported) return false;

        if (!TryWriteActionFunction(AcerWmiProtocol.CoolBoostWrite(on)))
        {
            Logger.Warn($"WMI: the CoolBoost write for {(on ? "on" : "off")} failed.");
            return false;
        }

        var now = GetCoolBoost();
        if (now is null) return true;
        if (now == on) return true;

        Logger.Warn($"WMI: CoolBoost accepted the write but still reads {(now == true ? "on" : "off")}.");
        return false;
    }

    private static readonly object FlashGate = new();

    /// <summary>
    /// The controller's own mode-change acknowledgment: it blinks the keyboard and, through the
    /// firmware, brings the power/mode key and the cover logo with it. That is the shape the OEM
    /// software has.
    ///
    /// Its colour comes from a fixed palette selected by the colour bytes, not from the bytes
    /// themselves (see <see cref="ModeColor"/>). With the right values the blink is white, orange,
    /// red, violet and green exactly as NitroSense shows it, including the mode key.
    /// </summary>
    private static void FlashForMode(PowerProfile profile)
    {
        if (!AcerKeyboard.IsAvailable()) return;

        // Keep the software sync off the LEDs while the controller plays the acknowledgement.
        LightingSync.Pause(1500);

        lock (FlashGate)
        {
            try
            {
                if (AcerKeyboard.Blink(ModeColor(profile)))
                    Logger.Info($"Keyboard: mode-change flash for {profile} sent.");
                else
                    Logger.Warn($"Keyboard: the mode-change flash was refused for {profile}.");
            }
            catch (Exception ex)
            {
                Logger.Warn($"Keyboard: the mode-change flash for {profile} failed.", ex);
            }
        }
    }

    /// <summary>
    /// The values the OEM software sends for each mode's flash.
    ///
    /// They are not displayed literally: the controller looks them up in a fixed palette. Verified
    /// on hardware — FF FF FF flashes white, 00 AE C7 orange, 2E 09 C7 red, C7 00 FF violet and
    /// 10 DC 00 green, while a colour that is not an entry (pure red, pure blue, pure green) falls
    /// back to orange. Sending our own colour therefore cannot work; these five can.
    /// </summary>
    private static KeyboardColor ModeColor(PowerProfile profile) => profile switch
    {
        // Eco's palette selector, read from NitroSense's OPMODE profile after switching to Eco on
        // battery: LightingProfile.ini color=0x00DC10 (COLORREF) -> wire RGB 10 DC 00, green.
        PowerProfile.Eco => new KeyboardColor(0x10, 0xDC, 0x00),
        PowerProfile.Quiet => new KeyboardColor(0xFF, 0xFF, 0xFF),
        PowerProfile.Balanced => new KeyboardColor(0x00, 0xAE, 0xC7),
        PowerProfile.Performance => new KeyboardColor(0x2E, 0x09, 0xC7),
        PowerProfile.Turbo => new KeyboardColor(0xC7, 0x00, 0xFF),
        _ => new KeyboardColor(0xFF, 0xFF, 0xFF)
    };

    /// <summary>
    /// The operating mode the EC's HID interface reports, or null when this model has none. Reading
    /// never changes anything and never touches the GPU.
    /// </summary>
    public static PowerProfile? GetEcPowerMode()
    {
        if (AcerCapabilitiesProvider.Current.EcHid is not { Modes.Count: > 0 } info) return null;

        try
        {
            using var hid = AcerEcHid.OpenWith(info.Modes);
            return hid?.ReadMode();
        }
        catch (Exception ex)
        {
            Logger.Warn("EC HID: could not read the power mode.", ex);
            AcerCapabilitiesProvider.Invalidate();
            return null;
        }
    }

    /// <summary>
    /// The keyboard backlight's brightness and auto-off (seconds, 0 = never), or null when this
    /// model has no EC HID interface.
    /// </summary>
    public static (int Brightness, int TimeoutSeconds)? GetKeyboardBacklightTimeout()
    {
        #if SANDBOX
        if (HardwareSandbox.Active) return HardwareSandbox.Laptop.ReadKeyboardTimeout();
        #endif
        try
        {
            using var hid = AcerEcHid.Open();
            return hid?.ReadBacklightTimeout();
        }
        catch (Exception ex)
        {
            Logger.Warn("EC HID: could not read the keyboard backlight timeout.", ex);
            return null;
        }
    }

    /// <summary>
    /// Sets the keyboard backlight auto-off, in seconds (0 = never). The write carries brightness
    /// too, so the controller's current level is read and preserved unless the caller supplies one.
    /// </summary>
    public static bool SetKeyboardBacklightTimeout(int timeoutSeconds, int? brightness = null)
    {
        #if SANDBOX
        if (HardwareSandbox.Active) return HardwareSandbox.Laptop.WriteKeyboardTimeout(timeoutSeconds, brightness);
        #endif
        try
        {
            using var hid = AcerEcHid.Open();
            if (hid == null) return false;

            return brightness is { } level
                ? hid.WriteBacklightTimeout(level, timeoutSeconds)
                : hid.SetBacklightTimeout(timeoutSeconds);
        }
        catch (Exception ex)
        {
            Logger.Warn("EC HID: could not set the keyboard backlight timeout.", ex);
            AcerCapabilitiesProvider.Invalidate();
            return false;
        }
    }

    /// <summary>
    /// Power-off USB charging as the firmware has it; null when this model does not answer
    /// (the APGeAction class is only partly implemented on some BIOSes).
    /// </summary>
    public static UsbChargingState? GetUsbCharging()
    {
        UsbChargingState? parsed = null;
        var ok = TryInvokeAction(
            "GetFunction",
            AcerWmiProtocol.UsbChargingQuery,
            outParams =>
            {
                var raw = outParams?.Properties["uiOutput"]?.Value;
                if (raw == null) return false;

                var value = Convert.ToUInt64(raw);
                var state = (int)((value >> 8) & 0xFF);
                var floor = (int)((value >> 16) & 0xFF);

                // The firmware answers 0x0F or 0x1F for this function. Anything else means it
                // does not implement it, and reading that as "off" would offer a toggle that
                // cannot do anything. A BIOS that answers a constant for every function does
                // exactly this.
                if (state != AcerWmiProtocol.UsbChargingOn &&
                    state != AcerWmiProtocol.UsbChargingOff)
                {
                    Logger.Info($"WMI: USB charging answered 0x{value:X} " +
                                $"(state 0x{state:X2}); treating it as unsupported.");
                    return false;
                }

                parsed = new UsbChargingState(
                    state == AcerWmiProtocol.UsbChargingOn,
                    AcerWmiProtocol.UsbChargingFloors.Contains(floor) ? floor : null);
                return true;
            },
            "WMI: could not read USB charging.");

        return ok ? parsed : null;
    }

    /// <summary>
    /// The keyboard backlight auto-off as the firmware holds it: true when it turns the backlight off
    /// after 30 seconds, false when it never does, null when this model does not answer.
    ///
    /// Acer's agent reads it with <c>GetFunction((hotkey &lt;&lt; 8) | 0x80001)</c> and treats byte 5 as
    /// the timeout in seconds. Verified against an ANV15-41: 0x1E with the switch on, 0 with it off.
    /// </summary>
    public static bool? GetKeyboardAutoOff()
    {
        #if SANDBOX
        if (HardwareSandbox.Active) return HardwareSandbox.Laptop.GetKeyboardAutoOff();
        #endif
        var hotkey = KeyboardAutoOffHotkey();
        if (!TryReadActionFunction((uint)((hotkey << 8) | 0x80001), out var raw))
            return null;

        return ((raw >> 40) & 0xFF) == 0x1E;
    }

    /// <summary>
    /// Enables or disables the 30-second keyboard backlight auto-off. The write carries the brightness
    /// as well, so the level in use is preserved instead of resetting the keyboard to full.
    /// </summary>
    public static bool SetKeyboardAutoOff(bool enabled, int? brightness = null)
    {
        #if SANDBOX
        if (HardwareSandbox.Active) return HardwareSandbox.Laptop.SetKeyboardAutoOff(enabled, brightness);
        #endif
        var hotkey = KeyboardAutoOffHotkey();
        var level = NearestKeyboardBrightness(brightness ?? GetWmiKeyboardBacklight()?.Brightness ?? 100);
        var seconds = enabled ? 30 : 0;

        var value = ((ulong)level << 32) | ((ulong)hotkey << 8) | ((ulong)seconds << 40)
                    | KeyboardAutoOffFlags;

        if (!TryWriteActionFunction(value)) return false;

        return GetKeyboardAutoOff() == enabled;
    }

    /// <summary>The firmware's keyboard brightness steps; 0 is off.</summary>
    /// <summary>What the five-step backlight offers on a machine that has every step.</summary>
    public static readonly int[] DefaultKeyboardBrightnessLevels = [0, 25, 50, 75, 100];

    private static IReadOnlyList<int> _keyboardBrightnessLevels = DefaultKeyboardBrightnessLevels;
    private static bool _keyboardBrightnessLevelsProbed;

    /// <summary>
    /// The steps this keyboard actually keeps. Not every five-step model has five: henry's ANV15-41
    /// takes off, 50 and 100 and refuses 25 and 75, which made the box offer values that silently
    /// did nothing and made sound sync write levels the firmware rejected.
    /// </summary>
#if SANDBOX
    public static IReadOnlyList<int> KeyboardBrightnessLevels =>
        HardwareSandbox.Active ? HardwareSandbox.Laptop.BrightnessLevels : _keyboardBrightnessLevels;
#else
    public static IReadOnlyList<int> KeyboardBrightnessLevels => _keyboardBrightnessLevels;
#endif

    /// <summary>
    /// True when this keyboard keeps fewer than five steps; the Fn key already covers that reduced
    /// set, so Nitrous offers no brightness control there.
    /// </summary>
    public static bool KeyboardBrightnessStepsReduced =>
        KeyboardBrightnessLevels.Count < DefaultKeyboardBrightnessLevels.Length;

    /// <summary>The nearest level the firmware keeps; anything else is discarded or coerced.</summary>
    public static int NearestKeyboardBrightness(int percent) =>
        KeyboardBrightnessLevels.MinBy(level => Math.Abs(level - percent));

    /// <summary>
    /// Reads the levels learned on a previous run. Cheap and write-free, so the tray can call it
    /// before starting the beat effect without touching the backlight.
    /// </summary>
    public static IReadOnlyList<int> LoadKeyboardBrightnessLevels()
    {
        #if SANDBOX
        if (HardwareSandbox.Active) return KeyboardBrightnessLevels;
        #endif
        if (_keyboardBrightnessLevelsProbed) return _keyboardBrightnessLevels;

        // The dashboard runs the sweep and saves the result; the tray only reads it. Carry the
        // "the firmware does not report the level" verdict across processes too, or the tray keeps
        // treating a blind read-back as a refusal.
        BacklightLevelReadbackBlind = SettingsManager.Get("KbBrightnessReadBlind", 0) == 1;

        var saved = SettingsManager.Get("KbBrightnessLevels", "");
        var parsed = saved.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => int.TryParse(part, out var value) ? value : -1)
            .Where(value => value is >= 0 and <= 100)
            .Distinct()
            .OrderBy(value => value)
            .ToArray();

        if (parsed.Length >= 2)
        {
            _keyboardBrightnessLevels = parsed;
            _keyboardBrightnessLevelsProbed = true;
        }

        return _keyboardBrightnessLevels;
    }

    /// <summary>
    /// Writes each candidate step once and keeps the ones the firmware reads back, then restores the
    /// level it started on. One-time sweep: the result is saved, so the backlight only cycles on the
    /// first run after an update. Returns the levels in use; the default list when nothing answers,
    /// so a model where writes are refused keeps offering the full range instead of nothing.
    /// </summary>
    public static IReadOnlyList<int> ProbeKeyboardBrightnessLevels()
    {
        #if SANDBOX
        if (HardwareSandbox.Active) return KeyboardBrightnessLevels;
        #endif
        LoadKeyboardBrightnessLevels();
        if (_keyboardBrightnessLevelsProbed)
            return _keyboardBrightnessLevels;

        var original = GetWmiKeyboardBacklight()?.Brightness;
        var accepted = new List<int>();
        var reported = new List<int>();
        var written = new List<int>();
        var raw = new List<string>();
        var writes = 0;
        var hotkey = KeyboardAutoOffHotkey();
        var readInput = (uint)((hotkey << 8) | 0x80001);

        foreach (var candidate in DefaultKeyboardBrightnessLevels)
        {
            var level = NearestKeyboardBrightness(candidate);
            written.Add(level);

            if (!SetWmiKeyboardBrightness(level, verify: false))
            {
                reported.Add(-1);
                continue;
            }

            writes++;
            if (!TryReadActionFunction(readInput, out var answer))
            {
                reported.Add(-1);
                raw.Add("none");
                continue;
            }

            var seen = (int)((answer >> 32) & 0xFF);
            reported.Add(seen);
            raw.Add($"0x{answer:X16}");
            if (seen == level) accepted.Add(level);
        }

        // A firmware that answers the same level for every write cannot confirm a step: the
        // read-back is blind rather than the steps being refused (gaurav's ANV15-41 answers 0
        // whatever is written). Fall back to the steps the model was measured to keep.
        var tracked = reported.Where(value => value >= 0).Distinct().Count() > 1;
        var blind = writes > 0 && !tracked && accepted.Count < 2;
        BacklightLevelReadbackBlind = blind;
        SettingsManager.Save("KbBrightnessReadBlind", blind ? 1 : 0);

        // A blind read-back is the one case where a working write cannot be confirmed, so record
        // what the firmware actually answered and what was sent. One line per sweep.
        Logger.Info($"Keyboard: brightness sweep wrote [{string.Join(", ", written)}], " +
                    $"read back [{string.Join(", ", reported.Select(value => value < 0 ? "none" : value + "%"))}], " +
                    $"raw [{string.Join(", ", raw)}], hotkey 0x{hotkey:X2}, " +
                    $"timeout {CachedBacklightTimeout()} s, {writes}/{written.Count} writes answered.");

        var levels = accepted;
        if (accepted.Count < 2)
        {
            var known = AcerModelProfile.For(SystemInfoManager.GetSystemModel()).KeyboardBrightnessLevels;
            if (blind && known is { Length: >= 2 })
                levels = [.. known];
            else
                BacklightLevelsUnverified = true;
        }

        // With a blind read-back the original level is unknown, and restoring "0" leaves a lit
        // keyboard dark after a sweep that was only meant to learn its steps.
        if (original is { } restore)
            SetWmiKeyboardBrightness(tracked ? restore : DefaultKeyboardBrightnessLevels[^1], verify: false);

        // One sweep per process even when it finds nothing, so a refused model is not swept again
        // every time the dashboard opens.
        _keyboardBrightnessLevelsProbed = true;

        if (levels.Count >= 2)
        {
            _keyboardBrightnessLevels = levels;
            SettingsManager.Save("KbBrightnessLevels", string.Join(",", levels));
            Logger.Info($"Keyboard: brightness steps are [{string.Join(", ", levels)}]" +
                        (tracked ? "." : " (from the model; the firmware does not report the level)."));
        }

        return _keyboardBrightnessLevels;
    }

    /// <summary>
    /// Whether the last probe found no level the firmware reports back. A write is still accepted, so
    /// this is the only signal that the control may do nothing on this model.
    /// </summary>
    public static bool BacklightLevelsUnverified { get; private set; }

    /// <summary>
    /// Whether the firmware answers the same level whatever is written (gaurav's ANV15-41 answers
    /// 0), so its read-back cannot be trusted as the current level. Set by the step sweep.
    /// </summary>
    public static bool BacklightLevelReadbackBlind { get; private set; }

    /// <summary>Where the backlight brightness can be set on this model.</summary>
    public enum KeyboardBacklightPath
    {
        None,
        EcHid,
        Wmi
    }

    /// <summary>The first path that answers, in the order Nitrous prefers.</summary>
    public static KeyboardBacklightPath GetKeyboardBacklightPath()
    {
        #if SANDBOX
        if (HardwareSandbox.Active) return HardwareSandbox.Laptop.BrightnessPath;
        #endif
        return GetKeyboardBacklightTimeout() is not null ? KeyboardBacklightPath.EcHid
            : GetWmiKeyboardBacklight() is not null ? KeyboardBacklightPath.Wmi
            : KeyboardBacklightPath.None;
    }

    /// <summary>
    /// The brightness and timeout <c>APGeAction</c> keeps (byte 4 and byte 5 of the answer), or null
    /// when this model does not answer. Powers the WMI-only models (ANV15-41 and similar).
    /// </summary>
    public static (int Brightness, int TimeoutSeconds)? GetWmiKeyboardBacklight()
    {
        #if SANDBOX
        if (HardwareSandbox.Active) return HardwareSandbox.Laptop.GetWmiKeyboardBacklight();
        #endif
        var hotkey = KeyboardAutoOffHotkey();
        if (!TryReadActionFunction((uint)((hotkey << 8) | 0x80001), out var raw))
            return null;

        return ((int)((raw >> 32) & 0xFF), (int)((raw >> 40) & 0xFF));
    }

    /// <summary>
    /// Sets the brightness through <c>APGeAction</c>, keeping the timeout it reports, and verifies the
    /// level by reading it back.
    /// </summary>
    public static bool SetWmiKeyboardBrightness(int brightness, bool verify = true)
    {
        var hotkey = KeyboardAutoOffHotkey();
        var level = NearestKeyboardBrightness(brightness);
        var timeout = CachedBacklightTimeout();

        var value = ((ulong)level << 32) | ((ulong)hotkey << 8) | ((ulong)timeout << 40)
                    | KeyboardAutoOffFlags;

        if (!TryWriteActionFunction(value))
        {
            _backlightTimeoutCache = null;
            return false;
        }

        // The read-back is a third ACPI round-trip. Callers driving an animation at several levels
        // per second can skip it; a level the firmware refused is corrected by the next step. A
        // firmware whose read-back never tracks the write (it answers 0 for everything) cannot
        // confirm anything either, so it is skipped rather than reported as a refusal.
        if (!verify || BacklightLevelReadbackBlind) return true;

        var after = GetWmiKeyboardBacklight();
        if (after is { } report && report.Brightness == level) return true;

        // Say which way it failed: a firmware that accepts the write but reports a different level is
        // a different problem from one that refuses the call outright.
        Logger.Warn($"WMI: the backlight was set to {level}% but reads back " +
                    $"{(after is { } seen ? $"{seen.Brightness}%" : "nothing")}.");
        return false;
    }

    /// <summary>
    /// Sets the keyboard brightness on whichever path this model has: the EC HID interface first,
    /// then <c>APGeAction</c>. The level is snapped to what the firmware keeps.
    /// </summary>
    public static bool SetKeyboardBrightness(int brightness, bool verify = true)
    {
        #if SANDBOX
        if (HardwareSandbox.Active) return HardwareSandbox.Laptop.SetKeyboardBrightness(NearestKeyboardBrightness(brightness));
        #endif
        var level = NearestKeyboardBrightness(brightness);

        try
        {
            using var hid = AcerEcHid.Open();
            if (hid != null)
            {
                // The write carries the timeout too, so keep the one the controller reports.
                var timeout = hid.ReadBacklightTimeout()?.TimeoutSeconds ?? 0;
                if (hid.WriteBacklightTimeout(level, timeout)) return true;
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("Keyboard: could not set the brightness over the EC HID.", ex);
            AcerCapabilitiesProvider.Invalidate();
        }

        return SetWmiKeyboardBrightness(level, verify);
    }

    private const ulong KeyboardAutoOffFlags = 0x00080002;

    /// <summary>
    /// The second byte of the command. Acer keeps it in the registry and both machines tested use
    /// 132; the constant is the fallback when the key is absent.
    /// </summary>
    private static int? _autoOffHotkeyCache;

    private static int KeyboardAutoOffHotkey()
    {
        // Read once: sound sync calls this on every brightness step, and opening the registry key
        // per step was pure overhead next to the ACPI work it was feeding.
        if (_autoOffHotkeyCache is { } cached) return cached;

        var hotkey = 132;
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\OEM\AcerAgentService");

            if (key?.GetValue("BK_Hotkey_Number") is int value && value > 0 && value <= 0xFF)
                hotkey = value;
        }
        catch
        {
            // Not fatal: the default is what both machines report.
        }

        _autoOffHotkeyCache = hotkey;
        return hotkey;
    }

    /// <summary>
    /// The timeout the firmware reports, cached for a few seconds. Every brightness write carries it,
    /// so reading it per write doubled the ACPI traffic of the sync effect; a short lifetime keeps a
    /// value changed elsewhere (the OEM tool) from being written back for long.
    /// </summary>
    private static (int Seconds, DateTime ReadAt)? _backlightTimeoutCache;

    private static int CachedBacklightTimeout()
    {
        var now = DateTime.UtcNow;
        if (_backlightTimeoutCache is { } cached && (now - cached.ReadAt).TotalSeconds < 10)
            return cached.Seconds;

        var seconds = GetWmiKeyboardBacklight()?.TimeoutSeconds ?? 0;
        _backlightTimeoutCache = (seconds, now);
        return seconds;
    }

    private static bool TryReadActionFunction(uint input, out ulong value)
    {
        ulong readValue = 0;
        var ok = TryInvokeAction(
            "GetFunction",
            input,
            outParams =>
            {
                LogActionStatus("GetFunction", input, ActionStatus(outParams));

                var raw = outParams?.Properties["uiOutput"]?.Value;
                if (raw == null) return false;

                readValue = Convert.ToUInt64(raw);
                return true;
            },
            $"WMI: GetFunction(0x{input:X}) failed.");

        value = ok ? readValue : 0;
        return ok;
    }

    private static bool TryWriteActionFunction(ulong value)
    {
        return TryInvokeAction(
            "SetFunction",
            value,
            outParams =>
            {
                LogActionStatus("SetFunction", value, ActionStatus(outParams));
                return outParams != null;
            },
            "WMI: SetFunction for the keyboard auto-off failed.");
    }

    private static bool TryInvokeAction(
        string methodName,
        object input,
        Func<ManagementBaseObject?, bool> handleOutput,
        string failureWarning)
    {
        return TryWithWmiLock(() =>
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var instance = GetActionInstanceLocked();
                    if (instance == null) return false;

                    using var inParams = instance.GetMethodParameters(methodName);
                    inParams["uiInput"] = input;
                    using var outParams = instance.InvokeMethod(methodName, inParams, null);
                    return handleOutput(outParams);
                }
                catch (Exception ex)
                {
                    InvalidateActionLocked();
                    if (attempt == 1) Logger.Warn(failureWarning, ex);
                }
            }

            return false;
        }, fallback: false);
    }

    /// <summary>
    /// The method's own return code, or 0 when the provider does not expose one. The indexer
    /// throws <c>ManagementException: Not found</c> for a missing property, which must not be
    /// mistaken for a failed call.
    /// </summary>
    private static uint ActionStatus(ManagementBaseObject? outParams)
    {
        if (outParams is null) return 0;

        try
        {
            foreach (PropertyData property in outParams.Properties)
            {
                if (!string.Equals(property.Name, "ReturnValue", StringComparison.OrdinalIgnoreCase))
                    continue;
                return property.Value is null ? 0u : Convert.ToUInt32(property.Value);
            }
        }
        catch
        {
            // No status to report: the call itself still stands.
        }

        return 0;
    }

    private static readonly HashSet<string> ActionStatusLogged = new(StringComparer.Ordinal);

    /// <summary>Records a non-zero method status once, so a refusal is visible without spam.</summary>
    private static void LogActionStatus(string operation, ulong input, uint status)
    {
        if (status == 0) return;

        lock (ActionStatusLogged)
        {
            if (!ActionStatusLogged.Add($"{operation}:{input:X16}:{status:X8}")) return;
        }

        Logger.Warn($"WMI: {operation}(0x{input:X16}) answered status 0x{status:X8}.");
    }

    /// <summary>Enables or disables power-off USB charging, stopping at the given battery level.</summary>
    public static bool SetUsbCharging(bool on, int floor)
    {
        if (!AcerWmiProtocol.UsbChargingFloors.Contains(floor)) return false;

        return TryInvokeAction(
            "SetFunction",
            AcerWmiProtocol.UsbChargingPayload(on, floor),
            outParams => outParams != null,
            "WMI: could not set USB charging.");
    }

    /// <summary>
    /// LCD overdrive: whether the panel has it, and whether it is on. Null when the firmware does
    /// not answer. Overdrive is a panel property, so 0xFF means this panel does not have it.
    /// </summary>
    public static (bool Supported, bool On)? GetLcdOverdrive()
    {
        return TryWithWmiLock<(bool Supported, bool On)?>(() =>
        {
            if (ReadGamingMethodLocked(AcerWmiProtocol.GetGamingProfile, AcerWmiProtocol.ProfileQuery)
                is not { } raw)
            {
                return null;
            }

            var supported = AcerWmiProtocol.LcdOverdriveSupported(raw);
            return (supported, supported && AcerWmiProtocol.LcdOverdriveOn(raw));
        }, fallback: null);
    }

    /// <summary>Turns LCD overdrive on or off.</summary>
    public static bool SetLcdOverdrive(bool on)
    {
        return TryWithWmiLock(() => InvokeGamingLocked(
            AcerWmiProtocol.SetGamingProfile,
            AcerWmiProtocol.LcdOverdrivePayload(on).ToString()), fallback: false);
    }

    /// <summary>
    /// Windows key lock: whether the firmware supports it, and whether the key is currently locked.
    /// Read-only; null when the firmware does not answer. 0xFF in byte 3 means unsupported, and
    /// Locked is the inverse of the enabled flag.
    /// </summary>
    public static (bool Supported, bool Locked)? GetWindowsKeyLock()
    {
        #if SANDBOX
        if (HardwareSandbox.Active) return null;
        #endif
        return TryWithWmiLock<(bool Supported, bool Locked)?>(() =>
        {
            if (ReadGamingMethodLocked(AcerWmiProtocol.GetGamingProfile, AcerWmiProtocol.ProfileQuery)
                is not { } raw)
            {
                return null;
            }

            var supported = AcerWmiProtocol.WindowsKeySupported(raw);
            return (supported, supported && !AcerWmiProtocol.WindowsKeyEnabled(raw));
        }, fallback: null);
    }

    /// <summary>
    /// Locks or unlocks the Windows key. The payload comes from Acer's own hardware service
    /// (0x2 locked / 0x1000002 enabled), so no Acer service is needed; the caller must read back
    /// with GetWindowsKeyLock to confirm.
    /// </summary>
    public static bool SetWindowsKeyLock(bool locked)
    {
        #if SANDBOX
        if (HardwareSandbox.Active) return false;
        #endif
        return TryWithWmiLock(() => InvokeGamingLocked(
            AcerWmiProtocol.SetGamingProfile,
            AcerWmiProtocol.WindowsKeyPayload(!locked).ToString()), fallback: false);
    }

    /// <summary>Invokes a gaming method that answers a value; used by the profile reads.</summary>
    private static ulong? ReadGamingMethodLocked(string methodName, uint input)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                var instance = GetGamingInstanceLocked();
                if (instance == null) return null;

                using var inParams = instance.GetMethodParameters(methodName);
                inParams["gmInput"] = input;
                using var outParams = instance.InvokeMethod(methodName, inParams, null);

                var raw = outParams?.Properties["gmOutput"]?.Value;
                return raw == null ? null : Convert.ToUInt64(raw);
            }
            catch (Exception ex)
            {
                InvalidateGamingLocked();
                if (attempt == 1) Logger.Warn($"WMI: {methodName} failed.", ex);
            }
        }

        return null;
    }

    private static bool TrySetPowerModeViaEcHid(PowerProfile profile, EcHidInfo info)
    {
        try
        {
            // The mode list came from the capability probe, so opening costs no extra exchanges.
            using var hid = AcerEcHid.OpenWith(info.Modes);
            if (hid == null)
            {
                AcerCapabilitiesProvider.Invalidate();
                return false;
            }

            // Deliberately no WMI mirror write here. AcerQAAgent, which NitroSense drives, sends only
            // the HID Mode report (captured 31 Oct): Mode Set, then Mode Get. The extra
            // SetGamingMiscSetting(0x0B) write makes the controller acknowledge a second time with
            // its own colour, which is why Nitrous flashed one colour for every profile while
            // NitroSense showed the firmware's per-mode colour. The WMI register is informational
            // and reads back stale, exactly as Acer's own software leaves it.
            for (var attempt = 0; attempt < 2; attempt++)
            {
                if (!hid.WriteMode(profile))
                {
                    Logger.Warn($"EC HID: the controller refused power mode {profile}.");
                    AcerCapabilitiesProvider.Invalidate();
                    return false;
                }

                var readBack = hid.ReadMode();
                if (readBack == profile)
                {
                    Logger.Info($"EC HID: power mode set to {profile} (read back {readBack}).");
                    return true;
                }

                Logger.Warn($"EC HID: power mode {profile} read back {readBack?.ToString() ?? "unknown"}; retrying.");
                if (attempt == 0) Thread.Sleep(200);
            }

            AcerCapabilitiesProvider.Invalidate();
            return false;
        }
        catch (Exception ex)
        {
            Logger.Warn("EC HID: power mode write failed.", ex);
            AcerCapabilitiesProvider.Invalidate();
            return false;
        }
    }

    /// <summary>
    /// The WMI fallback for models without the EC HID interface. Some firmware moves the mode
    /// relative to the one in force and only Balanced resets the Intel DTT profile index, so on
    /// those models the target has to go out from Balanced (see <see cref="AcerModelProfile"/>).
    /// A write is only trusted when the firmware's status byte accepts it: an ANV16-41 logs the
    /// call as fine while the mode does not move until something else re-writes it, so a refused
    /// write is retried rather than reported as applied.
    /// </summary>
    private static bool SetPowerModeViaWmiLocked(PowerProfile profile, AcerModelProfile model)
    {
        ulong? refused = null;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (attempt > 0) Thread.Sleep(attempt == 1 ? 400 : 800);

            if (model.RequiresBalancedModeReset && profile != PowerProfile.Balanced)
            {
                var resetStatus = InvokeGamingRawLocked(
                    AcerWmiProtocol.SetGamingMiscSetting,
                    AcerWmiProtocol.PowerModePayload(PowerProfile.Balanced).ToString());
                if (!ModeWriteAccepted(resetStatus))
                {
                    refused = resetStatus;
                    continue;
                }
            }

            var status = InvokeGamingRawLocked(
                AcerWmiProtocol.SetGamingMiscSetting,
                AcerWmiProtocol.PowerModePayload(profile).ToString());
            if (!ModeWriteAccepted(status))
            {
                refused = status;
                continue;
            }

            if (status is { } rawStatus)
            {
                var readBack = InvokeGamingRawLocked(AcerWmiProtocol.GetGamingMiscSetting, AcerWmiProtocol.PowerModeOpcode.ToString());
                Logger.Info($"WMI: power mode {profile} accepted (status 0x{rawStatus:X}); 0x0B reads " + (readBack is { } raw ? $"0x{raw:X}" : "no answer") + ".");
            }

            return true;
        }

        Logger.Warn($"WMI: the firmware refused power mode {profile} after 3 attempts (status 0x{refused:X}).");
        return false;
    }

    // The low byte is the firmware's verdict (0/8 = accepted, no answer = older firmware that
    // reports none); null keeps today's behaviour.
    internal static bool ModeWriteAccepted(ulong? status) => status is not { } raw || (raw & 0xFF) is 0 or 8;

    public static Task<bool> SetFansAsync(FanProfile profile)
    {
        #if SANDBOX
        if (HardwareSandbox.Active)
        {
            HardwareSandbox.Laptop.Writes.Add($"SetFans({profile})");
            return Task.FromResult(true);
        }
        #endif
        return Task.Run(() =>
        {
            return TryWithWmiLock(() =>
            {
                switch (profile)
                {
                    case FanProfile.Auto:
                        return InvokeGamingLocked(AcerWmiProtocol.SetGamingFanBehavior, AcerWmiProtocol.FanBehaviorAuto.ToString());

                    case FanProfile.Max:
                        return InvokeGamingLocked(AcerWmiProtocol.SetGamingFanBehavior, AcerWmiProtocol.FanBehaviorMax.ToString());

                    default:
                        // Legacy Quiet/Medium values act as a fixed custom percentage.
                        var speed = FanSafety.Clamp((int)profile);
                        var behavior = InvokeGamingLocked(AcerWmiProtocol.SetGamingFanBehavior, AcerWmiProtocol.FanBehaviorCustom.ToString());
                        var cpu = InvokeFanSpeedLocked(AcerWmiProtocol.CpuFanDevice, speed);
                        var gpuA = InvokeFanSpeedLocked(AcerWmiProtocol.GpuFanDeviceA, speed);
                        var gpuB = InvokeFanSpeedLocked(AcerWmiProtocol.GpuFanDeviceB, speed);
                        return behavior && cpu && gpuA && gpuB;
                }
            }, fallback: false);
        });
    }

    public static Task<bool> SetCustomFansAsync(int cpuSpeed, int gpuSpeed)
    {
        // Clamp at the hardware boundary as well as in the UI so a stale registry value
        // or curve cannot request 0% or an out-of-range speed.
        cpuSpeed = FanSafety.Clamp(cpuSpeed);
        gpuSpeed = FanSafety.Clamp(gpuSpeed);

        #if SANDBOX
        if (HardwareSandbox.Active)
        {
            HardwareSandbox.Laptop.Writes.Add($"SetCustomFans({cpuSpeed},{gpuSpeed})");
            return Task.FromResult(true);
        }
        #endif

        return Task.Run(() =>
        {
            return TryWithWmiLock(() =>
            {
                var behavior = InvokeGamingLocked(AcerWmiProtocol.SetGamingFanBehavior, AcerWmiProtocol.FanBehaviorCustom.ToString());
                var cpu = InvokeFanSpeedLocked(AcerWmiProtocol.CpuFanDevice, cpuSpeed);
                var gpuA = InvokeFanSpeedLocked(AcerWmiProtocol.GpuFanDeviceA, gpuSpeed);
                var gpuB = InvokeFanSpeedLocked(AcerWmiProtocol.GpuFanDeviceB, gpuSpeed);
                return behavior && cpu && gpuA && gpuB;
            }, fallback: false);
        });
    }

    public static (int CpuTemp, int CpuRpm, int GpuTemp, int GpuRpm) GetSystemTelemetry()
    {
        return TryWithWmiLock(() =>
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var instance = GetGamingInstanceLocked();
                    if (instance == null) return default;

                    var cpuTemp = ReadAcerSensor(instance, AcerWmiProtocol.CpuTemperature, AcerWmiProtocol.ByteMask);
                    var cpuRpm = ReadAcerSensor(instance, AcerWmiProtocol.CpuFanRpm, AcerWmiProtocol.WordMask);
                    var gpuRpm = ReadAcerSensor(instance, AcerWmiProtocol.GpuFanRpm, AcerWmiProtocol.WordMask);

                    var gpuTemp = ReadAcerSensor(instance, AcerWmiProtocol.GpuTemperaturePrimary, AcerWmiProtocol.ByteMask);
                    if (IsMissingGpuTemp(gpuTemp)) gpuTemp = ReadAcerSensor(instance, AcerWmiProtocol.GpuTemperatureFallbackA, AcerWmiProtocol.ByteMask);
                    if (IsMissingGpuTemp(gpuTemp)) gpuTemp = ReadAcerSensor(instance, AcerWmiProtocol.GpuTemperatureFallbackB, AcerWmiProtocol.ByteMask);

                    if (cpuTemp == null && cpuRpm == null && gpuTemp == null && gpuRpm == null)
                        throw new InvalidOperationException("All Acer sensor reads failed.");

                    _telemetryFailureLogged = false;
                    return (cpuTemp ?? 0, cpuRpm ?? 0, gpuTemp ?? 0, gpuRpm ?? 0);
                }
                catch (Exception ex)
                {
                    InvalidateGamingLocked();
                    if (attempt == 0) continue;

                    if (!_telemetryFailureLogged)
                    {
                        Logger.Warn("WMI: telemetry read failed; will retry on the next poll.", ex);
                        _telemetryFailureLogged = true;
                    }
                }
            }

            return default;
        }, fallback: ((int CpuTemp, int CpuRpm, int GpuTemp, int GpuRpm))default);
    }

    /// <summary>Reads only the CPU temperature sensor (1 ACPI call instead of all 5–6).</summary>
    public static int GetCpuTemperature()
    {
        return TryWithWmiLock(() =>
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var instance = GetGamingInstanceLocked();
                    if (instance == null) return 0;

                    var cpuTemp = ReadAcerSensor(instance, AcerWmiProtocol.CpuTemperature, AcerWmiProtocol.ByteMask);
                    if (cpuTemp == null)
                        throw new InvalidOperationException("Acer CPU temperature read failed.");

                    _cpuTempFailureLogged = false;
                    return cpuTemp.Value;
                }
                catch (Exception ex)
                {
                    InvalidateGamingLocked();
                    if (attempt == 0) continue;

                    if (!_cpuTempFailureLogged)
                    {
                        Logger.Warn("WMI: CPU temperature read failed; will retry on the next poll.", ex);
                        _cpuTempFailureLogged = true;
                    }
                }
            }

            return 0;
        }, fallback: 0);
    }

    /// <summary>A GPU temperature read is missing when the sensor returned nothing or zero.</summary>
    internal static bool IsMissingGpuTemp(int? gpuTemp) => gpuTemp is null or 0;

    /// <summary>Reads only the GPU temperature sensor.</summary>
    public static int GetGpuTemperature()
    {
        return TryWithWmiLock(() =>
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var instance = GetGamingInstanceLocked();
                    if (instance == null) return 0;

                    int? gpuTemp = ReadAcerSensor(instance, AcerWmiProtocol.GpuTemperaturePrimary, AcerWmiProtocol.ByteMask);
                    if (IsMissingGpuTemp(gpuTemp))
                        gpuTemp = ReadAcerSensor(instance, AcerWmiProtocol.GpuTemperatureFallbackA, AcerWmiProtocol.ByteMask);
                    if (IsMissingGpuTemp(gpuTemp))
                        gpuTemp = ReadAcerSensor(instance, AcerWmiProtocol.GpuTemperatureFallbackB, AcerWmiProtocol.ByteMask);
                    if (gpuTemp == null)
                        throw new InvalidOperationException("Acer GPU temperature read failed.");

                    _gpuTempFailureLogged = false;
                    return gpuTemp.Value;
                }
                catch (Exception ex)
                {
                    InvalidateGamingLocked();
                    if (attempt == 0) continue;

                    if (!_gpuTempFailureLogged)
                    {
                        Logger.Warn("WMI: GPU temperature read failed; will retry on the next poll.", ex);
                        _gpuTempFailureLogged = true;
                    }
                }
            }

            return 0;
        }, fallback: 0);
    }

    public static Dictionary<string, object?> GetDiagnosticsSnapshot()
    {
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<string>();

        try { result["hardwareSupported"] = IsHardwareSupported(); }
        catch (Exception ex) { errors.Add($"hardwareSupported: {ex.Message}"); }

        try { result["turboSupported"] = IsTurboModeSupported(); }
        catch (Exception ex) { errors.Add($"turboSupported: {ex.Message}"); }

        try
        {
            var telemetry = GetSystemTelemetry();
            result["telemetry"] = new Dictionary<string, object?>
            {
                ["cpuTemperatureC"] = telemetry.CpuTemp,
                ["cpuFanRpm"] = telemetry.CpuRpm,
                ["gpuTemperatureC"] = telemetry.GpuTemp,
                ["gpuFanRpm"] = telemetry.GpuRpm
            };
        }
        catch (Exception ex)
        {
            errors.Add($"telemetry: {ex.Message}");
            Logger.Warn("WMI: diagnostics telemetry read failed.", ex);
        }

        result["gamingClassAvailable"] = false;
        result["batteryClassAvailable"] = false;

        if (!TryWithWmiLock(() =>
        {
            try
            {
                var gaming = GetGamingInstanceLocked();
                result["gamingClassAvailable"] = gaming != null;
                if (gaming != null)
                {
                    result["gamingClassPath"] = gaming.ClassPath?.ToString();
                    result["gamingMethods"] = GetClassMethods(AcerWmiProtocol.GamingClass);
                    result["supportedProfiles"] = ReadSupportedProfilesLocked(gaming);

                    var probes = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    AddSensorProbe(probes, "cpuTemperature", gaming,
                        AcerWmiProtocol.CpuTemperature, AcerWmiProtocol.ByteMask);
                    AddSensorProbe(probes, "cpuFanRpm", gaming,
                        AcerWmiProtocol.CpuFanRpm, AcerWmiProtocol.WordMask);
                    AddSensorProbe(probes, "gpuTemperaturePrimary", gaming,
                        AcerWmiProtocol.GpuTemperaturePrimary, AcerWmiProtocol.ByteMask);
                    AddSensorProbe(probes, "gpuTemperatureFallbackA", gaming,
                        AcerWmiProtocol.GpuTemperatureFallbackA, AcerWmiProtocol.ByteMask);
                    AddSensorProbe(probes, "gpuTemperatureFallbackB", gaming,
                        AcerWmiProtocol.GpuTemperatureFallbackB, AcerWmiProtocol.ByteMask);
                    AddSensorProbe(probes, "gpuFanRpm", gaming,
                        AcerWmiProtocol.GpuFanRpm, AcerWmiProtocol.WordMask);
                    result["sensorProbes"] = probes;
                }
            }
            catch (Exception ex)
            {
                errors.Add($"gamingClass: {ex.Message}");
                Logger.Warn("WMI: diagnostics gaming-class probe failed.", ex);
            }

            try
            {
                var battery = GetBatteryInstanceLocked();
                result["batteryClassAvailable"] = battery != null;
                if (battery != null)
                {
                    result["batteryClassPath"] = battery.ClassPath?.ToString();
                    result["batteryMethods"] = GetClassMethods(AcerWmiProtocol.BatteryClass);
                }
            }
            catch (Exception ex)
            {
                errors.Add($"batteryClass: {ex.Message}");
                Logger.Warn("WMI: diagnostics battery-class probe failed.", ex);
            }
        }))
        {
            errors.Add("wmiLock: timed out waiting for the cross-process WMI lock.");
        }

        result["errors"] = errors;
        return result;
    }

    private static Dictionary<string, object?>? ReadSupportedProfilesLocked(ManagementObject instance)
    {
        try
        {
            using var inParams = instance.GetMethodParameters(AcerWmiProtocol.GetGamingMiscSetting);
            inParams["gmInput"] = AcerWmiProtocol.SupportedProfilesSetting;

            using var outParams = instance.InvokeMethod(AcerWmiProtocol.GetGamingMiscSetting, inParams, null);
            var rawValue = outParams?.Properties["gmOutput"]?.Value ?? outParams?.Properties["outValue"]?.Value;
            if (rawValue == null) return null;

            var raw = Convert.ToUInt64(rawValue);
            var bitmap = (int)((raw >> 8) & 0xFF);
            return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["raw"] = raw,
                ["bitmap"] = bitmap,
                ["turboBit"] = AcerWmiProtocol.TurboProfileBit,
                ["turboSupported"] = (bitmap & (1 << AcerWmiProtocol.TurboProfileBit)) != 0
            };
        }
        catch (Exception ex)
        {
            Logger.Warn("WMI: diagnostics supported-profile query failed.", ex);
            return null;
        }
    }

    private static void AddSensorProbe(
        Dictionary<string, object?> probes,
        string name,
        ManagementObject instance,
        uint address,
        ulong bitmask)
    {
        probes[$"{name}Value"] = ReadAcerSensor(instance, address, bitmask);
        probes[$"{name}Address"] = $"0x{address:X4}";
    }

    private static string[] GetClassMethods(string className)
    {
        try
        {
            using var managementClass = new ManagementClass(
                AcerWmiProtocol.WmiNamespace, className, null);
            return managementClass.Methods
                .Cast<MethodData>()
                .Select(method => method.Name)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex)
        {
            Logger.Warn($"WMI: could not enumerate methods for {className}.", ex);
            return Array.Empty<string>();
        }
    }

    private static int? ReadAcerSensor(ManagementObject instance, uint address, ulong bitmask)
    {
        try
        {
            using var inParams = instance.GetMethodParameters(AcerWmiProtocol.GetGamingSysInfo);
            inParams["gmInput"] = address; // UInt32

            using var outParams = instance.InvokeMethod(AcerWmiProtocol.GetGamingSysInfo, inParams, null);
            var rawValue = outParams?.Properties["gmOutput"]?.Value ?? outParams?.Properties["outValue"]?.Value;
            if (rawValue == null) return null;

            return (int)((Convert.ToUInt64(rawValue) >> 8) & bitmask);
        }
        catch
        {
            // One sensor failing (e.g. a sleeping dGPU) must not discard the others.
            return null;
        }
    }

    public static Task<bool> SetChargeLimitAsync(bool enable)
    {
        return Task.Run(() =>
        {
            return TryWithWmiLock(() =>
            {
                try
                {
                    var instance = GetBatteryInstanceLocked();
                    if (instance == null)
                    {
                        if (!_batteryFailureLogged)
                        {
                            Logger.Warn("WMI: BatteryControl is not available; charge limit was not applied.");
                            _batteryFailureLogged = true;
                        }
                        return false;
                    }

                    using var inParams = instance.GetMethodParameters(AcerWmiProtocol.SetBatteryHealthControl);
                    inParams["uBatteryNo"] = AcerWmiProtocol.BatteryNumber;
                    inParams["uFunctionMask"] = AcerWmiProtocol.BatteryFunctionMask;
                    inParams["uFunctionStatus"] = (byte)(enable ? 1 : 0);
                    inParams["uReservedIn"] = new byte[] { 0, 0, 0, 0, 0 };

                    using var outParams = instance.InvokeMethod(AcerWmiProtocol.SetBatteryHealthControl, inParams, null);
                    var rawStatus = outParams?.Properties["uReturn"]?.Value;
                    var status = rawStatus == null ? 0 : Convert.ToUInt16(rawStatus);
                    Logger.Info($"Battery charge limit: {(enable ? "80%" : "full")} requested" +
                                (status == 0 ? "." : $"; the EC answered {status}."));
                    return true;
                }
                catch (Exception ex)
                {
                    Logger.Warn("WMI: failed to set the battery charge limit.", ex);
                    InvalidateBatteryLocked();
                    return false;
                }
            }, fallback: false);
        });
    }

    /// <summary>
    /// Whether the first battery can calibrate and whether it is doing so now, or null when the
    /// model does not answer. The function list carries one bit per feature: bit 0 is the 80 %
    /// charge limit and bit 1 is calibration. Calibration itself runs in the embedded controller:
    /// enabling it drains the pack to empty and charges it back to full, which relearns capacity.
    /// </summary>
    public static (bool Supported, bool Active)? GetBatteryCalibration()
    {
        return TryWithWmiLock<(bool Supported, bool Active)?>(() =>
        {
            try
            {
                var instance = GetBatteryInstanceLocked();
                if (instance == null) return null;

                using var inParams = instance.GetMethodParameters(
                    AcerWmiProtocol.GetBatteryHealthControlStatus);
                inParams["uBatteryNo"] = AcerWmiProtocol.BatteryNumber;
                inParams["uFunctionQuery"] = (byte)1;
                inParams["uReserved"] = new byte[] { 0, 0 };

                using var outParams = instance.InvokeMethod(
                    AcerWmiProtocol.GetBatteryHealthControlStatus, inParams, null);

                var list = outParams?.Properties["uFunctionList"]?.Value;
                if (list == null) return null;

                var statuses = outParams?.Properties["uFunctionStatus"]?.Value as byte[];
                var supported = (Convert.ToByte(list) & AcerWmiProtocol.BatteryCalibrationMask) != 0;
                var active = statuses is { Length: > 1 } && statuses[1] > 0;
                return (supported, active);
            }
            catch (Exception ex)
            {
                Logger.Warn("WMI: could not read the battery calibration state.", ex);
                InvalidateBatteryLocked();
                return null;
            }
        }, fallback: null);
    }

    /// <summary>Starts or stops the controller's own calibration. The write is the same call as the
    /// charge limit, with the calibration bit instead of the health bit.</summary>
    public static Task<bool> SetBatteryCalibrationAsync(bool enable)
    {
        return Task.Run(() =>
        {
            return TryWithWmiLock(() =>
            {
                try
                {
                    var instance = GetBatteryInstanceLocked();
                    if (instance == null)
                    {
                        if (!_batteryFailureLogged)
                        {
                            Logger.Warn("WMI: BatteryControl is not available; calibration was not applied.");
                            _batteryFailureLogged = true;
                        }
                        return false;
                    }

                    using var inParams = instance.GetMethodParameters(AcerWmiProtocol.SetBatteryHealthControl);
                    inParams["uBatteryNo"] = AcerWmiProtocol.BatteryNumber;
                    inParams["uFunctionMask"] = AcerWmiProtocol.BatteryCalibrationMask;
                    inParams["uFunctionStatus"] = (byte)(enable ? 1 : 0);
                    inParams["uReservedIn"] = new byte[] { 0, 0, 0, 0, 0 };

                    using var outParams = instance.InvokeMethod(
                        AcerWmiProtocol.SetBatteryHealthControl, inParams, null);

                    var rawStatus = outParams?.Properties["uReturn"]?.Value;
                    var status = rawStatus == null ? 0 : Convert.ToUInt16(rawStatus);
                    Logger.Info($"Battery calibration: {(enable ? "started" : "stopped")}" +
                                (status == 0 ? "." : $"; the EC answered {status}."));
                    return true;
                }
                catch (Exception ex)
                {
                    Logger.Warn("WMI: failed to change the battery calibration state.", ex);
                    InvalidateBatteryLocked();
                    return false;
                }
            }, fallback: false);
        });
    }
    private static bool InvokeFanSpeedLocked(ulong deviceMask, int percent)
    {
        var payload = AcerWmiProtocol.FanSpeedPayload(deviceMask, percent).ToString();
        if (!InvokeGamingLocked(AcerWmiProtocol.SetGamingFanSpeed, payload))
        {
            Logger.Warn($"WMI: failed to set fan speed for device {deviceMask} to {percent}%.");
            return false;
        }

        return true;
    }

    /// <summary>
    /// Reads the GPU MUX support mask (misc 0x09) and the stored mode (misc 0x02). Read-only: the
    /// switch is a BIOS setting, written only from an explicit user action.
    /// </summary>
    public static Task<(byte Mask, byte Mode)?> ReadGpuMuxAsync() => Task.Run(() =>
    {
        return TryWithWmiLock<(byte Mask, byte Mode)?>(() =>
        {
            var mask = ReadMiscLocked(AcerWmiProtocol.GpuMuxSupportSetting);
            var mode = ReadMiscLocked(AcerWmiProtocol.GpuMuxSetting);
            if (mask is not { } m || mode is not { } c) return null;
            if ((m & 0xFF) != 0 || (c & 0xFF) != 0) return null;

            return ((byte)((m >> 8) & 0xFF), (byte)((c >> 8) & 0xFF));
        }, fallback: null);
    });

    /// <summary>
    /// Stores a GPU mode for the next boot. Status 0 and 8 both mean stored (the ANV16 BIOSes answer 8
    /// for "stored, applies at the next start"); the mode is read back and returned.
    /// </summary>
    public static Task<(bool Ok, byte Status, byte Stored)> SetGpuMuxAsync(byte mode) => Task.Run(() =>
    {
        return TryWithWmiLock(() =>
        {
            var raw = InvokeGamingRawLocked(AcerWmiProtocol.SetGamingMiscSetting,
                AcerWmiProtocol.GpuMuxPayload(mode).ToString());
            if (raw is not { } result) return (false, (byte)0xFF, (byte)0);

            var status = (byte)(result & 0xFF);
            var readBack = ReadMiscLocked(AcerWmiProtocol.GpuMuxSetting);
            var stored = readBack is { } c ? (byte)((c >> 8) & 0xFF) : (byte)0;
            return (status is 0 or 8, status, stored);
        }, fallback: (false, (byte)0xFF, (byte)0));
    });

    private static ulong? ReadMiscLocked(uint setting) =>
        InvokeGamingRawLocked(AcerWmiProtocol.GetGamingMiscSetting, setting.ToString());

    private static ulong? InvokeGamingRawLocked(string methodName, string input)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                var instance = GetGamingInstanceLocked();
                if (instance == null) return null;

                using var inParams = instance.GetMethodParameters(methodName);
                inParams["gmInput"] = input;
                using var outParams = instance.InvokeMethod(methodName, inParams, null);
                var value = outParams?.Properties["gmOutput"]?.Value ?? outParams?.Properties["outValue"]?.Value;
                return value == null ? null : Convert.ToUInt64(value);
            }
            catch (Exception ex)
            {
                InvalidateGamingLocked();
                if (attempt == 1) Logger.Warn($"WMI: {methodName} failed.", ex);
            }
        }

        return null;
    }

    private static bool InvokeGamingLocked(string methodName, string input)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                var instance = GetGamingInstanceLocked();
                if (instance == null) return false;

                using var inParams = instance.GetMethodParameters(methodName);
                inParams["gmInput"] = input;
                using var outParams = instance.InvokeMethod(methodName, inParams, null);
                return outParams != null;
            }
            catch (Exception ex)
            {
                InvalidateGamingLocked();
                if (attempt == 1) Logger.Warn($"WMI: {methodName} failed.", ex);
            }
        }

        return false;
    }

    /// <summary>
    /// A read-only gaming-class call with one unsigned input and a scalar answer, for registers
    /// whose value is the point (a keyboard zone's colour) rather than a status. Null when the
    /// call fails or answers nothing.
    /// </summary>
    internal static ulong? ReadGamingScalar(string methodName, ulong input)
    {
        return TryWithWmiLock<ulong?>(() =>
        {
            try
            {
                var instance = GetGamingInstanceLocked();
                if (instance == null) return null;

                using var inParams = instance.GetMethodParameters(methodName);
                SetSingleInput(inParams, input);
                using var outParams = instance.InvokeMethod(methodName, inParams, null);
                var raw = outParams?.Properties["gmOutput"]?.Value;
                return raw == null ? null : Convert.ToUInt64(raw);
            }
            catch (Exception ex)
            {
                InvalidateGamingLocked();
                Logger.Warn($"WMI: {methodName} could not be read.", ex);
                return null;
            }
        }, fallback: null);
    }

    /// <summary>
    /// A gaming-class write with one unsigned input. The firmware reports its verdict in the low
    /// byte of <c>gmOutput</c> where it answers one, 0 being success; a method that answers nothing
    /// is taken as applied, as the other setters already do.
    /// </summary>
    internal static bool WriteGamingScalar(string methodName, ulong input)
    {
        return TryWithWmiLock(() =>
        {
            try
            {
                var instance = GetGamingInstanceLocked();
                if (instance == null) return false;

                using var inParams = instance.GetMethodParameters(methodName);
                SetSingleInput(inParams, input);
                using var outParams = instance.InvokeMethod(methodName, inParams, null);
                if (outParams == null) return false;

                var raw = outParams.Properties["gmOutput"]?.Value;
                return raw == null || (Convert.ToUInt64(raw) & 0xFF) == 0;
            }
            catch (Exception ex)
            {
                InvalidateGamingLocked();
                Logger.Warn($"WMI: {methodName} failed.", ex);
                return false;
            }
        }, fallback: false);
    }

    /// <summary>
    /// A gaming-class write whose input is a byte array (the 16-byte keyboard record). False when
    /// this firmware declares the input as a number instead, because then the record has nowhere to
    /// go: <see cref="GamingInputIsArray"/> answers that in advance.
    /// </summary>
    internal static bool WriteGamingArray(string methodName, byte[] input)
    {
        return TryWithWmiLock(() =>
        {
            try
            {
                var instance = GetGamingInstanceLocked();
                if (instance == null) return false;

                using var inParams = instance.GetMethodParameters(methodName);
                var parameter = SingleInput(inParams);
                if (parameter == null || !parameter.IsArray) return false;

                inParams[parameter.Name] = input;
                using var outParams = instance.InvokeMethod(methodName, inParams, null);
                if (outParams == null) return false;

                var raw = outParams.Properties["gmOutput"]?.Value;
                return raw == null || raw is byte[] || (Convert.ToUInt64(raw) & 0xFF) == 0;
            }
            catch (Exception ex)
            {
                InvalidateGamingLocked();
                Logger.Warn($"WMI: {methodName} failed.", ex);
                return false;
            }
        }, fallback: false);
    }

    /// <summary>A gaming-class read whose answer is an array, for a method that takes no input.</summary>
    internal static byte[]? ReadGamingArray(string methodName)
    {
        return TryWithWmiLock<byte[]?>(() =>
        {
            try
            {
                var instance = GetGamingInstanceLocked();
                if (instance == null) return null;

                using var inParams = instance.GetMethodParameters(methodName);
                // Newer firmware takes an input here (PredatorSense passes 1); older declares none.
                if (SingleInput(inParams) is { } declared && !declared.IsArray)
                    SetSingleInput(inParams, 1);

                using var outParams = instance.InvokeMethod(methodName, inParams, null);
                return outParams?.Properties["gmOutput"]?.Value as byte[];
            }
            catch (Exception ex)
            {
                InvalidateGamingLocked();
                Logger.Warn($"WMI: {methodName} could not be read.", ex);
                return null;
            }
        }, fallback: null);
    }

    /// <summary>Whether the firmware declares this method's input as an array (it varies by BIOS).</summary>
    internal static bool GamingInputIsArray(string methodName)
    {
        return TryWithWmiLock(() =>
        {
            try
            {
                var instance = GetGamingInstanceLocked();
                if (instance == null) return false;

                using var inParams = instance.GetMethodParameters(methodName);
                return SingleInput(inParams)?.IsArray == true;
            }
            catch (Exception ex)
            {
                InvalidateGamingLocked();
                Logger.Warn($"WMI: {methodName} parameters could not be read.", ex);
                return false;
            }
        }, fallback: false);
    }

    /// <summary>
    /// How the firmware declares a gaming method's input: "UInt64", "UInt8[]", "none" for a method
    /// without one, or why it could not be read. Read-only, for the EC probe.
    /// </summary>
    internal static string GamingInputShape(string methodName)
    {
        return TryWithWmiLock(() =>
        {
            try
            {
                var instance = GetGamingInstanceLocked();
                if (instance == null) return "unavailable";

                using var inParams = instance.GetMethodParameters(methodName);
                if (SingleInput(inParams) is not { } parameter) return "none";
                return parameter.IsArray ? $"{parameter.Type}[]" : parameter.Type.ToString();
            }
            catch (Exception ex)
            {
                InvalidateGamingLocked();
                Logger.Warn($"WMI: {methodName} parameters could not be read.", ex);
                return "unknown";
            }
        }, fallback: "unavailable");
    }

    /// <summary>The method's one input parameter, skipping the return value.</summary>
    private static PropertyData? SingleInput(ManagementBaseObject inParams) =>
        inParams.Properties.Cast<PropertyData>().FirstOrDefault(p => p.Name != "ReturnValue");

    /// <summary>Sets that parameter with the width the firmware declared, not as a string.</summary>
    private static void SetSingleInput(ManagementBaseObject inParams, ulong value)
    {
        if (SingleInput(inParams) is not { } parameter) return;

        inParams[parameter.Name] = parameter.Type switch
        {
            CimType.UInt8 => (byte)value,
            CimType.UInt16 => (ushort)value,
            CimType.UInt32 => (uint)value,
            CimType.SInt32 => (int)value,
            _ => (object)value
        };
    }

    private static ManagementObject? GetGamingInstanceLocked()
    {
        if (_gaming != null) return _gaming;

        _gamingSearcher = new ManagementObjectSearcher(
            AcerWmiProtocol.WmiNamespace,
            $"SELECT * FROM {AcerWmiProtocol.GamingClass}");
        _gamingCollection = _gamingSearcher.Get();

        foreach (ManagementObject instance in _gamingCollection)
        {
            _gaming = instance;
            break;
        }

        if (_gaming == null)
        {
            // No instance: release the empty searcher/collection so the next retry does not
            // overwrite (and leak) them.
            InvalidateGamingLocked();
        }

        return _gaming;
    }

    private static ManagementObject? GetBatteryInstanceLocked()
    {
        if (_battery != null) return _battery;

        _batterySearcher = new ManagementObjectSearcher(
            AcerWmiProtocol.WmiNamespace,
            $"SELECT * FROM {AcerWmiProtocol.BatteryClass}");
        _batteryCollection = _batterySearcher.Get();

        foreach (ManagementObject instance in _batteryCollection)
        {
            _battery = instance;
            break;
        }

        if (_battery == null)
            InvalidateBatteryLocked();

        return _battery;
    }

    private static ManagementObject? GetActionInstanceLocked()
    {
        if (_action != null) return _action;

        _actionSearcher = new ManagementObjectSearcher(
            AcerWmiProtocol.WmiNamespace,
            $"SELECT * FROM {AcerWmiProtocol.ActionClass}");
        _actionCollection = _actionSearcher.Get();

        foreach (ManagementObject instance in _actionCollection)
        {
            _action = instance;
            break;
        }

        if (_action == null)
            InvalidateActionLocked();

        return _action;
    }

    private static void InvalidateGamingLocked()
    {
        try { _gaming?.Dispose(); } catch { }
        try { _gamingCollection?.Dispose(); } catch { }
        try { _gamingSearcher?.Dispose(); } catch { }
        _gaming = null;
        _gamingCollection = null;
        _gamingSearcher = null;
    }

    private static void InvalidateBatteryLocked()
    {
        try { _battery?.Dispose(); } catch { }
        try { _batteryCollection?.Dispose(); } catch { }
        try { _batterySearcher?.Dispose(); } catch { }
        _battery = null;
        _batteryCollection = null;
        _batterySearcher = null;
    }

    private static void InvalidateActionLocked()
    {
        try { _action?.Dispose(); } catch { }
        try { _actionCollection?.Dispose(); } catch { }
        try { _actionSearcher?.Dispose(); } catch { }
        _action = null;
        _actionCollection = null;
        _actionSearcher = null;
    }
}
