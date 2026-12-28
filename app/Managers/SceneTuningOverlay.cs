using System;
using Nitrous.Diagnostics;
using Nitrous.Enums;

namespace Nitrous.Managers;

/// <summary>
/// A scene's CPU and GPU tuning sits on top of the power mode's own tuning, not instead of it.
///
/// The live per-profile keys (<c>CpuPowerCap_&lt;profile&gt;</c>, <c>GpuCore_&lt;profile&gt;</c>, ...) hold what
/// the tuning surfaces write, and the re-assert paths keep reading them. A scene does not overwrite those
/// keys: <see cref="BeginCpu"/> / <see cref="BeginGpu"/> snapshot the mode's own values here first, and
/// <see cref="EndCpu"/> / <see cref="EndGpu"/> put them back when the scene ends. The hardware is never
/// touched from this class; the caller re-asserts after a restore.
///
/// The store is a seam so the snapshot/restore contract can be tested without the registry.
/// </summary>
internal static class SceneTuningOverlay
{
    internal interface IOverlayStore
    {
        T Get<T>(string key, T fallback);
        void Save(string key, object value);
        void Delete(string key);
    }

    internal static IOverlayStore Store { get; set; } = new RegistryOverlayStore();

    private sealed class RegistryOverlayStore : IOverlayStore
    {
        public T Get<T>(string key, T fallback) => SettingsManager.Get(key, fallback);
        public void Save(string key, object value) => SettingsManager.Save(key, value);
        public void Delete(string key) => SettingsManager.Delete(key);
    }

    public const string OwnerScene = "scene";
    public const string OwnerApp = "app";
    public const string OwnerAuto = "auto";

    private static readonly object Gate = new();

    private const string CpuActiveKey = "SceneTuningCpuActive";
    private const string CpuProfileKey = "SceneTuningCpuProfile";
    private const string CpuOwnerKey = "SceneTuningCpuOwner";
    private const string CpuSceneKey = "SceneTuningCpuScene";

    private const string BoostAcActiveKey = "SceneTuningBoostAcActive";
    private const string BoostAcBaseKey = "SceneTuningBoostAcBase";
    private const string BoostDcActiveKey = "SceneTuningBoostDcActive";
    private const string BoostDcBaseKey = "SceneTuningBoostDcBase";

    private const string GpuActiveKey = "SceneTuningGpuActive";
    private const string GpuProfileKey = "SceneTuningGpuProfile";
    private const string GpuOwnerKey = "SceneTuningGpuOwner";
    private const string GpuSceneKey = "SceneTuningGpuScene";

    public static bool CpuActive
    {
        get { lock (Gate) return Store.Get(CpuActiveKey, 0) == 1; }
    }

    public static PowerProfile CpuProfile
    {
        get { lock (Gate) return (PowerProfile)Store.Get(CpuProfileKey, (int)PowerProfile.Performance); }
    }

    public static string CpuOwner
    {
        get { lock (Gate) return Store.Get(CpuOwnerKey, ""); }
    }

    public static bool GpuActive
    {
        get { lock (Gate) return Store.Get(GpuActiveKey, 0) == 1; }
    }

    public static PowerProfile GpuProfile
    {
        get { lock (Gate) return (PowerProfile)Store.Get(GpuProfileKey, (int)PowerProfile.Performance); }
    }

    public static string GpuOwner
    {
        get { lock (Gate) return Store.Get(GpuOwnerKey, ""); }
    }

    /// <summary>Snapshots the profile's own CPU limits and marks the overlay active.</summary>
    public static void BeginCpu(PowerProfile profile, string owner, string sceneId)
    {
        lock (Gate)
        {
            if (Store.Get(CpuActiveKey, 0) == 1)
            {
                if (SameProfile(CpuProfileKey, profile))
                {
                    // The original snapshot is what must be restored, however many scenes pass through.
                    Store.Save(CpuOwnerKey, owner);
                    Store.Save(CpuSceneKey, sceneId);
                    return;
                }

                EndCpuLocked();
            }

            Store.Save(CpuBaseKey(profile), Store.Get(CpuLiveKey(profile), ""));
            Store.Save(AmdBaseKey(profile), Store.Get(AmdLiveKey(profile), ""));

            Store.Save(CpuProfileKey, (int)profile);
            Store.Save(CpuOwnerKey, owner);
            Store.Save(CpuSceneKey, sceneId);
            Store.Save(CpuActiveKey, 1);

            Logger.Info($"Scene tuning: {owner} scene took CPU limits for {profile}.");
        }
    }

