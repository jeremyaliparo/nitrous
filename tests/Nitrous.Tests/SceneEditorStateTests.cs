using Nitrous.Ui.Desktop.Pages;
using Xunit;

namespace Nitrous.Tests;

public sealed class SceneEditorStateTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void EditorActionsEnabled_IsDirtyOrUnsaved(bool dirty, bool unsaved, bool expected) =>
        Assert.Equal(expected, ScenesPage.EditorActionsEnabled(dirty, unsaved));

    [Fact]
    public void IsUnsavedScene_TrueWhenEditingIdNotInSavedIds() =>
        Assert.True(ScenesPage.IsUnsavedScene("new-id", new[] { "saved-1", "saved-2" }));

    [Fact]
    public void IsUnsavedScene_FalseWhenSavedOrNull()
    {
        Assert.False(ScenesPage.IsUnsavedScene("saved-1", new[] { "saved-1", "saved-2" }));
        Assert.False(ScenesPage.IsUnsavedScene(null, new[] { "saved-1" }));
    }

    [Fact]
    public void ShouldRebaseline_OnlyWhenNotWasDirty()
    {
        Assert.True(ScenesPage.ShouldRebaseline(wasDirty: false));
        Assert.False(ScenesPage.ShouldRebaseline(wasDirty: true));
    }
}
