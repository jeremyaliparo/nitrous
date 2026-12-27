using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using Nitrous.Diagnostics;
using Nitrous.Enums;

namespace Nitrous.Managers;

/// <summary>Where the operating mode is read and set on this machine.</summary>
internal enum PowerModeChannel
{
    /// <summary>The firmware offers no channel Nitrous can use.</summary>
    None,

    /// <summary>The embedded controller's HID interface (2024+ models).</summary>
    EcHid,

    /// <summary>The Acer gaming WMI register, misc setting 0x0B.</summary>
    Wmi,

    /// <summary>
    /// <c>APGeAction</c> function 7, where it is the mode (NL16-71G, PHN16-73). Detected and
    /// reported, but not written: no such machine has been measured, and an unverified firmware
    /// write is worse than a clear "not supported".
    /// </summary>
    ActionFunction7
}

/// <summary>What <c>APGeAction</c> function 7 is on this firmware, from its own answer.</summary>
internal enum AcerActionFunction
{
    Unknown,
    CoolBoost,
    OperatingMode
}

/// <summary>The Acer gaming WMI surface as this firmware presents it.</summary>
internal sealed record AcerWmiSurface(
    bool GamingClassPresent,
    bool ActionClassPresent,
    IReadOnlyList<string> GamingMethods,
    IReadOnlyList<PowerProfile> SupportedProfiles,
    AcerActionFunction ActionFunction,
    bool ModeRegisterUnsupported = false)
{
    public static AcerWmiSurface Empty { get; } = new(
        false, false, Array.Empty<string>(), Array.Empty<PowerProfile>(), AcerActionFunction.Unknown);
}

