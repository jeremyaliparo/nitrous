using System.Collections.Generic;
using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public sealed class HardwareSandboxTests
{
    [Fact]
    public void AvailableProfiles_ContainsAllCommittedModels()
    {
        Assert.Contains("anv15-52", HardwareSandbox.AvailableProfiles);
        Assert.Contains("an16s-61", HardwareSandbox.AvailableProfiles);
        Assert.Contains("anv15-41", HardwareSandbox.AvailableProfiles);
        Assert.Contains("anv16-41", HardwareSandbox.AvailableProfiles);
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
        var afterInvalidate = AcerCapabilitiesProvider.Current;
        Assert.Equal(HardwareSandbox.Profile.Model, afterInvalidate.Model);
        Assert.NotNull(afterInvalidate.EcHid);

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
        Assert.True(HardwareSandbox.Profile.Keyboard.Zoned);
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
        Assert.Equal(new[] { 0, 25, 50, 75, 100 }, AcerWmiManager.KeyboardBrightnessLevels);
        Assert.Equal((100, 0), AcerWmiManager.GetWmiKeyboardBacklight());
    }

    [Fact]
    public void SuppressWrites_BlocksRegistryWrites()
    {
        var prevSuppress = SettingsManager.SuppressWrites;
        SettingsManager.SuppressWrites = true;
        try
        {
            const string key = "__nitrous_suppressed_test__";
            Assert.True(SettingsManager.TrySave(key, 1));
            Assert.False(SettingsManager.TryGet<int>(key, out _));
            Assert.Equal(-1, SettingsManager.Get<int>(key, -1));

            var ex = Record.Exception(() => SettingsManager.Delete(key));
            Assert.Null(ex);
        }
        finally
        {
            SettingsManager.SuppressWrites = prevSuppress;
        }
    }

    [Fact]
    public void SettingsOverlay_IsolatedAndSuppressWritesDoesNotBlock()
    {
        const string uniqueKey = "__nitrous_sandbox_overlay_test__";
        var before = SettingsManager.Get(uniqueKey, -1);
        var prevSuppress = SettingsManager.SuppressWrites;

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
                Assert.False(SettingsManager.TryGet<int>(uniqueKey, out _));

                Assert.True(SettingsManager.TrySave("KbBacklightTimeout", 30));
                Assert.Equal(30, SettingsManager.Get<int>("KbBacklightTimeout", -1));

                SettingsManager.Save("SandboxKey", 7);
                Assert.Contains("SandboxKey", SettingsManager.GetValueNames());
                Assert.Equal(7, SettingsManager.GetAllValues()["SandboxKey"]);

                SettingsManager.Delete("KbBacklightTimeout");
                Assert.False(SettingsManager.TryGet<int>("KbBacklightTimeout", out _));
                Assert.Equal(-1, SettingsManager.Get<int>("KbBacklightTimeout", -1));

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
            Assert.Equal(before, SettingsManager.Get(uniqueKey, -1));
            Assert.Equal(-1, before);
        }
        finally
        {
            SettingsManager.SuppressWrites = prevSuppress;
        }
    }
}
