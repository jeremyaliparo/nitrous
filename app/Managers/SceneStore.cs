using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Nitrous.Diagnostics;
using Nitrous.Enums;
using Nitrous.Localization;

namespace Nitrous.Managers;

/// <summary>
/// One named bundle of settings. Every part is optional: a scene that only changes the fans must not
/// also move the power mode, so each field has a toggle. The tray applies a scene in one pass; the
/// dashboards only write the request.
///
/// The display rate is deliberately not part of a scene. Per-monitor rates already belong to the
/// display's own AC/DC setting, and a scene that carried one would fight an undock.
/// </summary>
public sealed class Scene
{
    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    public string Name { get; set; } = "";

    /// <summary>A free line the cards show under the summary; empty hides it.</summary>
    public string Description { get; set; } = "";

    public bool SetProfile { get; set; } = true;
    public PowerProfile Profile { get; set; } = PowerProfile.Performance;

    public bool SetFan { get; set; } = true;
    public AppFanMode Fan { get; set; } = AppFanMode.Auto;

    /// <summary>
    /// CoolBoost, where APGeAction function 7 is CoolBoost. Off means "leave it alone"; the editor
    /// only offers the choice on a model that reports the function.
    /// </summary>
    public bool SetCoolBoost { get; set; }
    public bool CoolBoostOn { get; set; }

    /// <summary>
    /// CPU tuning: the processor boost mode on every board, plus package power limits on Intel
    /// (PL1/PL2) or AMD SMU (PPT/EDC/TDC) where PawnIO is present.
    /// </summary>
    public bool SetCpu { get; set; }
    public int CpuBoost { get; set; } = -1;

    /// <summary>The boost option's own name, so a card reads like the SETUP dropdown.</summary>
    public string CpuBoostName { get; set; } = "";

    public int CpuPl1 { get; set; }
    public int CpuPl2 { get; set; }
    public int CpuTdc { get; set; }

    /// <summary>
    /// Opt-in GPU tuning: offsets, the thermal target and a clock cap. All of it is saved onto the
    /// power mode the scene applies and recorded as the GPU tuning profile, so the watchdog keeps
    /// re-asserting it and a later mode change leaves it alone.
    /// A zero thermal target or clock cap means the driver default / no cap.
    /// </summary>
    public bool SetGpu { get; set; }
    public int GpuCore { get; set; }
    public int GpuMemory { get; set; }
    public int GpuThermal { get; set; }
    public int GpuClock { get; set; }

    public bool SetAudio { get; set; }
    public string Audio { get; set; } = "";

    /// <summary>The one-line summary the cards show.</summary>
    [JsonIgnore]
    public string Summary
    {
        get
        {
            var parts = new List<string>();
            if (SetProfile) parts.Add(Profile.ToString());
            if (SetFan) parts.Add(Loc.F("{0} fans", Fan));
            if (SetCoolBoost) parts.Add(CoolBoostOn ? Loc.T("CoolBoost on") : Loc.T("CoolBoost off"));
            if (SetCpu) parts.Add(CpuSummary());
            if (SetGpu) parts.Add(GpuSummary());
            if (SetAudio && !string.IsNullOrWhiteSpace(Audio)) parts.Add(DtsTrueHarmony.LabelFor(Audio));
            return parts.Count == 0 ? Loc.T("Changes nothing yet") : string.Join(" · ", parts);
        }
    }

    private string CpuSummary()
    {
        var text = CpuBoost >= 0
            ? $"CPU {CpuPowerManager.BoostModeDisplayName(CpuBoost, CpuBoostName)}".TrimEnd()
            : "CPU";

        if (PawnIo.HasAmdCpu)
        {
            var amd = FormatAmdCpuSummary(CpuPl1, CpuPl2, CpuTdc);
            return amd.Length > 0 ? $"{text} {amd}" : text;
        }

        if (CpuPl1 > 0 || CpuPl2 > 0) text += $" {CpuPl1}/{CpuPl2} W";
        return text;
    }

    internal static string FormatAmdCpuSummary(int pptWatts, int edcAmps, int tdcAmps)
    {
        var parts = new List<string>(3);
        if (pptWatts > 0) parts.Add($"{pptWatts} W PPT");
        if (edcAmps > 0) parts.Add($"{edcAmps} A EDC");
        if (tdcAmps > 0) parts.Add($"{tdcAmps} A TDC");
        return parts.Count > 0 ? string.Join(" · ", parts) : "";
    }

    private string GpuSummary()
    {
        var text = $"GPU {NvidiaGpuManager.FormatOffset(GpuCore)}/{NvidiaGpuManager.FormatOffset(GpuMemory)}";
        if (GpuThermal > 0) text += $" · {GpuThermal} °C";
        if (GpuClock > 0) text += $" · {GpuClock} MHz";
        return text;
    }
}

