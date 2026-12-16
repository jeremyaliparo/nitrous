using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public class GpuMuxTests
{
    [Fact]
    public void AutomaticMask_WithUnknownDds_HidesBiosMux()
        => Assert.True(GpuMux.AdvancedOptimusControls(new GpuMuxState(7, 3), null));

    [Fact]
    public void AutomaticMask_WithDdsSupported_HidesBiosMux()
        => Assert.True(GpuMux.AdvancedOptimusControls(new GpuMuxState(7, 3), true));

    [Fact]
    public void AutomaticMask_WithDdsFalse_KeepsBiosMux()
        => Assert.False(GpuMux.AdvancedOptimusControls(new GpuMuxState(7, 3), false));

    [Fact]
    public void NoAutomaticMask_WithUnknownDds_KeepsBiosMux()
        => Assert.False(GpuMux.AdvancedOptimusControls(new GpuMuxState(3, 1), null));

    [Fact]
    public void NoAutomaticMask_WithDdsFalse_KeepsBiosMux()
        => Assert.False(GpuMux.AdvancedOptimusControls(new GpuMuxState(3, 1), false));

    [Fact]
    public void NoAutomaticMask_WithDdsSupported_HidesBiosMux()
        => Assert.True(GpuMux.AdvancedOptimusControls(new GpuMuxState(3, 1), true));

    [Fact]
    public void UnsupportedState_WithUnknownDds_KeepsBiosMux()
        => Assert.False(GpuMux.AdvancedOptimusControls(new GpuMuxState(3, 0xFF), null));
}
