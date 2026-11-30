using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Nitrous.Diagnostics;
using Nitrous.Enums;
using Nitrous.Helpers;

namespace Nitrous.Managers;

public sealed class UserProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Profile 1";
    public int PowerMode { get; set; } = (int)PowerProfile.Performance;
    public int BoostMode { get; set; } = -1;
    public int RefreshHz { get; set; }
    public int FanMode { get; set; }
    public int FanPercent { get; set; } = 70;
    public bool AutoOnAc { get; set; }
}

public static class ProfileManager
{
    private const string ProfilesKey = "UserProfiles";
    private const string ActiveProfileKey = "ActiveProfileId";
    private static readonly object Gate = new();

    public static List<UserProfile> Load()
    {
        lock (Gate)
        {
            var raw = SettingsManager.Get(ProfilesKey, string.Empty);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                try
                {
                    var loaded = JsonSerializer.Deserialize<List<UserProfile?>>(raw);
                    var profiles = loaded?.Where(profile => profile != null).Select(profile => profile!).ToList();
                    if (profiles is { Count: > 0 })
                    {
                        Normalize(profiles);
                        SaveCore(profiles);
                        if (string.IsNullOrWhiteSpace(SettingsManager.Get(ActiveProfileKey, string.Empty)) ||
                            profiles.All(profile => profile.Id != SettingsManager.Get(ActiveProfileKey, string.Empty)))
                            SettingsManager.Save(ActiveProfileKey, profiles[0].Id);
                        return profiles;
                    }
                }
                catch (Exception ex)
                {
                    Logger.Warn("Profiles: could not read saved profiles; creating a default profile.", ex);
                }
            }

            var seeded = new List<UserProfile> { CreateFromCurrent() };
            SaveCore(seeded);
            SettingsManager.Save(ActiveProfileKey, seeded[0].Id);
            return seeded;
        }
    }

    public static UserProfile CreateFromCurrent(string name = "Profile 1")
    {
        var power = SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);
        if (!Enum.IsDefined(typeof(PowerProfile), (PowerProfile)power))
            power = (int)PowerProfile.Performance;

        var currentFan = Enum.TryParse(SettingsManager.Get("LastFanMode", "Auto"), out FanProfile fan)
            ? fan
            : FanProfile.Auto;
        var fanMode = currentFan switch
        {
            FanProfile.Auto => 0,
            FanProfile.Max => 1,
            _ => 2
        };

        return new UserProfile
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            PowerMode = power,
            BoostMode = -1,
            RefreshHz = 0,
            FanMode = fanMode,
            FanPercent = FanSafety.Clamp(SettingsManager.Get("CustomFanSpeedCpu", 70))
        };
    }

    public static void SaveProfiles(IReadOnlyList<UserProfile> profiles)
    {
        lock (Gate)
        {
            var copy = profiles.ToList();
            Normalize(copy);
            SaveCore(copy);

            var activeId = SettingsManager.Get(ActiveProfileKey, string.Empty);
            if (copy.Count > 0 && copy.All(profile => profile.Id != activeId))
                SettingsManager.Save(ActiveProfileKey, copy[0].Id);
        }
    }

    public static string GetActiveId() => SettingsManager.Get(ActiveProfileKey, string.Empty);

    public static void SetActiveId(string id) => SettingsManager.Save(ActiveProfileKey, id);

    public static UserProfile? FindAcProfile() =>
        Load().FirstOrDefault(profile => profile.AutoOnAc);

    public static Task<CpuPowerManager.BoostApplyResult> ApplyBoostAsync(UserProfile profile, bool isOnline) =>
        CpuPowerManager.ApplyBoostModeAsync(isOnline, profile.BoostMode);

    public static void WriteSettings(UserProfile profile, bool isOnline)
    {
        var powerKey = isOnline ? "LastAcPowerMode" : "LastDcPowerMode";
        var fan = profile.FanMode switch
        {
            1 => FanProfile.Max,
            2 => FanProfile.Medium,
            _ => FanProfile.Auto
        };
        var fanKey = isOnline ? "LastAcFanMode" : "LastDcFanMode";

        SettingsManager.Save("LastPowerMode", profile.PowerMode);
        SettingsManager.Save(powerKey, profile.PowerMode);
        SettingsManager.Save("LastFanMode", fan.ToString());
        SettingsManager.Save(fanKey, fan.ToString());

        if (profile.FanMode != 2) return;

        var speed = FanSafety.Clamp(profile.FanPercent);
        SettingsManager.Save("CustomFanSpeedCpu", speed);
        SettingsManager.Save("CustomFanSpeedGpu", speed);
        SettingsManager.Save("IsCurveModeEnabled", 0);
    }

    private static void Normalize(List<UserProfile> profiles)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasAcProfile = false;

        for (var i = 0; i < profiles.Count; i++)
        {
            var profile = profiles[i];
            if (!Guid.TryParse(profile.Id, out _) || !ids.Add(profile.Id))
            {
                profile.Id = Guid.NewGuid().ToString("N");
                ids.Add(profile.Id);
            }

            if (!Enum.IsDefined(typeof(PowerProfile), (PowerProfile)profile.PowerMode))
                profile.PowerMode = (int)PowerProfile.Performance;

            if (profile.BoostMode < -1) profile.BoostMode = -1;
            if (profile.RefreshHz < 0) profile.RefreshHz = 0;
            if (profile.FanMode is < 0 or > 2) profile.FanMode = 0;
            profile.FanPercent = FanSafety.Clamp(profile.FanPercent);
            profile.Name = string.IsNullOrWhiteSpace(profile.Name) ? $"Profile {i + 1}" : profile.Name.Trim();

            if (!profile.AutoOnAc) continue;
            if (hasAcProfile) profile.AutoOnAc = false;
            else hasAcProfile = true;
        }
    }

    private static void SaveCore(IReadOnlyList<UserProfile> profiles) =>
        SettingsManager.Save(ProfilesKey, JsonSerializer.Serialize(profiles));
}