    /// <summary>
    /// Clears the CPU overlay without restoring the snapshot: the caller already wrote the values
    /// that should stay in force (a dashboard edit becomes the mode's own), so restoring would
    /// resurrect the pre-scene caps over them.
    /// </summary>
    public static void CommitCpu()
    {
        lock (Gate)
        {
            if (Store.Get(CpuActiveKey, 0) != 1) return;

            var profile = CpuProfile;
            Store.Delete(CpuBaseKey(profile));
            Store.Delete(AmdBaseKey(profile));
            ClearCpuMarkers();
            Logger.Info($"Scene tuning: scene ended; {profile} CPU limits committed.");
        }
    }

    /// <summary>Puts the mode's own CPU limits back and clears the overlay markers.</summary>
    public static void EndCpu()
    {
        lock (Gate)
        {
            if (Store.Get(CpuActiveKey, 0) != 1) return;

            var profile = CpuProfile;
            RestoreCpu(profile);
            ClearCpuMarkers();
            Logger.Info($"Scene tuning: scene ended; {profile} CPU limits restored.");
        }
    }

    /// <summary>Snapshots the profile's own GPU tuning and marks the overlay active.</summary>
    public static void BeginGpu(PowerProfile profile, string owner, string sceneId)
    {
        lock (Gate)
        {
            if (Store.Get(GpuActiveKey, 0) == 1)
            {
                if (SameProfile(GpuProfileKey, profile))
                {
                    Store.Save(GpuOwnerKey, owner);
                    Store.Save(GpuSceneKey, sceneId);
                    return;
                }

                EndGpuLocked();
            }

            Store.Save(Key("SceneTuningGpuCore_", profile), Store.Get(Key("GpuCore_", profile), 0));
            Store.Save(Key("SceneTuningGpuMemory_", profile), Store.Get(Key("GpuMemory_", profile), 0));
            Store.Save(Key("SceneTuningGpuThermal_", profile), Store.Get(Key("GpuThermal_", profile), 0));
            Store.Save(Key("SceneTuningGpuClock_", profile), Store.Get(Key("GpuClockLimit_", profile), 0));

            Store.Save(GpuProfileKey, (int)profile);
            Store.Save(GpuOwnerKey, owner);
            Store.Save(GpuSceneKey, sceneId);
            Store.Save(GpuActiveKey, 1);

            Logger.Info($"Scene tuning: {owner} scene took GPU tuning for {profile}.");
        }
    }

    /// <summary>
    /// Clears the GPU overlay without restoring the snapshot: the caller already wrote the values
    /// that should stay in force (a dashboard edit becomes the mode's own), so restoring would
    /// resurrect the pre-scene tuning over them.
    /// </summary>
    public static void CommitGpu()
    {
        lock (Gate)
        {
            if (Store.Get(GpuActiveKey, 0) != 1) return;

            var profile = GpuProfile;
            Store.Delete(Key("SceneTuningGpuCore_", profile));
            Store.Delete(Key("SceneTuningGpuMemory_", profile));
            Store.Delete(Key("SceneTuningGpuThermal_", profile));
            Store.Delete(Key("SceneTuningGpuClock_", profile));
            ClearGpuMarkers();
            Logger.Info($"Scene tuning: scene ended; {profile} GPU tuning committed.");
        }
    }

    /// <summary>Puts the mode's own GPU tuning back and clears the overlay markers.</summary>
    public static void EndGpu()
    {
        lock (Gate)
        {
            if (Store.Get(GpuActiveKey, 0) != 1) return;

            var profile = GpuProfile;
            RestoreGpu(profile);
            ClearGpuMarkers();
            Logger.Info($"Scene tuning: scene ended; {profile} GPU tuning restored.");
        }
    }

    public static bool BoostActive(bool isOnline)
    {
        lock (Gate) return Store.Get(BoostActiveKey(isOnline), 0) == 1;
    }

    /// <summary>Snapshots one side's boost before a scene overrides it; the first snapshot wins.</summary>
    public static void BeginBoost(bool isOnline, int baseValue)
    {
        lock (Gate)
        {
            if (Store.Get(BoostActiveKey(isOnline), 0) == 1) return;

            Store.Save(BoostBaseKey(isOnline), baseValue);
            Store.Save(BoostActiveKey(isOnline), 1);
            Logger.Info($"Scene tuning: scene took {(isOnline ? "AC" : "DC")} CPU boost (base {baseValue}).");
        }
    }

    /// <summary>Clears one side's boost snapshot, returning its base value (-1 when none).</summary>
    public static bool EndBoost(bool isOnline, out int baseValue)
    {
        lock (Gate)
        {
            if (Store.Get(BoostActiveKey(isOnline), 0) != 1)
            {
                baseValue = -1;
                return false;
            }

            var baseline = Store.Get(BoostBaseKey(isOnline), -1);
            Store.Delete(BoostActiveKey(isOnline));
            Store.Delete(BoostBaseKey(isOnline));
            baseValue = baseline;
            return baseValue >= 0;
        }
    }