/// <summary>
/// The scene list, stored as one JSON value. The dashboards write it and bump <see cref="SceneStore.RequestKey"/>;
/// the tray watches that value and applies the scene. No cross-process signal is needed.
/// </summary>
public static class SceneStore
{
    public const string ScenesKey = "Scenes";
    public const string ActiveKey = "ActiveScene";

    /// <summary>The scenes the power source applies when Auto-Switch is on.</summary>
    public const string AutoSwitchAcKey = "AutoSwitchSceneAc";
    public const string AutoSwitchDcKey = "AutoSwitchSceneDc";

    /// <summary>The seeded scenes Auto-Switch starts on: daily on AC, quiet on battery.</summary>
    public const string DefaultAcSceneId = "daily-occasion";
    public const string DefaultDcSceneId = "quiet-occasion";

    /// <summary>
    /// Bumped on every apply so clicking the same scene again re-runs it. The tray follows this
    /// value, not the active id, which only changes when the choice changes.
    /// </summary>
    public const string RequestKey = "SceneRequest";

    /// <summary>Written by every save, so the tray's tracker can tell a save from a manual change.</summary>
    private const string SavedAtKey = "SceneSavedAt";

    private const string SeededKey = "ScenesSeeded";
    public const int MaxScenes = 24;

    /// <summary>True when a new scene may be added; editing an existing one always may.</summary>
    public static bool CanAdd(int existingCount, bool editingExisting) =>
        editingExisting || existingCount < MaxScenes;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>
    /// The three scenes a fresh install starts with. Their ids are fixed so a later build can point
    /// a power-source default at one without having to match on a name the user may have edited.
    /// </summary>
    private static readonly Dictionary<string, string> CanonicalDefaultNames = new(StringComparer.Ordinal)
    {
        ["quiet-occasion"] = "Quiet occasion",
        ["daily-occasion"] = "Daily occasion",
        ["gaming-occasion"] = "Gaming occasion"
    };

    private static readonly Dictionary<string, string> CanonicalDefaultDescriptions = new(StringComparer.Ordinal)
    {
        ["quiet-occasion"] = "Quiet profile for light work",
        ["daily-occasion"] = "Balanced profile for everyday tasks",
        ["gaming-occasion"] = "Performance profile for gaming"
    };

    private const string DescriptionsRevisionKey = "SceneDescriptionsRevision";

    public static List<Scene> Defaults() =>
    [
        new() { Id = "quiet-occasion", Name = CanonicalDefaultNames["quiet-occasion"], Description = CanonicalDefaultDescriptions["quiet-occasion"], Profile = PowerProfile.Quiet, Fan = AppFanMode.Auto },
        new() { Id = "daily-occasion", Name = CanonicalDefaultNames["daily-occasion"], Description = CanonicalDefaultDescriptions["daily-occasion"], Profile = PowerProfile.Balanced, Fan = AppFanMode.Auto },
        new() { Id = "gaming-occasion", Name = CanonicalDefaultNames["gaming-occasion"], Description = CanonicalDefaultDescriptions["gaming-occasion"], Profile = PowerProfile.Performance, Fan = AppFanMode.Max }
    ];

