using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;

namespace Nitrous.Managers;

public sealed record LaptopProfile(
    string Id,
    string DisplayName,
    string Manufacturer,
    string Model,
    string Bios,
    CpuProfile Cpu,
    SmbiosProfile Smbios,
    WmiProfile Wmi,
    EcHidProfile? EcHid,
    KeyboardProfile Keyboard);

public sealed record CpuProfile(string Vendor, string Name, int Family, int Model, bool Supported);

public sealed record SmbiosProfile(
    byte? GamingMajor,
    byte? GamingMinor,
    ushort? KeyboardColor,
    ushort? KeyboardType,
    ushort? OperatingModes,
    ushort? LightBars,
    ushort? CustomBootLogo);

public sealed record WmiProfile(
    bool GamingClass,
    bool ActionClass,
    IReadOnlyList<string> Methods,
    IReadOnlyList<string> SupportedProfiles,
    string ActionFunction,
    bool ModeRegisterUnsupported);

public sealed record EcHidProfile(
    bool Present,
    IReadOnlyList<string>? Modes,
    ushort? Capability,
    ushort? Adapter,
    ushort? BatteryBoost,
    ushort? OverclockProfiles,
    ushort? ModeLimit,
    ushort? UsbCAdapter,
    string? Version);

public sealed record KeyboardProfile(
    bool LightingController,
    bool Zoned,
    string BrightnessPath,
    IReadOnlyList<int> BrightnessLevels,
    int BrightnessStored,
    bool TimeoutSupported,
    int TimeoutStored,
    IReadOnlyList<int> TimeoutAccepted,
    IReadOnlyList<int> TimeoutIgnored,
    bool? WmiAutoOff);

public static class LaptopProfiles
{
    private const string Prefix = "Nitrous.Sandbox.Profiles.";
    private const string Suffix = ".json";

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static IReadOnlyList<string> Ids { get; } = DiscoverIds();

    public static LaptopProfile Load(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Profile id must not be empty.", nameof(id));

        var assembly = typeof(LaptopProfile).Assembly;
        var resourceName = assembly.GetManifestResourceNames()
            .FirstOrDefault(n => string.Equals(n, Prefix + id + Suffix, StringComparison.OrdinalIgnoreCase));

        if (resourceName is null)
            throw new ArgumentException(
                $"Unknown laptop profile '{id}'. Available profiles: {string.Join(", ", Ids)}.", nameof(id));

        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new ArgumentException($"Unknown laptop profile '{id}'.", nameof(id));
        using var reader = new StreamReader(stream);
        var json = reader.ReadToEnd();
        // Unknown properties (e.g. "provenance") are ignored by default.
        return JsonSerializer.Deserialize<LaptopProfile>(json, JsonOptions)
            ?? throw new ArgumentException($"Laptop profile '{id}' could not be loaded.", nameof(id));
    }

    private static IReadOnlyList<string> DiscoverIds()
    {
        var assembly = typeof(LaptopProfile).Assembly;
        return assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
                && n.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase))
            .Select(n => n[Prefix.Length..^Suffix.Length])
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
