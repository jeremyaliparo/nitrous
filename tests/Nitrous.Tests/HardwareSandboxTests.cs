using System.Collections.Generic;
using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public class HardwareSandboxTests
{
    [Fact]
    public void AllProfiles_LoadWithExpectedShape()
    {
        Assert.Contains("anv15-52", HardwareSandbox.AvailableProfiles);
        Assert.Contains("an16s-61", HardwareSandbox.AvailableProfiles);
        Assert.Contains("anv15-41", HardwareSandbox.AvailableProfiles);
        Assert.Contains("anv16-41", HardwareSandbox.AvailableProfiles);

        var anv1552 = new VirtualLaptop(LaptopProfiles.Load("anv15-52"));
        Assert.Equal(CpuVendorKind.Intel, anv1552.CpuVendor);
        Assert.True(anv1552.CpuSupported);
        Assert.Equal(AcerWmiManager.KeyboardBacklightPath.EcHid, anv1552.BrightnessPath);
        Assert.Equal(new[] { 0, 25, 50, 75, 100 }, anv1552.BrightnessLevels);
        Assert.False(anv1552.LightingAvailable);
        Assert.NotNull(anv1552.EcHid);
        Assert.Equal((ushort?)1, anv1552.EcHid!.Adapter);

        var an16 = new VirtualLaptop(LaptopProfiles.Load("an16s-61"));
        Assert.Equal(CpuVendorKind.Amd, an16.CpuVendor);
        Assert.Equal(AcerWmiManager.KeyboardBacklightPath.EcHid, an16.BrightnessPath);
        Assert.True(an16.LightingAvailable);
        Assert.True(an16.Profile.Keyboard.Zoned);

        var anv1541 = new VirtualLaptop(LaptopProfiles.Load("anv15-41"));
        Assert.Equal(CpuVendorKind.Amd, anv1541.CpuVendor);
        Assert.Equal(AcerWmiManager.KeyboardBacklightPath.Wmi, anv1541.BrightnessPath);
        Assert.Equal(new[] { 0, 50, 100 }, anv1541.BrightnessLevels);
        Assert.Null(anv1541.ReadKeyboardTimeout());
        Assert.Null(anv1541.EcHid);

        var anv1641 = new VirtualLaptop(LaptopProfiles.Load("anv16-41"));
        Assert.Equal(CpuVendorKind.Amd, anv1641.CpuVendor);
        Assert.Equal(AcerWmiManager.KeyboardBacklightPath.Wmi, anv1641.BrightnessPath);
        Assert.Equal(new[] { 0, 25, 50, 75, 100 }, anv1641.BrightnessLevels);
        Assert.Null(anv1641.EcHid);
    }

    [Fact]
    public void UnknownProfile_Throws()
    {
        Assert.Throws<System.ArgumentException>(() => LaptopProfiles.Load("no-such-profile"));
    }

    [Fact]
    public void Anv15_52_VirtualTimeoutSemantics()
    {
        var laptop = new VirtualLaptop(LaptopProfiles.Load("anv15-52"));
        Assert.Equal((50, 60), laptop.ReadKeyboardTimeout());

        Assert.True(laptop.WriteKeyboardTimeout(300, null));
        Assert.Equal((50, 60), laptop.ReadKeyboardTimeout());

        Assert.True(laptop.WriteKeyboardTimeout(30, null));
        Assert.Equal((50, 30), laptop.ReadKeyboardTimeout());

        Assert.False(laptop.WriteKeyboardTimeout(999, null));
        Assert.Equal((50, 30), laptop.ReadKeyboardTimeout());

        Assert.NotEmpty(laptop.Writes);

        // Brightness supplied with an accepted timeout updates brightness too.
        Assert.True(laptop.WriteKeyboardTimeout(0, 75));
        Assert.Equal((75, 0), laptop.ReadKeyboardTimeout());
    }

    [Fact]
    public void SettingsOverlay_IsolatedAndSuppressWritesDoesNotBlock()
    {
        const string uniqueKey = "__nitrous_sandbox_overlay_test__";
        var before = SettingsManager.Get(uniqueKey, -1);

        SettingsManager.SuppressWrites = true;
        try
        {
            using (HardwareSandbox.Use("anv15-52", new Dictionary<string, object?> { ["KbBacklightTimeout"] = 60 }))
            {
                Assert.True(HardwareSandbox.Active);
                Assert.Equal("anv15-52", HardwareSandbox.Profile.Id);
                Assert.Equal(60, SettingsManager.Get<int>("KbBacklightTimeout", -1));
                Assert.True(SettingsManager.TryGet<int>("KbBacklightTimeout", out var seeded));
                Assert.Equal(60, seeded);
                // Missing key never falls back to registry while overlay is active.
                Assert.False(SettingsManager.TryGet<int>(uniqueKey, out _));

                Assert.True(SettingsManager.TrySave("KbBacklightTimeout", 30));
                Assert.Equal(30, SettingsManager.Get<int>("KbBacklightTimeout", -1));

                SettingsManager.Save("SandboxKey", 7);
                Assert.Contains("SandboxKey", SettingsManager.GetValueNames());
                Assert.Equal(7, SettingsManager.GetAllValues()["SandboxKey"]);

                SettingsManager.Delete("KbBacklightTimeout");
                Assert.False(SettingsManager.TryGet<int>("KbBacklightTimeout", out _));
                Assert.Equal(-1, SettingsManager.Get<int>("KbBacklightTimeout", -1));

                // Nested overlay restores the outer one on dispose.
                using (HardwareSandbox.Use("an16s-61", new Dictionary<string, object?> { ["KbBacklightTimeout"] = 300 }))
                {
                    Assert.Equal("an16s-61", HardwareSandbox.Profile.Id);
                    Assert.Equal(300, SettingsManager.Get<int>("KbBacklightTimeout", -1));
                }
                Assert.Equal("anv15-52", HardwareSandbox.Profile.Id);
                Assert.False(SettingsManager.TryGet<int>("KbBacklightTimeout", out _));
                Assert.Equal(7, SettingsManager.Get<int>("SandboxKey", -1));
            }

            Assert.False(HardwareSandbox.Active);
            Assert.Throws<System.InvalidOperationException>(() => _ = HardwareSandbox.Laptop);
            // Registry behaviour unchanged: the unique key was never written.
            Assert.Equal(before, SettingsManager.Get(uniqueKey, -1));
            Assert.Equal(-1, before);
        }
        finally
        {
            SettingsManager.SuppressWrites = true;
        }
    }
}
