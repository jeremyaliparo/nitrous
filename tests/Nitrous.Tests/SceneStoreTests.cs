using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Nitrous.Localization;
using Nitrous.Managers;
using Nitrous.Ui.Desktop.Pages;
using Xunit;

namespace Nitrous.Tests;

public sealed class SceneStoreTests
{
    private static List<Scene> SampleScenes() =>
    [
        new() { Id = "a", Name = "A" },
        new() { Id = "b", Name = "B" },
        new() { Id = "c", Name = "C" }
    ];

    // --- Boost name canonicalization ---

    [Fact]
    public void CanonicalBoostModeName_MapsKnownValueAndKeepsUnknownLabel()
    {
        Assert.Equal("Aggressive", CpuPowerManager.CanonicalBoostModeName(2, "Агрессивный"));
        Assert.Equal("Custom boost", CpuPowerManager.CanonicalBoostModeName(99, "Custom boost"));
    }

    [Fact]
    public void BoostModeDisplayName_LocalizesKnownValueFromStoredName()
    {
        Loc.UseLanguage("ru");
        try
        {
            var display = CpuPowerManager.BoostModeDisplayName(2, "Агрессивный");
            Assert.Equal(Loc.T("Aggressive"), display);
            Assert.NotEqual("Aggressive", display);
        }
        finally
        {
            Loc.UseLanguage("en");
        }
    }

    [Fact]
    public void Summary_UsesLocalizedBoostNameForKnownValue()
    {
        var scene = new Scene
        {
            Name = "Gaming",
            SetCpu = true,
            CpuBoost = 2,
            CpuBoostName = "Агрессивный"
        };

        Assert.Contains("CPU Aggressive", scene.Summary);
    }

    [Fact]
    public void Sanitize_CanonicalizesKnownValueAndKeepsUnknownLabel()
    {
        var scenes = SceneStore.Sanitize(
        [
            new Scene { Name = "Known", CpuBoost = 2, CpuBoostName = "Агрессивный" },
            new Scene { Name = "Unknown", CpuBoost = 99, CpuBoostName = "Custom boost" }
        ]);

        Assert.Equal("Aggressive", scenes.Single(scene => scene.Name == "Known").CpuBoostName);
        Assert.Equal("Custom boost", scenes.Single(scene => scene.Name == "Unknown").CpuBoostName);
    }

    [Fact]
    public void Sanitize_PreservesNegativeOffsetsAndFormatsCleanly()
    {
        var scenes = SceneStore.Sanitize(
        [
            new Scene
            {
                Id = "s1",
                Name = "Undervolt",
                SetGpu = true,
                GpuCore = -120,
                GpuMemory = -250,
                GpuThermal = 79,
                GpuClock = 1800
            },
            new Scene { Id = "s2", Name = "   " },
            new Scene { Id = "s1", Name = "Undervolt" }
        ]);

        var scene = Assert.Single(scenes);
        Assert.Equal(-120, scene.GpuCore);
        Assert.Equal(-250, scene.GpuMemory);
        Assert.Contains("GPU -120/-250", scene.Summary);
        Assert.DoesNotContain("+-", scene.Summary);
    }

    [Fact]
    public void Scene_FormatAmdCpuSummary_FormatsLimitsWithUnits()
    {
        Assert.Equal("35 W PPT · 60 A TDC", Scene.FormatAmdCpuSummary(35, 0, 60));
        Assert.Equal("45 W PPT · 90 A EDC · 65 A TDC", Scene.FormatAmdCpuSummary(45, 90, 65));
        Assert.Equal("", Scene.FormatAmdCpuSummary(0, 0, 0));
    }

    [Fact]
    public void SceneTuningText_Formatters_ShowInheritedBase()
    {
        Assert.Equal("35 W / 45 W", SceneTuningText.FormatIntelBase(new(35, 45), new(45, 65)));
        Assert.Equal("45 W / 65 W", SceneTuningText.FormatIntelBase(new(0, 0), new(45, 65)));
        Assert.Equal("the mode's own request", SceneTuningText.FormatIntelBase(new(0, 0), null));
        Assert.Equal("35 W PPT · 60 A TDC", SceneTuningText.FormatAmdBase(new(35, 0, 60), null));
        Assert.Equal("54 W PPT · 90 A EDC · 125 A TDC", SceneTuningText.FormatAmdBase(default, new(54, 45, 35, 90, 125)));
        Assert.Equal("stock, driver default", SceneTuningText.FormatGpuBase(0, 0, 0, 0));
        Assert.Equal("+100 / +50 MHz, 85 °C, 1500 MHz cap", SceneTuningText.FormatGpuBase(100, 50, 85, 1500));
    }

    // --- Starter name stability & descriptions ---

    [Fact]
    public void Defaults_AreEnglishUnderRussian()
    {
        Loc.UseLanguage("ru");
        try
        {
            var scenes = SceneStore.Defaults();
            Assert.Equal("Quiet occasion", scenes[0].Name);
            Assert.Equal("Daily occasion", scenes[1].Name);
            Assert.Equal("Gaming occasion", scenes[2].Name);
        }
        finally
        {
            Loc.UseLanguage("en");
        }
    }

