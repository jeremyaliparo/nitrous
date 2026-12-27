using Nitrous.Managers;
using Nitrous.Ui;
using Nitrous.Ui.Controls;
using Nitrous.Ui.Desktop.Pages;
using Xunit;

namespace Nitrous.Tests;

public class LightPreviewSceneLimitTests
{
    // L07: a near-white/grey/black base has no hue for Neon to walk.
    [Theory]
    [InlineData(0.0, 1.0)]
    [InlineData(0.10, 0.50)]
    [InlineData(0.24, 0.0)]
    public void NeonPalette_LowSaturationForcesVivid(double saturation, double lightness)
    {
        Assert.Equal((0.85, 0.55), KeyboardPreviewControl.NeonPalette(saturation, lightness));
    }

    [Theory]
    [InlineData(0.25, 0.40)]
    [InlineData(0.80, 0.60)]
    public void NeonPalette_SaturatedKeepsBase(double saturation, double lightness)
    {
        Assert.Equal((saturation, lightness), KeyboardPreviewControl.NeonPalette(saturation, lightness));
    }

    // L08: the cap is enforced before Save() truncates, so no phantom scene.
    [Fact]
    public void SceneCap_Is24()
    {
        Assert.Equal(24, SceneStore.MaxScenes);
        Assert.True(ScenesPage.CanCreateScene(SceneStore.MaxScenes - 1));
        Assert.False(ScenesPage.CanCreateScene(SceneStore.MaxScenes));
        Assert.False(ScenesPage.CanCreateScene(SceneStore.MaxScenes + 1));
    }

    [Fact]
    public void CanAdd_ExistingSceneAlwaysAllowed()
    {
        Assert.True(SceneStore.CanAdd(SceneStore.MaxScenes, editingExisting: true));
        Assert.False(SceneStore.CanAdd(SceneStore.MaxScenes, editingExisting: false));
        Assert.True(SceneStore.CanAdd(0, editingExisting: false));
    }

    // M17: debounced auto-off re-arm predicate (Phase 1 LightingSection).
    [Fact]
    public void AutoOffRearm_RequiresAvailableTimeoutAndPositiveSeconds()
    {
        Assert.Equal(600, LightingSection.AutoOffRearmDelayMs);
        Assert.True(LightingSection.ShouldRearmAutoOff(timeoutAvailable: true, timeoutSeconds: 30));
        Assert.False(LightingSection.ShouldRearmAutoOff(timeoutAvailable: false, timeoutSeconds: 30));
        Assert.False(LightingSection.ShouldRearmAutoOff(timeoutAvailable: true, timeoutSeconds: 0));
        Assert.False(LightingSection.ShouldRearmAutoOff(timeoutAvailable: false, timeoutSeconds: 0));
    }
}
