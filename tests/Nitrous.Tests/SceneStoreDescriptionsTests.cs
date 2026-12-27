using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public sealed class SceneStoreDescriptionsTests
{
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
    public void FillStarterDescriptions_PreservesExistingDescription()
    {
        var scenes = new List<Scene>
        {
            new() { Id = "quiet-occasion", Name = "Quiet occasion", Description = "My own words" }
        };

        Assert.False(SceneStore.FillStarterDescriptions(scenes));
        Assert.Equal("My own words", scenes[0].Description);
    }

    [Theory]
    [InlineData("custom-id")]
    [InlineData("some-other-id")]
    public void FillStarterDescriptions_IgnoresCustomIds(string id)
    {
        var scenes = new List<Scene> { new() { Id = id, Name = "Custom", Description = "" } };

        Assert.False(SceneStore.FillStarterDescriptions(scenes));
        Assert.Equal("", scenes[0].Description);
    }

    [Fact]
    public void FillStarterDescriptions_ReturnsFalseWhenNothingChanges()
    {
        var scenes = SceneStore.Defaults();

        Assert.False(SceneStore.FillStarterDescriptions(scenes));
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
}
