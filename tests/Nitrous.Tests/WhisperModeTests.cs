using Nitrous.Enums;
using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public class WhisperModeTests
{
    [Theory]
    [InlineData(PowerProfile.Quiet, true, true)]
    [InlineData(PowerProfile.Eco, true, true)]
    [InlineData(PowerProfile.Balanced, true, false)]
    [InlineData(PowerProfile.Performance, true, false)]
    [InlineData(PowerProfile.Turbo, true, false)]
    [InlineData(PowerProfile.Quiet, false, false)]
    [InlineData(PowerProfile.Eco, false, false)]
    [InlineData(PowerProfile.Balanced, false, false)]
    [InlineData(PowerProfile.Performance, false, false)]
    [InlineData(PowerProfile.Turbo, false, false)]
    public void IsActiveFor_GatesRequestOnQuietOrEco(PowerProfile mode, bool requested, bool expected)
        => Assert.Equal(expected, WhisperMode.IsActiveFor(mode, requested));

    [Theory]
    [InlineData(PowerProfile.Quiet, true, 1, false)]
    [InlineData(PowerProfile.Quiet, true, 0, false)]
    [InlineData(PowerProfile.Quiet, false, 1, false)]
    [InlineData(PowerProfile.Quiet, false, 0, false)]
    [InlineData(PowerProfile.Eco, true, 1, false)]
    [InlineData(PowerProfile.Eco, true, 0, false)]
    [InlineData(PowerProfile.Eco, false, 1, false)]
    [InlineData(PowerProfile.Eco, false, 0, false)]
    [InlineData(PowerProfile.Balanced, true, 1, true)]
    [InlineData(PowerProfile.Balanced, true, 0, false)]
    [InlineData(PowerProfile.Balanced, false, 1, false)]
    [InlineData(PowerProfile.Balanced, false, 0, false)]
    [InlineData(PowerProfile.Performance, true, 1, true)]
    [InlineData(PowerProfile.Performance, true, 0, false)]
    [InlineData(PowerProfile.Performance, false, 1, false)]
    [InlineData(PowerProfile.Performance, false, 0, false)]
    [InlineData(PowerProfile.Turbo, true, 1, true)]
    [InlineData(PowerProfile.Turbo, true, 0, false)]
    [InlineData(PowerProfile.Turbo, false, 1, false)]
    [InlineData(PowerProfile.Turbo, false, 0, false)]
    public void ShouldReleaseStale_OnlyReleasesWhenAwakeOutsideQuietOrEco(
        PowerProfile mode, bool gpuAwake, int storedWhisperActive, bool expected)
        => Assert.Equal(expected, WhisperMode.ShouldReleaseStale(mode, gpuAwake, storedWhisperActive));
}