/// <summary>
/// Everything Nitrous knows about this machine's Acer interfaces, probed once and cached.
///
/// The point is that no model is special-cased in code: the channel is chosen from what the
/// hardware answers, and a model that is not in any table still works as long as it follows the
/// protocol. <see cref="AcerModelProfile"/> exists only for firmware that answers wrongly.
/// </summary>
internal sealed record AcerCapabilities(
    string? Manufacturer,
    string? Model,
    string? BiosVersion,
    AcerSmbios Smbios,
    AcerWmiSurface Wmi,
    EcHidInfo? EcHid,
    AcerModelProfile Profile)
{
    public PowerModeChannel PowerModeChannel =>
        EcHid is { Modes.Count: > 0 } ? PowerModeChannel.EcHid
        : Wmi.SupportedProfiles.Count > 0 ? PowerModeChannel.Wmi
        : Wmi.ActionFunction == AcerActionFunction.OperatingMode ? PowerModeChannel.ActionFunction7
        : PowerModeChannel.None;

    /// <summary>True when Nitrous can actually change the operating mode here.</summary>
    public bool CanSetPowerMode => PowerModeChannel is PowerModeChannel.EcHid or PowerModeChannel.Wmi;

    /// <summary>
    /// The WMI baseline profiles are configuration-only: the firmware's supported-profiles query
    /// answers status 0x1 (unsupported), so Nitrous keeps Quiet/Balanced/Performance as settings
    /// baselines but must not send 0x0B mode writes or claim the hardware mode changed.
    /// </summary>
    public bool PowerModesConfigurationOnly =>
        PowerModeChannel == PowerModeChannel.Wmi && Wmi.ModeRegisterUnsupported;

    /// <summary>
    /// Whether the channel Nitrous would use can select Turbo. This is what the UI shows, so it
    /// has to agree with what <see cref="AcerWmiManager.SetPowerModeAsync"/> will do — the WMI
    /// mask alone disagreed on models whose controller lists the mode but whose register does not.
    /// </summary>
    public bool SupportsTurbo => PowerModeChannel switch
    {
        PowerModeChannel.EcHid => EcHid is { } hid && hid.Modes.Contains(PowerProfile.Turbo),
        PowerModeChannel.Wmi => Wmi.SupportedProfiles.Contains(PowerProfile.Turbo),
        _ => false
    };

    /// <summary>
    /// Whether the channel can select Eco. Eco is the fifth mode on Acer's five-mode controllers
    /// (capability 5) and bit 6 in the WMI supported-profiles mask.
    /// </summary>
    public bool SupportsEco => PowerModeChannel switch
    {
        PowerModeChannel.EcHid => EcHid is { } hid && hid.Modes.Contains(PowerProfile.Eco),
        PowerModeChannel.Wmi => Wmi.SupportedProfiles.Contains(PowerProfile.Eco),
        _ => false
    };

    /// <summary>
    /// A Predator with the EC HID interface and its per-mode GPU overclock profiles: Acer hands its
    /// modes to Quick Access, whose battery rule is Quiet/Balanced only. Nitro models keep the
    /// NitroSense rules even where the controller answers the same statuses.
    /// </summary>
    public bool IsPredator =>
        Model?.Contains("Predator", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// 2024+ Predators whose EC HID sets the mode and carries per-mode GPU overclock profiles.
    /// </summary>
    public bool EmbeddedControllerRules =>
        IsPredator && PowerModeChannel == PowerModeChannel.EcHid &&
        EcHid is { Modes.Count: > 0, OverclockProfiles: > 0 };

    /// <summary>
    /// The Predator controller holds the mode list back on AC: its own mode limit, or a USB-C
    /// adapter it does not call strong enough. Then only Quiet and Balanced. Nitro models do not
    /// use this rule (their firmware answers the same statuses without meaning them as a limit).
    /// </summary>
    public bool IsPowerLimitedOnAc =>
        EmbeddedControllerRules && EcHid is { } ec &&
        (ec.ModeLimit is > 0 ||
         (ec.Adapter is { } adapter && (adapter & 1) == 0 && ec.UsbCAdapter is { } usbC && usbC != 1));

    /// <summary>The supported modes the current power source allows, mirroring Acer's rules.</summary>
    public IReadOnlyList<PowerProfile> AllowedModes(bool isOnline)
    {
        IReadOnlyList<PowerProfile> supported = PowerModeChannel switch
        {
            PowerModeChannel.EcHid => EcHid?.Modes ?? Array.Empty<PowerProfile>(),
            PowerModeChannel.Wmi => Wmi.SupportedProfiles,
            _ => Array.Empty<PowerProfile>()
        };

        if (!isOnline)
        {
            return EmbeddedControllerRules
                ? supported.Where(p => p is PowerProfile.Quiet or PowerProfile.Balanced).ToArray()
                : supported.Where(p => p is PowerProfile.Eco or PowerProfile.Quiet or PowerProfile.Balanced).ToArray();
        }

        // NitroSense's own UI says Eco is battery-only ("Can be used when running on battery only"),
        // so it is not offered on AC even where the firmware lists it.
        var ac = supported.Where(p => p != PowerProfile.Eco).ToArray();
        return IsPowerLimitedOnAc
            ? ac.Where(p => p is PowerProfile.Quiet or PowerProfile.Balanced).ToArray()
            : ac;
    }

    public string Describe() =>
        $"model {Model ?? "unknown"} ({BiosVersion ?? "unknown BIOS"}); " +
        $"channel {PowerModeChannel}; " +
        $"ec hid {(EcHid is null ? "absent" : $"{EcHid.Version ?? "?"} modes [{string.Join(", ", EcHid.Modes)}]")}; " +
        (EcHid is { } ec
            ? $"ec power boost {ec.BatteryBoost?.ToString() ?? "?"} adapter {ec.Adapter?.ToString() ?? "?"} " +
              $"oc {ec.OverclockProfiles?.ToString() ?? "?"} limit {ec.ModeLimit?.ToString() ?? "?"} " +
              $"usbC {ec.UsbCAdapter?.ToString() ?? "?"}; "
            : "") +
        (PowerModesConfigurationOnly ? "power modes configuration-only; " : "") +
        $"wmi modes [{string.Join(", ", Wmi.SupportedProfiles)}]; " +
        $"apge action {Wmi.ActionFunction}; " +
        Smbios.Describe();
}

/// <summary>
/// Probes <see cref="AcerCapabilities"/> once and hands out the cached copy. Call
/// <see cref="Invalidate"/> when a device operation fails, so the next use re-reads the machine
/// instead of trusting a snapshot that may have gone stale across a resume or a BIOS update.
/// </summary>
internal static class AcerCapabilitiesProvider
{
    private static readonly object Gate = new();
    private static AcerCapabilities? _cached;
    private static volatile int _adapterStatus = -1;

    /// <summary>
    /// The EC's adapter status from the last probe, or null before one has run. Read without the
    /// lock and without probing, so a 2 s telemetry tick cannot block on a probe.
    /// </summary>
#if SANDBOX
    public static int? CachedAdapterStatus => HardwareSandbox.Active
        ? (HardwareSandbox.Laptop.EcHid?.Adapter is { } adapter ? (int)adapter : null)
        : _adapterStatus < 0 ? null : _adapterStatus;
#else
    public static int? CachedAdapterStatus => _adapterStatus < 0 ? null : _adapterStatus;
#endif

    public static AcerCapabilities Current
    {
        get
        {
            #if SANDBOX
            if (HardwareSandbox.Active) return HardwareSandbox.Laptop.Capabilities;
            #endif
            lock (Gate)
            {
                return _cached ??= Probe();
            }
        }
    }

    public static AcerCapabilities Refresh()
    {
        #if SANDBOX
        if (HardwareSandbox.Active) return HardwareSandbox.Laptop.Capabilities;
        #endif
        lock (Gate)
        {
            _cached = Probe();
            return _cached;
        }
    }

    public static void Invalidate()
    {
#if SANDBOX
        if (HardwareSandbox.Active) return;
#endif
        lock (Gate) _cached = null;
    }

    private static AcerCapabilities Probe()
    {
        var (manufacturer, model, bios) = ReadIdentity();
        var smbios = AcerSmbios.Read();
        var wmi = ProbeWmi();
        var ecHid = ProbeEcHid();

        var capabilities = new AcerCapabilities(
            manufacturer, model, bios, smbios, wmi, ecHid, AcerModelProfile.For(model));

        _adapterStatus = capabilities.EcHid?.Adapter ?? -1;

        Logger.Info($"Capabilities: {capabilities.Describe()}");

        if (capabilities.PowerModeChannel == PowerModeChannel.ActionFunction7)
        {
            Logger.Warn(
                "Capabilities: the operating mode is on APGeAction function 7 here. That path is " +
                "detected but not written yet, so power modes are read-only on this model.");
        }

        return capabilities;
    }

    private static (string? Manufacturer, string? Model, string? Bios) ReadIdentity()
    {
        string? manufacturer = null, model = null, bios = null;

        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Manufacturer, Model FROM Win32_ComputerSystem");
            using var results = searcher.Get();
            foreach (ManagementObject row in results)
            {
                using (row)
                {
                    manufacturer = row["Manufacturer"]?.ToString();
                    model = row["Model"]?.ToString();
                }

                break;
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("Capabilities: could not read the machine model.", ex);
        }

        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT SMBIOSBIOSVersion FROM Win32_BIOS");
            using var results = searcher.Get();
            foreach (ManagementObject row in results)
            {
                using (row)
                {
                    bios = row["SMBIOSBIOSVersion"]?.ToString();
                }

                break;
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("Capabilities: could not read the BIOS version.", ex);
        }

        return (manufacturer, model, bios);
    }

    private static AcerWmiSurface ProbeWmi()
    {
        var gamingPresent = false;
        var actionPresent = false;
        var methods = new List<string>();
        var profiles = new List<PowerProfile>();
        var action = AcerActionFunction.Unknown;
        var modeRegisterUnsupported = false;

        try
        {
            using var gamingClass = new ManagementClass(
                AcerWmiProtocol.WmiNamespace, AcerWmiProtocol.GamingClass, null);
            gamingPresent = true;
            methods.AddRange(gamingClass.Methods.Cast<MethodData>().Select(m => m.Name));
        }
        catch
        {
            gamingPresent = false;
        }

        if (gamingPresent)
        {
            var (listed, supportedRaw) = ReadSupportedProfiles();
            var hasModeGetSetMethods =
                methods.Contains(AcerWmiProtocol.SetGamingMiscSetting) &&
                methods.Contains(AcerWmiProtocol.GetGamingMiscSetting);
            var resolved = ResolveBaselineProfiles(listed, supportedRaw, hasModeGetSetMethods);
            profiles.AddRange(resolved.Profiles);
            modeRegisterUnsupported = resolved.ConfigurationOnly;

            // Older gaming firmware (AN515-55, gaming interface 2.77) does not implement the
            // supported-profiles query and answers raw 1, so the mask is empty. Acer's own
            // NitroSense then offers Quiet/Balanced/Performance so assume that baseline rather than
            // none; when the reply's status byte is 1 the firmware has no mode register and the
            // baseline is configuration-only.
            if (listed.Count == 0 && profiles.Count > 0)
            {
                Logger.Info(
                    "Capabilities: the firmware does not list operating modes; assuming the Nitro " +
                    "baseline (Quiet/Balanced/Performance).");
                if (modeRegisterUnsupported)
                {
                    Logger.Info(
                        "Capabilities: the firmware answered status 0x1 to the supported-profiles " +
                        "query; modes are configuration baselines only, no WMI mode writes sent.");
                }
            }
        }

        try
        {
            using var actionClass = new ManagementClass(AcerWmiProtocol.WmiNamespace, "APGeAction", null);
            actionPresent = true;
            action = ReadActionFunction();
        }
        catch
        {
            actionPresent = false;
        }

        return new AcerWmiSurface(
            gamingPresent, actionPresent, methods, profiles, action, modeRegisterUnsupported);
    }

    /// <summary>
    /// Pure classifier for the supported-profiles reply: listed modes stay as reported; an empty
    /// bitmap with Get/SetGamingMiscSetting falls back to the Nitro baseline, configuration-only
    /// when the raw reply's low status byte is 1 (unsupported).
    /// </summary>
    internal static (IReadOnlyList<PowerProfile> Profiles, bool ConfigurationOnly) ResolveBaselineProfiles(
        IReadOnlyList<PowerProfile> probed, ulong? supportedProfilesRaw, bool hasModeGetSetMethods)
    {
        if (probed.Count > 0) return (probed, false);
        if (!hasModeGetSetMethods) return (Array.Empty<PowerProfile>(), false);

        var configurationOnly = supportedProfilesRaw is { } raw && (raw & 0xFF) == 0x01;
        return (new[]
        {
            PowerProfile.Quiet, PowerProfile.Balanced, PowerProfile.Performance
        }, configurationOnly);
    }

    private static (IReadOnlyList<PowerProfile> Profiles, ulong? Raw) ReadSupportedProfiles()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                AcerWmiProtocol.WmiNamespace,
                $"SELECT * FROM {AcerWmiProtocol.GamingClass}");

            using var results = searcher.Get();
            foreach (ManagementObject instance in results)
            {
                using (instance)
                {
                    using var inParams = instance.GetMethodParameters(AcerWmiProtocol.GetGamingMiscSetting);
                    inParams["gmInput"] = AcerWmiProtocol.SupportedProfilesSetting;
                    using var outParams = instance.InvokeMethod(
                        AcerWmiProtocol.GetGamingMiscSetting, inParams, null);

                    var raw = outParams?.Properties["gmOutput"]?.Value;
                    if (raw == null) return (Array.Empty<PowerProfile>(), null);

                    var value = Convert.ToUInt64(raw, CultureInfo.InvariantCulture);
                    var mask = (int)((value >> 8) & 0xFF);
                    var listed = Enum.GetValues<PowerProfile>()
                        .Where(profile => (mask & (1 << (int)profile)) != 0)
                        .ToArray();
                    return (listed, value);
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("Capabilities: could not read the supported power profiles.", ex);
        }

        return (Array.Empty<PowerProfile>(), null);
    }

    private static AcerActionFunction ReadActionFunction()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                AcerWmiProtocol.WmiNamespace, "SELECT * FROM APGeAction");

            using var results = searcher.Get();
            foreach (ManagementObject instance in results)
            {
                using (instance)
                {
                    using var inParams = instance.GetMethodParameters("GetFunction");
                    inParams["uiInput"] = 0x0007u; // sub-function 0: "what is function 7?"
                    using var outParams = instance.InvokeMethod("GetFunction", inParams, null);

                    var raw = outParams?.Properties["uiOutput"]?.Value;
                    if (raw == null) return AcerActionFunction.Unknown;

                    return (byte)((Convert.ToUInt64(raw, CultureInfo.InvariantCulture) >> 16) & 0xFF) switch
                    {
                        1 => AcerActionFunction.CoolBoost,
                        6 => AcerActionFunction.OperatingMode,
                        _ => AcerActionFunction.Unknown
                    };
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("Capabilities: could not read the APGeAction function.", ex);
        }

        return AcerActionFunction.Unknown;
    }

    private static EcHidInfo? ProbeEcHid()
    {
        try
        {
            return AcerEcHid.Probe();
        }
        catch (Exception ex)
        {
            Logger.Warn("Capabilities: could not probe the EC HID interface.", ex);
            return null;
        }
    }
}
