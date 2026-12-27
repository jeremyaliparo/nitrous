using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public sealed class Wave3ManagersTests
{
    private static readonly GpuThermalTarget.Limits Limits = new(50, 85, 70);

    [Theory]
    [InlineData(40, 50)] // below Min rises to Min (Math.Min would have kept 40)
    [InlineData(50, 50)]
    [InlineData(65, 65)]
    [InlineData(85, 85)]
    [InlineData(95, 85)] // above Default falls to Default
    public void ClampTargetClampsSavedIntoDriverRange(int saved, int expected) =>
        Assert.Equal(expected, GpuThermalTarget.ClampTarget(saved, Limits));

    [Theory]
    [InlineData(null, true)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(55, false)]
    public void IsMissingGpuTempTreatsNullAndZeroAsMissing(int? gpuTemp, bool expected) =>
        Assert.Equal(expected, AcerWmiManager.IsMissingGpuTemp(gpuTemp));
}
