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
}
