using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public class HardwareSandboxWiringTests
{
    [Fact]
    public void Anv15_52_Wiring()
    {
        using var sandbox = HardwareSandbox.Use("anv15-52");

        Assert.Equal(CpuVendorKind.Intel, CpuVendor.Kind);
        Assert.False(PawnIo.HasAmdCpu);
        Assert.True(PawnIo.HasSupportedCpu);
        Assert.False(PawnIo.IsInstalled);
        Assert.Null(PawnIo.ReadMsr(0x610));

        var current = AcerCapabilitiesProvider.Current;
        Assert.Equal(HardwareSandbox.Profile.Model, current.Model);
        Assert.Equal((ushort?)1, current.Smbios.KeyboardColor);
        Assert.NotNull(current.EcHid);
        Assert.Equal(HardwareSandbox.Laptop.Capabilities, AcerCapabilitiesProvider.Refresh());
        Assert.Equal((ushort?)1, AcerSmbios.Read().KeyboardColor);
        AcerCapabilitiesProvider.Invalidate();
        Assert.True(HardwareSandbox.Active);

        Assert.False(KeyboardLighting.IsAvailable());
        Assert.Equal(AcerWmiManager.KeyboardBacklightPath.EcHid, AcerWmiManager.GetKeyboardBacklightPath());
        Assert.Equal((50, 60), AcerWmiManager.GetKeyboardBacklightTimeout());
        Assert.Null(AcerWmiManager.GetWmiKeyboardBacklight());
        Assert.Equal(new[] { 0, 25, 50, 75, 100 }, AcerWmiManager.KeyboardBrightnessLevels);
        Assert.Equal(AcerWmiManager.KeyboardBrightnessLevels, AcerWmiManager.LoadKeyboardBrightnessLevels());

        Assert.True(AcerWmiManager.SetKeyboardBacklightTimeout(300, null));
        Assert.Equal((50, 60), AcerWmiManager.GetKeyboardBacklightTimeout());

        Assert.True(AcerWmiManager.SetKeyboardBacklightTimeout(30, null));
        Assert.Equal(30, AcerWmiManager.GetKeyboardBacklightTimeout()?.TimeoutSeconds);

        Assert.True(AcerWmiManager.SetKeyboardBrightness(75));
        Assert.Null(AcerWmiManager.GetWindowsKeyLock());
        Assert.False(AcerWmiManager.SetWindowsKeyLock(true));
    }

    [Fact]
    public void An16s_61_Wiring()
    {
        using var sandbox = HardwareSandbox.Use("an16s-61");

        Assert.Equal(CpuVendorKind.Amd, CpuVendor.Kind);
        Assert.True(KeyboardLighting.IsAvailable());
        Assert.NotNull(AcerWmiManager.GetKeyboardBacklightTimeout());
        Assert.Equal(AcerWmiManager.KeyboardBacklightPath.EcHid, AcerWmiManager.GetKeyboardBacklightPath());
        Assert.False(AcerWmiManager.KeyboardBrightnessStepsReduced);
    }

    [Fact]
    public void Anv15_41_Wiring()
    {
        using var sandbox = HardwareSandbox.Use("anv15-41");

        Assert.Equal(CpuVendorKind.Amd, CpuVendor.Kind);
        Assert.False(KeyboardLighting.IsAvailable());
        Assert.Equal(AcerWmiManager.KeyboardBacklightPath.Wmi, AcerWmiManager.GetKeyboardBacklightPath());
        Assert.Equal(new[] { 0, 50, 100 }, AcerWmiManager.KeyboardBrightnessLevels);
        Assert.True(AcerWmiManager.KeyboardBrightnessStepsReduced);
        Assert.Null(AcerWmiManager.GetKeyboardBacklightTimeout());
        Assert.Equal((100, 0), AcerWmiManager.GetWmiKeyboardBacklight());
        Assert.Null(AcerWmiManager.GetKeyboardAutoOff());
        Assert.Null(AcerCapabilitiesProvider.CachedAdapterStatus);
    }

    [Fact]
    public void Anv16_41_Wiring()
    {
        using var sandbox = HardwareSandbox.Use("anv16-41");

        Assert.Equal(CpuVendorKind.Amd, CpuVendor.Kind);
        Assert.Equal(AcerWmiManager.KeyboardBacklightPath.Wmi, AcerWmiManager.GetKeyboardBacklightPath());
        Assert.False(KeyboardLighting.IsAvailable());
        Assert.Equal(5, AcerWmiManager.KeyboardBrightnessLevels.Count);
        Assert.Equal((100, 0), AcerWmiManager.GetWmiKeyboardBacklight());
    }

    [Fact]
    public void DisposingScope_ClearsActive()
    {
        using (HardwareSandbox.Use("anv15-52")) { }
        Assert.False(HardwareSandbox.Active);
    }
}