    internal static bool FillStarterDescriptions(List<Scene> scenes)
    {
        var changed = false;
        foreach (var scene in scenes)
        {
            if (CanonicalDefaultDescriptions.TryGetValue(scene.Id, out var description)
                && string.IsNullOrWhiteSpace(scene.Description))
            {
                scene.Description = description;
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>
    /// Maps a default scene's localized seeded name back to its canonical English name. A custom name
    /// (including "Daily" or "Battery") is left untouched.
    /// </summary>
    internal static string RepairDefaultSceneName(string id, string name)
    {
        if (!CanonicalDefaultNames.TryGetValue(id, out var canonical)) return name;
        if (string.Equals(name, canonical, StringComparison.Ordinal)) return name;
        return Loc.IsTranslationOf(canonical, name) ? canonical : name;
    }

    public static List<Scene> Load()
    {
        SeedDefaultsIfNeeded();

        var json = SettingsManager.Get(ScenesKey, "");
        if (string.IsNullOrWhiteSpace(json))
            return new List<Scene>();

        try
        {
            var scenes = Sanitize(JsonSerializer.Deserialize<List<Scene>>(json, JsonOptions) ?? new List<Scene>());

            var repaired = false;
            foreach (var scene in scenes)
            {
                var canonical = RepairDefaultSceneName(scene.Id, scene.Name);
                if (!string.Equals(canonical, scene.Name, StringComparison.Ordinal))
                {
                    scene.Name = canonical;
                    repaired = true;
                }
            }

            var filled = false;
            if (SettingsManager.Get(DescriptionsRevisionKey, 0) < 1)
            {
                filled = FillStarterDescriptions(scenes);
                SettingsManager.Save(DescriptionsRevisionKey, 1);
            }

            if (repaired || filled)
            {
                SettingsManager.Save(ScenesKey, JsonSerializer.Serialize(scenes, JsonOptions));
                if (repaired)
                    Logger.Info("Scenes: repaired localized default scene names to canonical English.");
            }

            return scenes;
        }
        catch (JsonException ex)
        {
            Logger.Warn("Scenes: the saved list is not valid JSON; ignoring it.", ex);
            return new List<Scene>();
        }
    }

    /// <summary>
    /// Writes the three starter scenes once. An install that already has scenes - or deliberately
    /// emptied the list - is never re-seeded; the flag is what distinguishes that from a fresh one.
    /// </summary>
    private static void SeedDefaultsIfNeeded()
    {
        if (SettingsManager.Get(SeededKey, 0) == 1) return;

        SettingsManager.Save(SeededKey, 1);

        if (!string.IsNullOrWhiteSpace(SettingsManager.Get(ScenesKey, ""))) return;

        var scenes = Defaults();
        SettingsManager.Save(ScenesKey, JsonSerializer.Serialize(scenes, JsonOptions));
        Logger.Info($"Scenes: created the starter scenes ({string.Join(", ", scenes.Select(scene => scene.Name))}).");
    }

    /// <summary>
    /// Re-stamps <see cref="SavedAt"/> without writing the list. A dashboard multi-key write bumps
    /// this before and after the writes so the tray's sync (which stands down for 2 s after a
    /// save) never reads the live keys halfway through them.
    /// </summary>
    public static void TouchSavedAt() => SettingsManager.Save(SavedAtKey, DateTime.UtcNow.Ticks);

    public static void Save(IEnumerable<Scene> scenes)
    {
        // Stamped first: a tracker tick that lands between the stamp and the JSON sees the save
        // and stands down instead of reading the list mid-write.
        TouchSavedAt();

        var clean = Sanitize(scenes);
        SettingsManager.Save(ScenesKey, JsonSerializer.Serialize(clean, JsonOptions));

        // An active scene that was deleted leaves no id behind for the tray to chase.
        var active = SettingsManager.Get(ActiveKey, "");
        if (!string.IsNullOrEmpty(active) && clean.All(scene => scene.Id != active))
            SettingsManager.Save(ActiveKey, "");

        // A deleted Auto-Switch scene must not linger in the AC/DC slots, or the
        // dropdowns keep selecting a scene that no longer exists.
        var ids = clean.Select(scene => scene.Id).ToList();
        if (IsDanglingAutoSwitchId(SettingsManager.Get(AutoSwitchAcKey, ""), ids))
            SettingsManager.Delete(AutoSwitchAcKey);
        if (IsDanglingAutoSwitchId(SettingsManager.Get(AutoSwitchDcKey, ""), ids))
            SettingsManager.Delete(AutoSwitchDcKey);
    }

    /// <summary>True when a stored Auto-Switch id no longer belongs to any saved scene.</summary>
    internal static bool IsDanglingAutoSwitchId(string? storedId, IEnumerable<string> sceneIds) =>
        !string.IsNullOrEmpty(storedId) && !sceneIds.Contains(storedId);

    public static string ActiveId => SettingsManager.Get(ActiveKey, "");

    /// <summary>
    /// The scene after the active one, wrapping at the end. No active scene (or one that was
    /// deleted) starts from the first; an empty list has nothing to advance to.
    /// </summary>
    public static string? NextSceneId(IReadOnlyList<Scene> scenes, string? activeId)
    {
        if (scenes.Count == 0) return null;
        if (string.IsNullOrEmpty(activeId)) return scenes[0].Id;

        var index = -1;
        for (var i = 0; i < scenes.Count; i++)
        {
            if (!string.Equals(scenes[i].Id, activeId, StringComparison.Ordinal)) continue;
            index = i;
            break;
        }

        return index < 0 ? scenes[0].Id : scenes[(index + 1) % scenes.Count].Id;
    }

    /// <summary>
    /// When the list was last written. The tray's scene tracker reads it so a dashboard save that
    /// has landed but has not been applied yet is not mistaken for a manual change.
    /// </summary>
    public static DateTime SavedAt => new(SettingsManager.Get(SavedAtKey, 0L), DateTimeKind.Utc);

    /// <summary>The scene id Auto-Switch applies on that power source.</summary>
    public static string AutoSwitchId(bool online) => SettingsManager.Get(
        online ? AutoSwitchAcKey : AutoSwitchDcKey,
        online ? DefaultAcSceneId : DefaultDcSceneId);

    /// <summary>The Auto-Switch scene for a power source, or null when it was deleted.</summary>
    public static Scene? AutoSwitchScene(bool online)
    {
        var id = AutoSwitchId(online);
        return Load().FirstOrDefault(scene => scene.Id == id);
    }

    /// <summary>The last apply request; it changes on every click, including a repeat of the same scene.</summary>
    public static string Request => SettingsManager.Get(RequestKey, "");

    public static void SetActive(string id)
    {
        SettingsManager.Save(ActiveKey, id ?? "");
        SettingsManager.Save(RequestKey, $"{id}|{Guid.NewGuid():n}");
    }

    public static List<Scene> Sanitize(IEnumerable<Scene> scenes)
    {
        var clean = new List<Scene>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>(StringComparer.Ordinal);

        foreach (var scene in scenes)
        {
            scene.Name = (scene.Name ?? "").Trim();
            if (scene.Name.Length == 0) continue;

            scene.Description = (scene.Description ?? "").Trim();
            if (scene.Description.Length > 200) scene.Description = scene.Description[..200];

            // A duplicate name is confusing on a card, not an error: keep the first.
            if (!names.Add(scene.Name)) continue;

            if (string.IsNullOrWhiteSpace(scene.Id)) scene.Id = Guid.NewGuid().ToString("n");

            // A hand-edited settings file can repeat an id; the tray would then apply the first only.
            if (!ids.Add(scene.Id)) scene.Id = Guid.NewGuid().ToString("n");

            if (!Enum.IsDefined(scene.Profile)) scene.Profile = PowerProfile.Performance;
            if (!Enum.IsDefined(scene.Fan) || scene.Fan == AppFanMode.Leave) scene.Fan = AppFanMode.Auto;

            scene.CpuBoost = scene.CpuBoost < 0 ? -1 : scene.CpuBoost;
            scene.CpuBoostName = CpuPowerManager.CanonicalBoostModeName(
                scene.CpuBoost, (scene.CpuBoostName ?? "").Trim());
            scene.CpuPl1 = Math.Clamp(scene.CpuPl1, 0, 500);
            scene.CpuPl2 = Math.Clamp(scene.CpuPl2, 0, 500);
            scene.CpuTdc = Math.Clamp(scene.CpuTdc, 0, 500);

            scene.GpuCore = Math.Clamp(scene.GpuCore, NvidiaGpuManager.NegativeMinCoreOffset, NvidiaGpuManager.MaxCoreOffset);
            scene.GpuMemory = Math.Clamp(scene.GpuMemory, NvidiaGpuManager.NegativeMinMemoryOffset, NvidiaGpuManager.MaxMemoryOffset);
            scene.GpuThermal = Math.Clamp(scene.GpuThermal, 0, 120);
            scene.GpuClock = Math.Clamp(scene.GpuClock, 0, 4000);

            scene.Audio = (scene.Audio ?? "").Trim();

            clean.Add(scene);
            if (clean.Count >= MaxScenes) break;
        }

        return clean;
    }

    /// <summary>The diagnostics bundle: the scenes and which one is active.</summary>
    public static Dictionary<string, object?> GetDiagnosticsSnapshot()
    {
        var scenes = Load();
        return new Dictionary<string, object?>
        {
            ["activeScene"] = ActiveId,
            ["count"] = scenes.Count,
            ["scenes"] = scenes.Select(scene => new
            {
                scene.Name,
                scene.SetProfile,
                profile = scene.SetProfile ? scene.Profile.ToString() : null,
                scene.SetFan,
                fan = scene.SetFan ? scene.Fan.ToString() : null,
                scene.SetCoolBoost,
                coolBoost = scene.SetCoolBoost ? scene.CoolBoostOn : (bool?)null,
                scene.SetCpu,
                cpuBoost = scene.SetCpu ? (int?)scene.CpuBoost : null,
                cpuBoostName = scene.SetCpu ? scene.CpuBoostName : null,
                cpuPl1 = scene.SetCpu ? (int?)scene.CpuPl1 : null,
                cpuPl2 = scene.SetCpu ? (int?)scene.CpuPl2 : null,
                cpuTdc = scene.SetCpu ? (int?)scene.CpuTdc : null,
                scene.SetGpu,
                gpuCore = scene.SetGpu ? (int?)scene.GpuCore : null,
                gpuMemory = scene.SetGpu ? (int?)scene.GpuMemory : null,
                gpuThermal = scene.SetGpu ? (int?)scene.GpuThermal : null,
                gpuClock = scene.SetGpu ? (int?)scene.GpuClock : null,
                scene.SetAudio,
                audio = scene.SetAudio ? scene.Audio : null
            }).ToList()
        };
    }
}
