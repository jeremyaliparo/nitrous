using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public class KeyboardLightingReapplyTests
{
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public void ShouldReapplySavedPreset_RequiresControllerAndNoWorker(
        bool hasController, bool workerRunning, bool expected)
        => Assert.Equal(expected, LightingSync.ShouldReapplySavedPreset(hasController, workerRunning));

    [Theory]
    [InlineData(false, false, false, true, false)]
    [InlineData(true, true, false, true, false)]
    [InlineData(true, false, true, true, false)]
    [InlineData(true, false, false, false, false)]
    [InlineData(true, false, false, true, true)]
    public void ShouldRestoreBrightnessOnStartup_RequiresOptInNoControllerNoWorkerAndBrightness(
        bool enabled, bool hasController, bool workerRunning, bool brightnessAvailable, bool expected)
        => Assert.Equal(expected, LightingSync.ShouldRestoreBrightnessOnStartup(
            enabled, hasController, workerRunning, brightnessAvailable));
}
