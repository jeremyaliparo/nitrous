using System;
using System.Collections.Generic;
using System.Linq;
using Nitrous.Enums;

namespace Nitrous.Managers;

/// <summary>A virtual laptop built from a <see cref="LaptopProfile"/> for sandbox testing.</summary>
internal sealed class VirtualLaptop
{
    public VirtualLaptop(LaptopProfile profile)
    {
        Profile = profile;
        Smbios = BuildSmbios(profile.Smbios);
        Wmi = BuildWmi(profile.Wmi);
        EcHid = BuildEcHid(profile.EcHid);
        Capabilities = new AcerCapabilities(
            profile.Manufacturer, profile.Model, profile.Bios, Smbios, Wmi, EcHid,
            AcerModelProfile.For(profile.Model));

        BrightnessPath = Enum.TryParse<AcerWmiManager.KeyboardBacklightPath>(
            profile.Keyboard.BrightnessPath, ignoreCase: true, out var path)
            ? path : AcerWmiManager.KeyboardBacklightPath.None;
        BrightnessLevels = profile.Keyboard.BrightnessLevels;
        Brightness = profile.Keyboard.BrightnessStored;
        TimeoutSeconds = profile.Keyboard.TimeoutStored;
        WmiAutoOff = profile.Keyboard.WmiAutoOff;
        CpuVendor = Enum.TryParse<CpuVendorKind>(profile.Cpu.Vendor, ignoreCase: true, out var vendor)
            ? vendor : CpuVendorKind.Other;
    }

    public LaptopProfile Profile { get; }
    public AcerSmbios Smbios { get; }
    public AcerWmiSurface Wmi { get; }
    public EcHidInfo? EcHid { get; }
    public AcerCapabilities Capabilities { get; }

    public AcerWmiManager.KeyboardBacklightPath BrightnessPath { get; }
    public IReadOnlyList<int> BrightnessLevels { get; }
    public bool LightingAvailable => Profile.Keyboard.LightingController;
    public int Brightness { get; set; }
    public int TimeoutSeconds { get; set; }
    public bool? WmiAutoOff { get; set; }
    public List<string> Writes { get; } = new();

    public CpuVendorKind CpuVendor { get; }
    public bool CpuSupported => Profile.Cpu.Supported;

    public (int Brightness, int TimeoutSeconds)? ReadKeyboardTimeout() =>
        Profile.Keyboard.TimeoutSupported ? (Brightness, TimeoutSeconds) : null;

    public bool WriteKeyboardTimeout(int timeoutSeconds, int? brightness)
    {
        if (!Profile.Keyboard.TimeoutSupported) return false;

        Writes.Add($"WriteKeyboardTimeout(timeout={timeoutSeconds}, brightness={brightness?.ToString() ?? "null"})");
        if (brightness is { } level) Brightness = level;

        if (Profile.Keyboard.TimeoutIgnored.Contains(timeoutSeconds)) return true;
        if (Profile.Keyboard.TimeoutAccepted.Contains(timeoutSeconds))
        {
            TimeoutSeconds = timeoutSeconds;
            return true;
        }
        return false;
    }

    public bool SetKeyboardBrightness(int level)
    {
        if (BrightnessLevels.Count == 0 || !BrightnessLevels.Contains(level)) return false;
        Brightness = level;
        Writes.Add($"SetKeyboardBrightness(level={level})");
        return true;
    }

    public (int Brightness, int TimeoutSeconds)? GetWmiKeyboardBacklight() =>
        BrightnessPath == AcerWmiManager.KeyboardBacklightPath.Wmi
            ? (Brightness, WmiAutoOff == true ? 30 : 0)
            : null;

    public bool? GetKeyboardAutoOff() => WmiAutoOff;

    public bool SetKeyboardAutoOff(bool enabled, int? brightness)
    {
        if (Profile.Keyboard.WmiAutoOff is null) return false;
        WmiAutoOff = enabled;
        if (brightness is { } level) Brightness = level;
        Writes.Add($"SetKeyboardAutoOff(enabled={enabled}, brightness={brightness?.ToString() ?? "null"})");
        return true;
    }

    private static AcerSmbios BuildSmbios(SmbiosProfile smbios)
    {
        var records = new List<AcerSmbiosRecord>();
        void Add(ushort? value, AcerGamingRecord id)
        {
            if (value is { } v) records.Add(new AcerSmbiosRecord((byte)id, v));
        }
        Add(smbios.KeyboardType, AcerGamingRecord.KeyboardType);
        Add(smbios.KeyboardColor, AcerGamingRecord.KeyboardColor);
        Add(smbios.CustomBootLogo, AcerGamingRecord.CustomBootLogo);
        Add(smbios.OperatingModes, AcerGamingRecord.OperatingModes);
        Add(smbios.LightBars, AcerGamingRecord.LightBar);
        return new AcerSmbios(smbios.GamingMajor, smbios.GamingMinor, records, Array.Empty<AcerHotkeyRecord>());
    }

    private static AcerWmiSurface BuildWmi(WmiProfile wmi)
    {
        var profiles = wmi.SupportedProfiles
            .Select(s => Enum.TryParse<PowerProfile>(s, ignoreCase: true, out var p) ? (PowerProfile?)p : null)
            .Where(p => p is not null)
            .Select(p => p!.Value)
            .ToArray();
        var action = Enum.TryParse<AcerActionFunction>(wmi.ActionFunction, ignoreCase: true, out var a)
            ? a : AcerActionFunction.Unknown;
        return new AcerWmiSurface(wmi.GamingClass, wmi.ActionClass, wmi.Methods, profiles, action, wmi.ModeRegisterUnsupported);
    }

    private static EcHidInfo? BuildEcHid(EcHidProfile? ecHid)
    {
        if (ecHid is null || !ecHid.Present) return null;
        var modes = (ecHid.Modes ?? Array.Empty<string>())
            .Select(s => Enum.TryParse<PowerProfile>(s, ignoreCase: true, out var p) ? (PowerProfile?)p : null)
            .Where(p => p is not null)
            .Select(p => p!.Value)
            .ToArray();
        return new EcHidInfo(
            "sandbox://ec-hid", 0x1025, 0x174B, 0xFF05, 1, 65,
            ecHid.Version, ecHid.Capability, modes, ecHid.BatteryBoost,
            ecHid.Adapter, ecHid.OverclockProfiles, ecHid.ModeLimit, ecHid.UsbCAdapter);
    }
}
