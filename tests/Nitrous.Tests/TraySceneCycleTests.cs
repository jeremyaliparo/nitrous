using System.Collections.Generic;
using Nitrous.Managers;
using Nitrous.Ui;
using Xunit;

namespace Nitrous.Tests;

public sealed class TraySceneCycleTests
{
    private static List<Scene> Scenes() =>
    [
        new() { Id = "a", Name = "A" },
        new() { Id = "b", Name = "B" },
        new() { Id = "c", Name = "C" }
    ];

    [Fact]
    public void EmptyList_ReturnsNull()
    {
        Assert.Null(SceneStore.NextSceneId(new List<Scene>(), "a"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("missing")]
    public void NoActiveOrMissingActive_ReturnsFirst(string? activeId)
    {
        Assert.Equal("a", SceneStore.NextSceneId(Scenes(), activeId));
    }

    [Fact]
    public void MiddleActive_ReturnsNext()
    {
        Assert.Equal("c", SceneStore.NextSceneId(Scenes(), "b"));
    }

    [Fact]
    public void LastActive_WrapsToFirst()
    {
        Assert.Equal("a", SceneStore.NextSceneId(Scenes(), "c"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void DeletedScene_OnlyAfterStartupAndNoApply(string? activeId)
    {
        Assert.True(TrayApplication.ShouldEndDeletedScene(true, false, false, activeId));
    }

    [Fact]
    public void DeletedScene_NotBeforeStartupApplyDone()
    {
        Assert.False(TrayApplication.ShouldEndDeletedScene(false, false, false, ""));
    }

    [Fact]
    public void DeletedScene_NotWhileBaseApplying()
    {
        Assert.False(TrayApplication.ShouldEndDeletedScene(true, true, false, ""));
    }

    [Fact]
    public void DeletedScene_NotWhileSceneApplying()
    {
        Assert.False(TrayApplication.ShouldEndDeletedScene(true, false, true, ""));
    }

    [Fact]
    public void DeletedScene_NotWhenSceneActive()
    {
        Assert.False(TrayApplication.ShouldEndDeletedScene(true, false, false, "scene-id"));
    }

    [Fact]
    public void SingleScene_ReturnsItself()
    {
        var scenes = new List<Scene> { new() { Id = "only", Name = "Only" } };
        Assert.Equal("only", SceneStore.NextSceneId(scenes, "only"));
        Assert.Equal("only", SceneStore.NextSceneId(scenes, null));
    }
}