    [Theory]
    [InlineData("quiet-occasion", "Тихий случай", "Quiet occasion")]
    [InlineData("daily-occasion", "Повседневный случай", "Daily occasion")]
    [InlineData("gaming-occasion", "Игровой случай", "Gaming occasion")]
    [InlineData("daily-occasion", "Daily", "Daily")]
    [InlineData("quiet-occasion", "Battery", "Battery")]
    [InlineData("custom-id", "Повседневный случай", "Повседневный случай")]
    public void RepairDefaultSceneName_MapsOnlySeededTranslations(string id, string name, string expected) =>
        Assert.Equal(expected, SceneStore.RepairDefaultSceneName(id, name));

    [Fact]
    public void Defaults_IncludeDescriptionsForAllStarterScenes()
    {
        var scenes = SceneStore.Defaults();

        Assert.Equal(3, scenes.Count);
        Assert.Equal(new[] { "quiet-occasion", "daily-occasion", "gaming-occasion" }, scenes.Select(s => s.Id));
        foreach (var scene in scenes)
        {
            Assert.False(string.IsNullOrWhiteSpace(scene.Description));
            Assert.NotEqual(scene.Name, scene.Description);
        }
    }

    [Fact]
    public void FillStarterDescriptions_FillsEmptyStarterDescriptions()
    {
        var scenes = SceneStore.Defaults();
        foreach (var scene in scenes) scene.Description = "";

        Assert.True(SceneStore.FillStarterDescriptions(scenes));

        foreach (var scene in scenes)
            Assert.Equal(SceneStore.Defaults().Single(s => s.Id == scene.Id).Description, scene.Description);
    }

    [Fact]
    public void FillStarterDescriptions_PreservesExistingAndReturnsFalseWhenUnchanged()
    {
        var custom = new List<Scene>
        {
            new() { Id = "quiet-occasion", Name = "Quiet occasion", Description = "My own words" }
        };

        Assert.False(SceneStore.FillStarterDescriptions(custom));
        Assert.Equal("My own words", custom[0].Description);
        Assert.False(SceneStore.FillStarterDescriptions(SceneStore.Defaults()));
    }

    [Fact]
    public void FillStarterDescriptions_IgnoresCustomIds()
    {
        var scenes = new List<Scene> { new() { Id = "custom-id", Name = "Custom", Description = "" } };

        Assert.False(SceneStore.FillStarterDescriptions(scenes));
        Assert.Equal("", scenes[0].Description);
    }

    [Fact]
    public void Load_MigratesStarterDescriptionsOnce()
    {
        var starter = new Scene { Id = "daily-occasion", Name = "Daily occasion", Description = "" };
        var options = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };
        var json = JsonSerializer.Serialize(new List<Scene> { starter }, options);
        var seed = new Dictionary<string, object?>
        {
            [SceneStore.ScenesKey] = json,
            ["ScenesSeeded"] = 1
        };

        using (SettingsManager.UseOverlay(seed))
        {
            var scenes = SceneStore.Load();

            var scene = Assert.Single(scenes);
            Assert.False(string.IsNullOrWhiteSpace(scene.Description));
            Assert.Equal(1, SettingsManager.Get("SceneDescriptionsRevision", 0));

            scene.Description = "";
            SceneStore.Save(scenes);

            var reloaded = Assert.Single(SceneStore.Load());
            Assert.Equal("", reloaded.Description);
            Assert.Equal(1, SettingsManager.Get("SceneDescriptionsRevision", 0));
        }
    }

    // --- Dangling IDs, cycling, and scene cap ---

    [Theory]
    [InlineData("gone", new[] { "a", "b" }, true)]
    [InlineData("a", new[] { "a", "b" }, false)]
    [InlineData("", new[] { "a" }, false)]
    [InlineData(null, new[] { "a" }, false)]
    public void IsDanglingAutoSwitchId_DetectsDeletedScene(string? stored, string[] ids, bool expected) =>
        Assert.Equal(expected, SceneStore.IsDanglingAutoSwitchId(stored, ids));

    [Fact]
    public void NextSceneId_EmptyList_ReturnsNull() =>
        Assert.Null(SceneStore.NextSceneId(new List<Scene>(), "a"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("missing")]
    public void NextSceneId_NoActiveOrMissingActive_ReturnsFirst(string? activeId) =>
        Assert.Equal("a", SceneStore.NextSceneId(SampleScenes(), activeId));

    [Fact]
    public void NextSceneId_AdvancesAndWraps()
    {
        Assert.Equal("c", SceneStore.NextSceneId(SampleScenes(), "b"));
        Assert.Equal("a", SceneStore.NextSceneId(SampleScenes(), "c"));
    }

    [Fact]
    public void NextSceneId_SingleScene_ReturnsItself()
    {
        var scenes = new List<Scene> { new() { Id = "only", Name = "Only" } };
        Assert.Equal("only", SceneStore.NextSceneId(scenes, "only"));
        Assert.Equal("only", SceneStore.NextSceneId(scenes, null));
    }

    [Fact]
    public void CanAdd_EnforcesCapForNewButAllowsEditingExisting()
    {
        Assert.Equal(24, SceneStore.MaxScenes);
        Assert.True(ScenesPage.CanCreateScene(SceneStore.MaxScenes - 1));
        Assert.False(ScenesPage.CanCreateScene(SceneStore.MaxScenes));
        Assert.False(ScenesPage.CanCreateScene(SceneStore.MaxScenes + 1));
        Assert.True(SceneStore.CanAdd(SceneStore.MaxScenes, editingExisting: true));
        Assert.False(SceneStore.CanAdd(SceneStore.MaxScenes, editingExisting: false));
        Assert.True(SceneStore.CanAdd(0, editingExisting: false));
    }
}