    /// <summary>Clears both boost snapshots without restoring: a manual Silicon change wins.</summary>
    public static void CommitBoost()
    {
        lock (Gate)
        {
            Store.Delete(BoostAcActiveKey);
            Store.Delete(BoostAcBaseKey);
            Store.Delete(BoostDcActiveKey);
            Store.Delete(BoostDcBaseKey);
            Logger.Info("Scene tuning: scene ended; CPU boost committed.");
        }
    }

    private static string BoostActiveKey(bool isOnline) => isOnline ? BoostAcActiveKey : BoostDcActiveKey;

    private static string BoostBaseKey(bool isOnline) => isOnline ? BoostAcBaseKey : BoostDcBaseKey;

    /// <summary>
    /// Undoes an overlay left active by a previous session, before the engine starts. A scene applies its
    /// tuning on activation and writes SettingsManager keys during that apply, so the values a scene left
    /// behind can outlive the process; restoring here means the mode's own tuning is in force again.
    /// </summary>
    public static void RestoreOnStartup()
    {
        lock (Gate)
        {
            var cpu = Store.Get(CpuActiveKey, 0) == 1;
            var gpu = Store.Get(GpuActiveKey, 0) == 1;
            if (!cpu && !gpu) return;

            if (cpu)
            {
                RestoreCpu(CpuProfile);
                ClearCpuMarkers();
            }

            if (gpu)
            {
                RestoreGpu(GpuProfile);
                ClearGpuMarkers();
            }

            Logger.Info($"Scene tuning: restored the {Describe(cpu, gpu)} tuning left active by the previous session.");
        }
    }

    private static string Describe(bool cpu, bool gpu) => (cpu, gpu) switch
    {
        (true, true) => "CPU and GPU",
        (true, false) => "CPU",
        _ => "GPU"
    };

    private static void EndCpuLocked()
    {
        var profile = CpuProfile;
        RestoreCpu(profile);
        ClearCpuMarkers();
        Logger.Info($"Scene tuning: scene moved profiles; {profile} CPU limits restored.");
    }

    private static void EndGpuLocked()
    {
        var profile = GpuProfile;
        RestoreGpu(profile);
        ClearGpuMarkers();
        Logger.Info($"Scene tuning: scene moved profiles; {profile} GPU tuning restored.");
    }

    private static bool SameProfile(string profileKey, PowerProfile profile) =>
        Store.Get(profileKey, -1) == (int)profile;

    private static void RestoreCpu(PowerProfile profile)
    {
        RestoreString(CpuLiveKey(profile), CpuBaseKey(profile));
        RestoreString(AmdLiveKey(profile), AmdBaseKey(profile));
    }

    private static void RestoreGpu(PowerProfile profile)
    {
        RestoreInt(Key("GpuCore_", profile), Key("SceneTuningGpuCore_", profile));
        RestoreInt(Key("GpuMemory_", profile), Key("SceneTuningGpuMemory_", profile));
        RestoreInt(Key("GpuThermal_", profile), Key("SceneTuningGpuThermal_", profile));
        RestoreInt(Key("GpuClockLimit_", profile), Key("SceneTuningGpuClock_", profile));
    }

    /// <summary>Writes the snapshot back, or deletes the live key when the mode had none.</summary>
    private static void RestoreString(string liveKey, string snapshotKey)
    {
        var value = Store.Get(snapshotKey, "");
        if (string.IsNullOrEmpty(value))
            Store.Delete(liveKey);
        else
            Store.Save(liveKey, value);

        Store.Delete(snapshotKey);
    }

    private static void RestoreInt(string liveKey, string snapshotKey)
    {
        Store.Save(liveKey, Store.Get(snapshotKey, 0));
        Store.Delete(snapshotKey);
    }

    private static void ClearCpuMarkers()
    {
        Store.Delete(CpuActiveKey);
        Store.Delete(CpuProfileKey);
        Store.Delete(CpuOwnerKey);
        Store.Delete(CpuSceneKey);
    }

    private static void ClearGpuMarkers()
    {
        Store.Delete(GpuActiveKey);
        Store.Delete(GpuProfileKey);
        Store.Delete(GpuOwnerKey);
        Store.Delete(GpuSceneKey);
    }

    private static string CpuLiveKey(PowerProfile profile) => $"CpuPowerCap_{profile}";

    private static string AmdLiveKey(PowerProfile profile) => $"AmdPowerCap_{profile}";

    private static string CpuBaseKey(PowerProfile profile) => $"SceneTuningCpuBase_{profile}";

    private static string AmdBaseKey(PowerProfile profile) => $"SceneTuningAmdBase_{profile}";

    // The snapshot prefix and the live prefix are passed in, so one helper serves both.
    private static string Key(string prefix, PowerProfile profile) => $"{prefix}{profile}";
}
