using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Nitrous.Diagnostics;
using Nitrous.Enums;
using Nitrous.Helpers;
using Nitrous.Managers;
using Nitrous.Mvvm;
using Nitrous.Ui;
using Xunit;

namespace Nitrous.Tests;

public sealed class AuditRegressionTests
{
    [Fact]
    public void PropVariant_Is24BytesOn64Bit()
    {
        if (Environment.Is64BitProcess)
            Assert.Equal(24, Marshal.SizeOf<PropVariant>());
    }

    [Theory]
    [InlineData("https://github.com/jeremyaliparo/nitrous/releases/tag/v0.22.1", true)]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset/foo", true)]
    [InlineData("https://release-assets.githubusercontent.com/github-production-release-asset/foo", true)]
    [InlineData("http://github.com/jeremyaliparo/nitrous", false)]
    [InlineData("https://github.com:8443/jeremyaliparo/nitrous", false)]
    [InlineData("https://evil.example.com/Nitrous.exe", false)]
    [InlineData("file:///C:/Windows/System32/cmd.exe", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void UpdateManager_IsTrustedUrl_EnforcesHttpsGitHubHosts(string? url, bool expected)
    {
        Assert.Equal(expected, UpdateManager.IsTrustedUrl(url));
    }

    [Theory]
    [InlineData("v0.22.1", 0, 22, 1, false)]
    [InlineData("0.23.0-test.8", 0, 23, 0, true)]
    [InlineData("1.2.3", 1, 2, 3, false)]
    public void UpdateManager_TryParseTag_ParsesCoreAndPrerelease(
        string tag, int major, int minor, int build, bool prerelease)
    {
        Assert.True(UpdateManager.TryParseTag(tag, out var version, out var isPrerelease));
        Assert.Equal(new Version(major, minor, build), version);
        Assert.Equal(prerelease, isPrerelease);
    }

    [Fact]
    public void AcerWmiProtocol_BitPackingMatchesContract()
    {
        Assert.Equal(0x02UL | (2UL << 8), AcerWmiProtocol.GpuMuxPayload(2));
        Assert.Equal(0x07UL | (1UL << 16), AcerWmiProtocol.CoolBoostWrite(true));
        Assert.Equal(0x07UL, AcerWmiProtocol.CoolBoostWrite(false));
        Assert.Equal(0x10UL | (1UL << 48), AcerWmiProtocol.LcdOverdrivePayload(true));
        Assert.True(AcerWmiProtocol.LcdOverdriveOn(1UL << 48));
        Assert.False(AcerWmiProtocol.LcdOverdriveOn(0UL));
        Assert.True(AcerWmiProtocol.LcdOverdriveSupported(0UL));
        Assert.True(AcerWmiProtocol.LcdOverdriveSupported(1UL << 48));
        Assert.False(AcerWmiProtocol.LcdOverdriveSupported(0xFFUL << 48));

        var rgb = AcerWmiProtocol.KeyboardZoneColor(3, 0x12, 0x34, 0x56);
        Assert.Equal(0x04UL, rgb & 0xFF);
        Assert.Equal((0x12, 0x34, 0x56), AcerWmiProtocol.KeyboardZoneAnswer(rgb));

        Assert.Equal(0x04UL | (0x0FUL << 8) | (20UL << 16), AcerWmiProtocol.UsbChargingPayload(true, 20));
        Assert.Equal(0x04UL | (0x1FUL << 8) | (10UL << 16), AcerWmiProtocol.UsbChargingPayload(false, 10));
        Assert.Equal(0x0BUL | ((ulong)PowerProfile.Performance << 8), AcerWmiProtocol.PowerModePayload(PowerProfile.Performance));
        Assert.Equal(1UL | (75UL << 8), AcerWmiProtocol.FanSpeedPayload(AcerWmiProtocol.CpuFanDevice, 75));
    }

    [Fact]
    public void AcerWmiManager_ModeWriteAccepted_UsesFirmwareStatus()
    {
        Assert.True(AcerWmiManager.ModeWriteAccepted(null));
        Assert.True(AcerWmiManager.ModeWriteAccepted(0));
        Assert.True(AcerWmiManager.ModeWriteAccepted(8));
        Assert.True(AcerWmiManager.ModeWriteAccepted(0x100));
        Assert.False(AcerWmiManager.ModeWriteAccepted(0xE1));
        Assert.False(AcerWmiManager.ModeWriteAccepted(0xFF));
        Assert.True(AcerWmiManager.ModeWriteAccepted(0x0108));
    }

    [Fact]
    public void BootLogo_MiscReplyValue_RequiresZeroStatus()
    {
        Assert.Null(BootLogo.MiscReplyValue(null));
        Assert.Null(BootLogo.MiscReplyValue(1));
        Assert.Null(BootLogo.MiscReplyValue(0x001));
        Assert.Null(BootLogo.MiscReplyValue(0xE1));
        Assert.Equal(0, BootLogo.MiscReplyValue(0));
        Assert.Equal(1, BootLogo.MiscReplyValue(0x100));
    }

    [Fact]
    public void BootLogo_MiscWriteAccepted_UsesFirmwareStatus()
    {
        Assert.True(BootLogo.MiscWriteAccepted(0));
        Assert.True(BootLogo.MiscWriteAccepted(8));
        Assert.True(BootLogo.MiscWriteAccepted(0x100));
        Assert.False(BootLogo.MiscWriteAccepted(null));
        Assert.False(BootLogo.MiscWriteAccepted(0x1));
        Assert.False(BootLogo.MiscWriteAccepted(0xE1));
    }

    [Fact]
    public void AcerCapabilities_ResolveBaselineProfiles_Status1IsConfigurationOnly()
    {
        var result = AcerCapabilitiesProvider.ResolveBaselineProfiles(
            Array.Empty<PowerProfile>(), 1, hasModeGetSetMethods: true);
        Assert.Equal(
            new[] { PowerProfile.Quiet, PowerProfile.Balanced, PowerProfile.Performance },
            result.Profiles);
        Assert.True(result.ConfigurationOnly);
    }

    [Fact]
    public void AcerCapabilities_ResolveBaselineProfiles_ListedProfilesAreUnchanged()
    {
        var listed = new[]
        {
            PowerProfile.Quiet, PowerProfile.Balanced, PowerProfile.Performance, PowerProfile.Eco
        };
        var result = AcerCapabilitiesProvider.ResolveBaselineProfiles(
            listed, 0x5300, hasModeGetSetMethods: true);
        Assert.Equal(listed, result.Profiles);
        Assert.False(result.ConfigurationOnly);
    }

    [Fact]
    public void AcerCapabilities_ResolveBaselineProfiles_NoAnswerUsesBaseline()
    {
        var result = AcerCapabilitiesProvider.ResolveBaselineProfiles(
            Array.Empty<PowerProfile>(), null, hasModeGetSetMethods: true);
        Assert.Equal(
            new[] { PowerProfile.Quiet, PowerProfile.Balanced, PowerProfile.Performance },
            result.Profiles);
        Assert.False(result.ConfigurationOnly);
    }

    [Fact]
    public void AcerCapabilities_ResolveBaselineProfiles_Status0UsesBaseline()
    {
        var result = AcerCapabilitiesProvider.ResolveBaselineProfiles(
            Array.Empty<PowerProfile>(), 0, hasModeGetSetMethods: true);
        Assert.Equal(
            new[] { PowerProfile.Quiet, PowerProfile.Balanced, PowerProfile.Performance },
            result.Profiles);
        Assert.False(result.ConfigurationOnly);
    }

    [Fact]
    public void AcerCapabilities_ResolveBaselineProfiles_MissingMethodsIsEmpty()
    {
        var result = AcerCapabilitiesProvider.ResolveBaselineProfiles(
            Array.Empty<PowerProfile>(), 1, hasModeGetSetMethods: false);
        Assert.Empty(result.Profiles);
        Assert.False(result.ConfigurationOnly);
    }

    [Theory]
    [InlineData(true, 4, 10.0, 115.0, true)]    // 100 W USB-C PD brick
    [InlineData(true, 1, 10.0, 115.0, false)]   // barrel adapter, normal status
    [InlineData(false, 4, 10.0, 115.0, false)]  // on battery
    [InlineData(true, 4, 80.0, 115.0, false)]   // weak flag but the normal budget
    [InlineData(true, null, 10.0, 115.0, false)]
    [InlineData(true, 4, 10.0, 0.0, false)]     // no constraint reported
    [InlineData(true, 6, 10.0, 115.0, true)]    // only bit0 matters (5 has bit0 set, so it is not weak)
    public void DashboardViewModel_ChargerLimitsDevice(bool online, int? adapter, double enforced, double max, bool expected) =>
        Assert.Equal(expected, DashboardViewModel.ChargerLimitsDevice(online, adapter, enforced, max));

    [Theory]
    [InlineData(-10, 1)]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(65, 65)]
    [InlineData(150, 100)]
    public void FanSafety_Clamp_EnforcesBounds(int input, int expected)
    {
        Assert.Equal(expected, FanSafety.Clamp(input));
    }

    [Fact]
    public void FanRampState_HoldsThenRampsAndOverridesAt90C()
    {
        var ramp = new FanRampState();
        var t0 = new DateTime(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);

        Assert.Equal(80, ramp.Next(80, 75, 10, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), t0));
        Assert.Equal(80, ramp.Next(40, 75, 10, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), t0.AddSeconds(1)));
        Assert.Equal(80, ramp.Next(40, 75, 10, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), t0.AddSeconds(3)));
        Assert.Equal(70, ramp.Next(40, 75, 10, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), t0.AddSeconds(4)));
        Assert.Equal(40, ramp.Next(40, 90, 10, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), t0.AddSeconds(5)));
    }

    [Fact]
    public void CpuPowerCap_ShouldWrite_ProtectsAgainstDips()
    {
        var now = new CpuPowerCap.Limits(30, 45);
        var askDipped = new CpuPowerCap.Limits(25, 40);
        var askMatch = new CpuPowerCap.Limits(30, 45);
        var desiredLower = new CpuPowerCap.Limits(25, 40);
        var desiredHigher = new CpuPowerCap.Limits(35, 50);

        Assert.False(CpuPowerCap.ShouldWrite(now, now, now, modeChanged: false));
        Assert.True(CpuPowerCap.ShouldWrite(now, askDipped, desiredLower, modeChanged: true));
        Assert.True(CpuPowerCap.ShouldWrite(now, askDipped, desiredHigher, modeChanged: false));
        Assert.False(CpuPowerCap.ShouldWrite(now, askDipped, desiredLower, modeChanged: false));
        Assert.True(CpuPowerCap.ShouldWrite(now, askMatch, desiredLower, modeChanged: false));
    }

    [Theory]
    [InlineData(true, false, true, false, 20, 65, true)]   // tuning off ignores saved flag
    [InlineData(true, true, false, false, 20, 65, true)]   // tuning on, no saved cap
    [InlineData(true, true, true, false, 20, 65, false)]   // tuning on, saved cap owns the write
    [InlineData(true, false, false, false, 65, 65, false)] // live at ceiling
    [InlineData(true, false, false, false, 70, 65, false)] // live above ceiling
    [InlineData(false, false, false, false, 20, 65, false)] // on battery
    [InlineData(true, false, false, true, 20, 65, false)]  // weak adapter
    [InlineData(true, false, false, false, 20, null, false)] // no ceiling known
    [InlineData(true, false, false, false, 20, 0, false)]  // zero ceiling
    public void CpuPowerCap_ShouldRestoreAcCeiling_Table(
        bool isOnline, bool tuningEnabled, bool hasSavedCap, bool weakAdapter,
        int livePptWatts, int? ceilingPptWatts, bool expected)
    {
        Assert.Equal(expected, CpuPowerCap.ShouldRestoreAcCeiling(
            isOnline, tuningEnabled, hasSavedCap, weakAdapter, livePptWatts, ceilingPptWatts));
    }

    [Theory]
    [InlineData("AMD64 Family 26 Model 96 Stepping 0", 26, 96)]
    [InlineData("Intel64 Family 6 Model 186 Stepping 2", 6, 186)]
    [InlineData("unknown", 0, 0)]
    [InlineData(null, 0, 0)]
    public void CpuVendor_ParseIdentifier_ParsesFamilyAndModel(string? identifier, int family, int model)
    {
        Assert.Equal((family, model), CpuVendor.ParseIdentifier(identifier));
    }

    [Fact]
    public void AmdSmuPowerLimit_Resolve_MapsSupportedChipsAndRejectsUnsupported()
    {
        var krackan = AmdSmuPowerLimit.Resolve(26, 96);
        Assert.NotNull(krackan);
        Assert.Contains("Krackan Point", krackan!.Name);
        Assert.Equal(0x3B10928u, krackan.Mp1.Message);

        var hawk = AmdSmuPowerLimit.Resolve(25, 117);
        Assert.NotNull(hawk);
        Assert.Contains("Hawk Point", hawk!.Name);

        Assert.Null(AmdSmuPowerLimit.Resolve(25, 33)); // Vermeer desktop without APU messages
        Assert.Null(AmdSmuPowerLimit.Resolve(23, 113)); // Matisse
        Assert.Null(AmdSmuPowerLimit.Resolve(0, 0));
    }

    [Fact]
    public void AmdSmuPowerLimit_CurrentOffsets_MapsKnownVersionsAndRejectsUnknown()
    {
        Assert.Equal((0x28, 0x18), AmdSmuPowerLimit.CurrentOffsets(0x001E0005));
        Assert.Equal((0x30, 0x20), AmdSmuPowerLimit.CurrentOffsets(0x004C0009));
        Assert.Equal((-1, 0x30), AmdSmuPowerLimit.CurrentOffsets(0x005D0009));
        Assert.Equal((-1, 0x30), AmdSmuPowerLimit.CurrentOffsets(0x00650005));
        Assert.Equal((-1, 0x30), AmdSmuPowerLimit.CurrentOffsets(0x00650007)); // AN16S-61 probe: TDC 90 A at 0x30
        Assert.Equal((-1, -1), AmdSmuPowerLimit.CurrentOffsets(0x99999999));
    }

    private static float[] AnSixtyOneDump()
    {
        var f = new float[256];
        void Set(int offset, float value) => f[offset / 4] = value;
        Set(0x00, 124.95f); Set(0x04, 15.8f); Set(0x08, 125f); Set(0x0C, 24.7f);
        Set(0x10, 70f); Set(0x14, 16.69f); Set(0x18, 41f);
        Set(0x30, 90f); Set(0x34, 16.66f); Set(0x38, 30f); Set(0x3C, 2.29f);
        Set(0x40, 100f); Set(0x44, 72.02f); Set(0x48, 100f); Set(0x4C, 60.02f);
        Set(0x50, 53f); Set(0x54, 40.51f); Set(0x58, 53f); Set(0x5C, 40.74f);
        return f;
    }

    [Fact]
    public void AmdSmuPowerLimit_ResolveCurrentLayout_VerifiesThenProbesAndRejectsImplausible()
    {
        var dump = AnSixtyOneDump();
        Assert.Equal((-1, 0x30, AmdSmuPowerLimit.CurrentLayoutSource.Verified),
            AmdSmuPowerLimit.ResolveCurrentLayout(0x00650007, dump));
        Assert.Equal((-1, 0x30, AmdSmuPowerLimit.CurrentLayoutSource.Probed),
            AmdSmuPowerLimit.ResolveCurrentLayout(0x00650009, dump));

        var fractional = AnSixtyOneDump();
        fractional[0x30 / 4] = 55.3f;
        Assert.Equal((-1, -1, AmdSmuPowerLimit.CurrentLayoutSource.Probed),
            AmdSmuPowerLimit.ResolveCurrentLayout(0x00650009, fractional));

        var marker = AnSixtyOneDump();
        marker[0x24 / 4] = 12f;
        Assert.Equal((-1, -1, AmdSmuPowerLimit.CurrentLayoutSource.Probed),
            AmdSmuPowerLimit.ResolveCurrentLayout(0x00650009, marker));

        var phoenix = new float[256];
        phoenix[0x20 / 4] = 80f; phoenix[0x24 / 4] = 20f;
        phoenix[0x30 / 4] = 120f; phoenix[0x34 / 4] = 30f;
        Assert.Equal((0x30, 0x20, AmdSmuPowerLimit.CurrentLayoutSource.Probed),
            AmdSmuPowerLimit.ResolveCurrentLayout(0x004C000A, phoenix));
        phoenix[0x30 / 4] = 60f;
        Assert.Equal((-1, -1, AmdSmuPowerLimit.CurrentLayoutSource.Probed),
            AmdSmuPowerLimit.ResolveCurrentLayout(0x004C000A, phoenix));

        var raphael = new float[256];
        raphael[0x20 / 4] = 150f; raphael[0x24 / 4] = 40f;
        Assert.Equal((-1, 0x20, AmdSmuPowerLimit.CurrentLayoutSource.Verified),
            AmdSmuPowerLimit.ResolveCurrentLayout(0x00540208, raphael));

        Assert.Equal((-1, -1, AmdSmuPowerLimit.CurrentLayoutSource.Unknown),
            AmdSmuPowerLimit.ResolveCurrentLayout(0x00770001, dump));
        Assert.Equal((0x28, 0x18), AmdSmuPowerLimit.FamilyOffsets(0x001E0099));
        Assert.Equal((-1, -1), AmdSmuPowerLimit.FamilyOffsets(0x00770001));
    }

    [Theory]
    [InlineData(true, false, false)]   // AC: restore the recorded stock table
    [InlineData(true, true, false)]    // AC with DC ceiling: still restore the recorded stock table
    [InlineData(false, true, false)]   // battery with stored DC ceiling: ResetAmd
    [InlineData(false, false, true)]   // battery without stored DC ceiling: skip
    public void CpuPowerCap_SkipAmdRestoreOnBattery_Table(
        bool online, bool hasStoredDcCeiling, bool expected)
    {
        Assert.Equal(expected, CpuPowerCap.SkipAmdRestoreOnBattery(online, hasStoredDcCeiling));
    }

    [Fact]
    public void CpuPowerCap_ClampAmdTargets_EnforcesStrictlyLowerOnlyAndStockRestore()
    {
        var ceiling = new CpuPowerCap.AmdCeiling(FastWatts: 54, SlowWatts: 45, StapmWatts: 35, EdcAmps: 110, TdcAmps: 75);

        // Attempting to raise above ceiling clamps each field strictly to its own firmware ceiling.
        var raised = CpuPowerCap.ClampAmdTargets(ceiling, pptWatts: 80, edcAmps: 150, tdcAmps: 90);
        Assert.Equal((54, 45, 35, 110, 75), raised);

        // Lowering PPT clamps Slow/STAPM below their own ceilings without ever raising them.
        var lowered = CpuPowerCap.ClampAmdTargets(ceiling, pptWatts: 28, edcAmps: 80, tdcAmps: 50);
        Assert.Equal((28, 28, 28, 80, 50), lowered);

        // Below usability floor clamps up to floor.
        var floored = CpuPowerCap.ClampAmdTargets(ceiling, pptWatts: 2, edcAmps: 2, tdcAmps: 2);
        Assert.Equal((CpuPowerCap.FloorWatts, CpuPowerCap.FloorWatts, CpuPowerCap.FloorWatts,
            CpuPowerCap.FloorAmps, CpuPowerCap.FloorAmps), floored);

        // Null means restore to each field's firmware ceiling; unexposed currents stay null.
        var noEdcCeiling = new CpuPowerCap.AmdCeiling(54, 45, 35, EdcAmps: 0, TdcAmps: 75);
        var restored = CpuPowerCap.ClampAmdTargets(noEdcCeiling, null, null, null);
        Assert.Equal((54, 45, 35, null, 75), restored);
    }

    [Fact]
    public void CpuPowerCap_ParseAmdKeys_RoundTripsAndRejectsMalformed()
    {
        Assert.Equal(new CpuPowerCap.AmdLimits(35, 90, 60), CpuPowerCap.ParseAmdLimits("35,90,60"));
        Assert.Null(CpuPowerCap.ParseAmdLimits("35,90"));
        Assert.Null(CpuPowerCap.ParseAmdLimits("bad,data,here"));

        Assert.Equal(new CpuPowerCap.AmdCeiling(54, 45, 35, 0, 75), CpuPowerCap.ParseAmdCeiling("54,45,35,0,75"));
        Assert.Null(CpuPowerCap.ParseAmdCeiling("0,45,35,0,75"));
        Assert.Null(CpuPowerCap.ParseAmdCeiling("54,45"));
    }

    [Fact]
    public void Scene_FormatAmdCpuSummary_FormatsLimitsWithUnits()
    {
        Assert.Equal("35 W PPT · 60 A TDC", Scene.FormatAmdCpuSummary(35, 0, 60));
        Assert.Equal("45 W PPT · 90 A EDC · 65 A TDC", Scene.FormatAmdCpuSummary(45, 90, 65));
        Assert.Equal("", Scene.FormatAmdCpuSummary(0, 0, 0));
    }

    [Fact]
    public void SceneStore_Sanitize_PreservesNegativeOffsetsAndFormatsCleanly()
    {
        var scenes = SceneStore.Sanitize(
        [
            new Scene
            {
                Id = "s1",
                Name = "Undervolt",
                SetGpu = true,
                GpuCore = -120,
                GpuMemory = -250,
                GpuThermal = 79,
                GpuClock = 1800
            },
            new Scene { Id = "s2", Name = "   " },
            new Scene { Id = "s1", Name = "Undervolt" }
        ]);

        var scene = Assert.Single(scenes);
        Assert.Equal(-120, scene.GpuCore);
        Assert.Equal(-250, scene.GpuMemory);
        Assert.Contains("GPU -120/-250", scene.Summary);
        Assert.DoesNotContain("+-", scene.Summary);
    }

    [Fact]
    public void DiagnosticsRedactor_RedactsSensitiveTokens()
    {
        var input = @"C:\Users\Alice\AppData\Local\Nitrous ip=192.168.1.42 mac=AA:BB:CC:DD:EE:FF " +
                    "sid=S-1-5-21-100-200-300-1001 mail=user@example.com ipv6=2001:0db8:85a3::8a2e:0370:7334";

        var redacted = DiagnosticsRedactor.Redact(input);

        Assert.DoesNotContain("Alice", redacted, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("192.168.1.42", redacted);
        Assert.DoesNotContain("AA:BB:CC:DD:EE:FF", redacted);
        Assert.DoesNotContain("S-1-5-21-100-200-300-1001", redacted);
        Assert.DoesNotContain("user@example.com", redacted);
        Assert.Contains("<ip>", redacted);
        Assert.Contains("<mac>", redacted);
        Assert.Contains("<sid>", redacted);
        Assert.Contains("<email>", redacted);
        Assert.Contains("<ipv6>", redacted);
    }

    [Fact]
    public void ProcessEventWatcher_BuildWqlQuery_EscapesBackslashesAndQuotes()
    {
        var wql = ProcessEventWatcher.BuildWqlQuery("Win32_ProcessStartTrace", [@"dir\my'app.exe"]);
        Assert.Equal(@"SELECT * FROM Win32_ProcessStartTrace WHERE ProcessName = 'dir\\my\'app.exe'", wql);
    }

    [Fact]
    public void MonitorOverlayPreferences_RoundTripsMetricsAndCreatesSafeFont()
    {
        var all = MonitorMetric.CpuTemp | MonitorMetric.CpuLoad | MonitorMetric.GpuTemp | MonitorMetric.PowerMode;
        var serialized = MonitorOverlayPreferences.SerializeMetrics(all);
        Assert.Equal(all, MonitorOverlayPreferences.ParseMetrics(serialized));

        using var font = MonitorOverlayPreferences.CreateSafeFont("NonExistentFontFamily_XYZ_123", 12f, FontStyle.Bold);
        Assert.NotNull(font);
        Assert.Equal("Segoe UI", font.FontFamily.Name);
    }

    [Fact]
    public void HardwareOverlayForm_RenderPreview_SupportsAllDesignsAndLayouts()
    {
        var metrics = MonitorMetric.CpuTemp | MonitorMetric.CpuLoad | MonitorMetric.GpuTemp |
                      MonitorMetric.GpuLoad | MonitorMetric.Ram | MonitorMetric.Battery | MonitorMetric.PowerMode;

        foreach (var design in Enum.GetValues<OverlayDesign>())
        {
            foreach (var layout in Enum.GetValues<OverlayLayout>())
            {
                using var bmp = HardwareOverlayForm.RenderPreview(
                    design, layout, OverlayThemeMode.Dark, MonitorOverlayPreferences.FontAuto,
                    100, 85, metrics, thermalColor: true, scale: 1f);
                Assert.True(bmp.Width >= 16);
                Assert.True(bmp.Height >= 16);
            }
        }
    }

    [Fact]
    public void HardwareOverlayForm_RenderPreviewResult_ScalesAppliesThermalAndHandlesAllMetrics()
    {
        var allMetrics = Enum.GetValues<MonitorMetric>()
            .Aggregate(MonitorMetric.None, (acc, flag) => acc | flag);

        MonitorOverlayConfig MakeConfig(
            OverlayDesign design,
            OverlayLayout layout,
            int sizePercent,
            bool thermalColor,
            MonitorMetric metrics) => new(
            Enabled: true,
            Design: design,
            Layout: layout,
            Position: "Top left",
            SizePercent: sizePercent,
            OpacityPercent: 85,
            ThemeMode: OverlayThemeMode.Dark,
            FontChoice: MonitorOverlayPreferences.FontAuto,
            IntervalMs: 1000,
            ThermalColor: thermalColor,
            Metrics: metrics);

        // Size 150% renders strictly larger logical dimensions than 80%.
        using (var small = HardwareOverlayForm.RenderPreviewResult(
                   MakeConfig(OverlayDesign.Pill, OverlayLayout.Horizontal, 80, true, MonitorMetric.CpuTemp | MonitorMetric.GpuLoad), 2f))
        using (var large = HardwareOverlayForm.RenderPreviewResult(
                   MakeConfig(OverlayDesign.Pill, OverlayLayout.Horizontal, 150, true, MonitorMetric.CpuTemp | MonitorMetric.GpuLoad), 2f))
        {
            Assert.True(large.LogicalWidth > small.LogicalWidth);
            Assert.True(large.LogicalHeight > small.LogicalHeight);
            Assert.Equal(Math.Max(1, (int)Math.Round(small.Bitmap.Width / 2f)), small.LogicalWidth);
            Assert.Equal(Math.Max(1, (int)Math.Round(large.Bitmap.Height / 2f)), large.LogicalHeight);
        }

        // Thermal alerts change rendered pixels (82°C CPU temp / 81% GPU load exceed warn threshold).
        using (var on = HardwareOverlayForm.RenderPreviewResult(
                   MakeConfig(OverlayDesign.Nitro, OverlayLayout.Horizontal, 100, true, MonitorMetric.CpuTemp | MonitorMetric.GpuLoad), 1f))
        using (var off = HardwareOverlayForm.RenderPreviewResult(
                   MakeConfig(OverlayDesign.Nitro, OverlayLayout.Horizontal, 100, false, MonitorMetric.CpuTemp | MonitorMetric.GpuLoad), 1f))
        {
            Assert.Equal(on.Bitmap.Width, off.Bitmap.Width);
            Assert.Equal(on.Bitmap.Height, off.Bitmap.Height);
            var differs = false;
            for (var y = 0; y < on.Bitmap.Height && !differs; y++)
            {
                for (var x = 0; x < on.Bitmap.Width; x++)
                {
                    if (on.Bitmap.GetPixel(x, y) != off.Bitmap.GetPixel(x, y))
                    {
                        differs = true;
                        break;
                    }
                }
            }
            Assert.True(differs);
        }

        // All 18 metrics render cleanly across every design and layout.
        foreach (var design in Enum.GetValues<OverlayDesign>())
        {
            foreach (var layout in Enum.GetValues<OverlayLayout>())
            {
                using var full = HardwareOverlayForm.RenderPreviewResult(
                    MakeConfig(design, layout, 100, true, allMetrics), 1f);
                Assert.True(full.LogicalWidth >= 16);
                Assert.True(full.LogicalHeight >= 16);
            }
        }

        // MonitorMetric.None renders the real fallback indicator.
        using (var empty = HardwareOverlayForm.RenderPreviewResult(
                   MakeConfig(OverlayDesign.Card, OverlayLayout.Horizontal, 100, true, MonitorMetric.None), 1f))
        {
            Assert.True(empty.LogicalWidth >= 16);
            Assert.True(empty.LogicalHeight >= 16);
        }
    }

    [Fact]
    public async Task ActionDebouncer_CoalescesAndFlushesCleanly()
    {
        using var debouncer = new ActionDebouncer();
        var count = 0;
        var lastValue = 0;

        debouncer.Debounce(40, () => { Interlocked.Increment(ref count); lastValue = 1; });
        debouncer.Debounce(40, () => { Interlocked.Increment(ref count); lastValue = 2; });
        debouncer.Debounce(40, () => { Interlocked.Increment(ref count); lastValue = 3; });

        await Task.Delay(150);
        Assert.Equal(1, count);
        Assert.Equal(3, lastValue);

        // Verify a second debounced batch also fires (reused timer).
        debouncer.Debounce(40, () => { Interlocked.Increment(ref count); lastValue = 4; });
        await Task.Delay(150);
        Assert.Equal(2, count);
        Assert.Equal(4, lastValue);

        debouncer.Debounce(5000, () => { Interlocked.Increment(ref count); lastValue = 99; });
        debouncer.Flush();
        Assert.Equal(3, count);
        Assert.Equal(99, lastValue);
    }

    [Fact]
    public void SpectrumAnalyzer_RespondsToLowFrequencySineWave()
    {
        var analyzer = new LightingSync.SpectrumAnalyzer();
        var samples = new float[LightingSync.SpectrumAnalyzer.Size];
        const int sampleRate = 48000;
        for (var i = 0; i < samples.Length; i++)
            samples[i] = 0.5f * MathF.Sin(2f * MathF.PI * 100f * i / sampleRate);

        var levels = new int[4];
        analyzer.Analyze(samples, sampleRate, sensitivity: 5, ceiling: 100, levels);

        Assert.True(levels[0] > 0);
        Assert.True(levels[0] > levels[3]);
        Assert.True(analyzer.Bass > 0f);
    }

    [Fact]
    public void CrossProcessSignal_NotifiesReceiver()
    {
        var name = $@"Local\Nitrous.Test.{Guid.NewGuid():N}";
        using var receiver = CrossProcessSignal.CreateReceiver(name, "Test");
        Assert.False(receiver.WaitOne(0));

        CrossProcessSignal.Notify(name, "Test", "failed");
        Assert.True(receiver.WaitOne(1000));
    }

    [Fact]
    public async Task OverlayTelemetrySampler_ConcurrentSamplesDoNotThrowOrCorrupt()
    {
        var sampler = new OverlayTelemetrySampler();
        using var gpu = new NvidiaGpuManager();
        var mask = MonitorMetric.CpuLoad | MonitorMetric.Ram | MonitorMetric.Battery | MonitorMetric.PowerMode;

        var tasks = new Task<OverlayTelemetrySnapshot>[6];
        for (var i = 0; i < tasks.Length; i++)
            tasks[i] = sampler.SampleAsync(mask, gpu, PowerProfile.Balanced, CancellationToken.None);

        var snapshots = await Task.WhenAll(tasks);
        foreach (var snapshot in snapshots)
        {
            Assert.Equal(PowerProfile.Balanced, snapshot.Profile);
            Assert.True(snapshot.RamTotalGb > 0);
            Assert.InRange(snapshot.RamPercent, 0, 100);
        }

        sampler.Reset();
    }

    [Fact]
    public void GpuPowerState_Query_DoesNotThrow()
    {
        var state = GpuPowerState.Query();
        Assert.True(Enum.IsDefined(state));
    }

    [Fact]
    public void SystemInfoManager_BatteryIoctlMatchesWmi()
    {
        var ioctl = SystemInfoManager.ReadBatteryPowerClassDriver();
        var wmi = SystemInfoManager.ReadBatteryPowerWmi();

        if (ioctl is not null)
        {
            Assert.Equal(wmi.PowerOnline, ioctl.PowerOnline);
            Assert.Equal(wmi.Charging, ioctl.Charging);
            Assert.Equal(wmi.Discharging, ioctl.Discharging);
            Assert.True(ioctl.VoltageMv >= 0);
            Assert.True(ioctl.ChargeRateMw >= 0);
            Assert.True(ioctl.DischargeRateMw >= 0);
        }
    }

    [Fact]
    public void AcerWmiManager_CrossProcessMutex_FailsClosedOnTimeout()
    {
        var name = $@"Local\NitrousTestWmi_{Guid.NewGuid():N}";
        using var mutex = new Mutex(false, name);
        using var held = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);

        var holder = new Thread(() =>
        {
            Assert.True(mutex.WaitOne(TimeSpan.FromSeconds(2)));
            try
            {
                held.Set();
                release.Wait(TimeSpan.FromSeconds(5));
            }
            finally
            {
                mutex.ReleaseMutex();
            }
        }) { IsBackground = true };
        holder.Start();

        Assert.True(held.Wait(TimeSpan.FromSeconds(2)));

        var ranWhileHeld = false;
        var acquiredWhileHeld = AcerWmiManager.TryWithCrossProcessMutex(
            mutex,
            TimeSpan.FromMilliseconds(50),
            () => { ranWhileHeld = true; });

        Assert.False(acquiredWhileHeld);
        Assert.False(ranWhileHeld);

        release.Set();
        Assert.True(holder.Join(TimeSpan.FromSeconds(2)));

        var ranAfterRelease = false;
        var acquiredAfterRelease = AcerWmiManager.TryWithCrossProcessMutex(
            mutex,
            TimeSpan.FromSeconds(1),
            () => { ranAfterRelease = true; });

        Assert.True(acquiredAfterRelease);
        Assert.True(ranAfterRelease);
    }

    [Fact]
    public void AcerWmiManager_CrossProcessMutex_RecoversFromAbandonedMutex()
    {
        var name = $@"Local\NitrousTestWmi_{Guid.NewGuid():N}";
        using var mutex = new Mutex(false, name);

        var abandoner = new Thread(() =>
        {
            Assert.True(mutex.WaitOne(TimeSpan.FromSeconds(2)));
            // Deliberately exit without calling ReleaseMutex() to abandon it.
        }) { IsBackground = true };
        abandoner.Start();
        Assert.True(abandoner.Join(TimeSpan.FromSeconds(2)));

        var ranFirst = false;
        var recovered = AcerWmiManager.TryWithCrossProcessMutex(
            mutex,
            TimeSpan.FromSeconds(1),
            () => { ranFirst = true; });

        Assert.True(recovered);
        Assert.True(ranFirst);

        // Confirm the helper released the recovered mutex cleanly on exit.
        var ranSecond = false;
        var reacquired = false;
        var checker = new Thread(() =>
        {
            reacquired = AcerWmiManager.TryWithCrossProcessMutex(
                mutex,
                TimeSpan.FromMilliseconds(200),
                () => { ranSecond = true; });
        }) { IsBackground = true };
        checker.Start();
        Assert.True(checker.Join(TimeSpan.FromSeconds(2)));

        Assert.True(reacquired);
        Assert.True(ranSecond);
    }

    [Fact]
    public void AcerWmiManager_CrossProcessMutex_SupportsReentrantNestingAndReleasesCleanly()
    {
        var name = $@"Local\NitrousTestWmi_{Guid.NewGuid():N}";
        using var mutex = new Mutex(false, name);

        var outerRan = false;
        var innerRan = false;
        var outerOk = AcerWmiManager.TryWithCrossProcessMutex(mutex, TimeSpan.FromSeconds(1), () =>
        {
            outerRan = true;
            var innerOk = AcerWmiManager.TryWithCrossProcessMutex(mutex, TimeSpan.FromMilliseconds(50), () =>
            {
                innerRan = true;
            });
            Assert.True(innerOk);
        });

        Assert.True(outerOk);
        Assert.True(outerRan);
        Assert.True(innerRan);

        // Confirm the outer scope released the mutex completely so another thread can acquire it.
        var otherThreadAcquired = false;
        var checker = new Thread(() =>
        {
            otherThreadAcquired = AcerWmiManager.TryWithCrossProcessMutex(
                mutex,
                TimeSpan.FromMilliseconds(200),
                () => { });
        }) { IsBackground = true };
        checker.Start();
        Assert.True(checker.Join(TimeSpan.FromSeconds(2)));

        Assert.True(otherThreadAcquired);
    }

    [Fact]
    public void SceneTuningText_Formatters_ShowInheritedBase()
    {
        Assert.Equal("35 W / 45 W", SceneTuningText.FormatIntelBase(new(35, 45), new(45, 65)));
        Assert.Equal("45 W / 65 W", SceneTuningText.FormatIntelBase(new(0, 0), new(45, 65)));
        Assert.Equal("the mode's own request", SceneTuningText.FormatIntelBase(new(0, 0), null));
        Assert.Equal("35 W PPT · 60 A TDC", SceneTuningText.FormatAmdBase(new(35, 0, 60), null));
        Assert.Equal("54 W PPT · 90 A EDC · 125 A TDC", SceneTuningText.FormatAmdBase(default, new(54, 45, 35, 90, 125)));
        Assert.Equal("stock, driver default", SceneTuningText.FormatGpuBase(0, 0, 0, 0));
        Assert.Equal("+100 / +50 MHz, 85 °C, 1500 MHz cap", SceneTuningText.FormatGpuBase(100, 50, 85, 1500));
    }

    [Fact]
    public void FansLockedForMode_OnlyEcoLocksFans()
    {
        Assert.False(AcerWmiManager.FansLockedForMode(PowerProfile.Quiet));
        Assert.True(AcerWmiManager.FansLockedForMode(PowerProfile.Eco));
        Assert.False(AcerWmiManager.FansLockedForMode(PowerProfile.Balanced));
        Assert.False(AcerWmiManager.FansLockedForMode(PowerProfile.Performance));
    }

    [Fact]
    public void CpuPowerCap_SeedCeiling_PrefersKnownThenStoredThenOriginal()
    {
        var original = new CpuPowerCap.AmdCeiling(65, 54, 65, 140, 70);
        var stored = new CpuPowerCap.AmdCeiling(54, 45, 35, 90, 75);
        Assert.Equal(stored, CpuPowerCap.SeedCeiling(default, stored, original));
        Assert.Equal(original, CpuPowerCap.SeedCeiling(default, null, original));
        Assert.Equal(default, CpuPowerCap.SeedCeiling(default, null, null));
        Assert.Equal(new CpuPowerCap.AmdCeiling(45, 40, 35, 90, 70),
            CpuPowerCap.SeedCeiling(new CpuPowerCap.AmdCeiling(45, 40, 35, 90, 70), stored, original));
    }
}
