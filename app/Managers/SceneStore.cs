using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Nitrous.Diagnostics;
using Nitrous.Enums;

namespace Nitrous.Managers;

/// <summary>
/// One named bundle of settings. Every part is optional: a scene that only changes the fans must not
/// also move the power mode, so each field has a toggle. The tray applies a scene in one pass; the
/// dashboards only write the request.
/// </summary>
public sealed class Scene
{
    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    public string Name { get; set; } = "";

    public bool SetProfile { get; set; } = true;
    public PowerProfile Profile { get; set; } = PowerProfile.Performance;

    public bool SetFan { get; set; } = true;
    public AppFanMode Fan { get; set; } = AppFanMode.Auto;

    /// <summary>True to follow the display's own rate (the saved Auto behaviour), false to fix it.</summary>
    public bool SetRefresh { get; set; } = true;
    public bool RefreshAuto { get; set; } = true;
    public int RefreshHz { get; set; } = 0;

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
            if (SetFan) parts.Add($"{Fan} fans");
            if (SetRefresh) parts.Add(RefreshAuto ? "auto refresh" : $"{RefreshHz} Hz");
            if (SetAudio && !string.IsNullOrWhiteSpace(Audio)) parts.Add(DtsTrueHarmony.LabelFor(Audio));
            return parts.Count == 0 ? "Changes nothing yet" : string.Join(" \u00b7 ", parts);
        }
    }
}

/// <summary>
/// The scene list, stored as one JSON value. The dashboards write it and set <see cref="ActiveKey"/>;
/// the tray watches that key and applies the scene. No cross-process signal is needed.
/// </summary>
public static class SceneStore
{
    public const string ScenesKey = "Scenes";
    public const string ActiveKey = "ActiveScene";

    /// <summary>
    /// Bumped on every apply so clicking the same scene again re-runs it. The tray follows this
    /// value, not the active id, which only changes when the choice changes.
    /// </summary>
    public const string RequestKey = "SceneRequest";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public static List<Scene> Load()
    {
        var json = SettingsManager.Get(ScenesKey, "");
        if (string.IsNullOrWhiteSpace(json))
            return new List<Scene>();

        try
        {
            var scenes = JsonSerializer.Deserialize<List<Scene>>(json, JsonOptions);
            return Sanitize(scenes ?? new List<Scene>());
        }
        catch (JsonException ex)
        {
            Logger.Warn("Scenes: the saved list is not valid JSON; ignoring it.", ex);
            return new List<Scene>();
        }
    }

    public static void Save(IEnumerable<Scene> scenes)
    {
        var clean = Sanitize(scenes);
        SettingsManager.Save(ScenesKey, JsonSerializer.Serialize(clean, JsonOptions));

        // An active scene that was deleted leaves no id behind for the tray to chase.
        var active = SettingsManager.Get(ActiveKey, "");
        if (!string.IsNullOrEmpty(active) && clean.All(scene => scene.Id != active))
            SettingsManager.Save(ActiveKey, "");
    }

    public static string ActiveId => SettingsManager.Get(ActiveKey, "");

    /// <summary>The last apply request; it changes on every click, including a repeat of the same scene.</summary>
    public static string Request => SettingsManager.Get(RequestKey, "");

    public static Scene? Active => Load().FirstOrDefault(scene => scene.Id == ActiveId);

    public static void SetActive(string id)
    {
        SettingsManager.Save(ActiveKey, id ?? "");
        SettingsManager.Save(RequestKey, $"{id}|{Guid.NewGuid():n}");
    }

    public static List<Scene> Sanitize(IEnumerable<Scene> scenes)
    {
        var clean = new List<Scene>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var scene in scenes)
        {
            scene.Name = (scene.Name ?? "").Trim();
            if (scene.Name.Length == 0) continue;

            // A duplicate name is confusing on a card, not an error: keep the first.
            if (!names.Add(scene.Name)) continue;

            if (string.IsNullOrWhiteSpace(scene.Id)) scene.Id = Guid.NewGuid().ToString("n");
            if (!Enum.IsDefined(scene.Profile)) scene.Profile = PowerProfile.Performance;
            if (!Enum.IsDefined(scene.Fan) || scene.Fan == AppFanMode.Leave) scene.Fan = AppFanMode.Auto;

            scene.RefreshHz = scene.RefreshHz < 0 ? 0 : scene.RefreshHz;
            scene.Audio = (scene.Audio ?? "").Trim();

            clean.Add(scene);
            if (clean.Count >= 24) break;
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
                scene.SetRefresh,
                refresh = scene.SetRefresh ? (scene.RefreshAuto ? "auto" : scene.RefreshHz + " Hz") : null,
                scene.SetAudio,
                audio = scene.SetAudio ? scene.Audio : null
            }).ToList()
        };
    }
}
