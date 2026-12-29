using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public sealed class GpuPowerSanitizeTests
{
    [Theory]
    [InlineData(0, 100, true, 0)]
    [InlineData(45.2, 100, true, 45.2)]
    [InlineData(150, 100, true, 150)]
    [InlineData(15823.8, 100, false, 0)]
    [InlineData(250, 100, false, 0)]
    [InlineData(1200, 0, false, 0)]
    [InlineData(-1, 100, false, 0)]
    public void Sanitize_AndPlausibility(double watts, double reference, bool plausible, double expected)
    {
        Assert.Equal(plausible, NvidiaGpuManager.IsPlausiblePowerDrawW(watts, reference));
        Assert.Equal(expected, NvidiaGpuManager.SanitizePowerDrawW(watts, reference));
    }

    [Fact]
    public void NonFinite_IsImplausible()
    {
        foreach (var watts in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            Assert.False(NvidiaGpuManager.IsPlausiblePowerDrawW(watts, 100));
            Assert.Equal(0, NvidiaGpuManager.SanitizePowerDrawW(watts, 100));
        }
    }
}
