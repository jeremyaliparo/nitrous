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
}
