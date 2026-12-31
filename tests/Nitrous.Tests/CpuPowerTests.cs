using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public sealed class CpuPowerTests
{
    // Fake device: frequency 1000 ticks/s, energy unit 2^-10 J (unit MSR exponent 10).
    private sealed class Fake
    {
        public static readonly CpuPowerSampler.Registers Intel = new(0x606, 0x611);

        public long Timestamp;
        public ulong? Unit = 10UL << 8;
        public ulong? Energy;
        public int Calls;
        public int UnitCalls;

        public CpuPowerSampler Sampler(CpuPowerSampler.Registers? registers = null) =>
            new(Read, () => Timestamp, 1000, registers ?? Intel);

        public CpuPowerSampler Sampler(bool installed) =>
            new(Read, () => Timestamp, 1000, Intel, () => installed);

        public CpuPowerSampler SamplerNullRegisters() =>
            new(Read, () => Timestamp, 1000, null);

        private ulong? Read(uint register)
        {
            Calls++;
            if (register == Intel.Unit) UnitCalls++;
            return register == Intel.Unit ? Unit : Energy;
        }
    }

    // --- RegistersFor ---

    // Vendor passed as int: CpuVendorKind is internal, public test methods cannot take it.
    [Theory]
    [InlineData((int)CpuVendorKind.Intel, 0, 0x606, 0x611)]
    [InlineData((int)CpuVendorKind.Intel, 6, 0x606, 0x611)]
    [InlineData((int)CpuVendorKind.Intel, 25, 0x606, 0x611)]
    [InlineData((int)CpuVendorKind.Amd, 23, 0xC0010299, 0xC001029B)]
    [InlineData((int)CpuVendorKind.Amd, 24, 0xC0010299, 0xC001029B)]
    [InlineData((int)CpuVendorKind.Amd, 25, 0xC0010299, 0xC001029B)]
    [InlineData((int)CpuVendorKind.Amd, 26, 0xC0010299, 0xC001029B)]
    public void RegistersForSupported(int vendor, int family, uint unit, uint energy) =>
        Assert.Equal(new CpuPowerSampler.Registers(unit, energy),
            CpuPowerSampler.RegistersFor((CpuVendorKind)vendor, family));

    [Theory]
    [InlineData((int)CpuVendorKind.Amd, 0)]
    [InlineData((int)CpuVendorKind.Amd, 22)]
    [InlineData((int)CpuVendorKind.Amd, 27)]
    [InlineData((int)CpuVendorKind.Amd, -1)]
    [InlineData((int)CpuVendorKind.Other, 0)]
    [InlineData((int)CpuVendorKind.Other, 25)]
    public void RegistersForUnsupported(int vendor, int family) =>
        Assert.Null(CpuPowerSampler.RegistersFor((CpuVendorKind)vendor, family));

    // --- EnergyUnitJoules ---

    [Fact]
    public void EnergyUnitExponent10() =>
        Assert.Equal(1.0 / 1024, CpuPowerSampler.EnergyUnitJoules(10UL << 8));

    [Fact]
    public void EnergyUnitExponent0() =>
        Assert.Equal(1.0, CpuPowerSampler.EnergyUnitJoules(0));

    [Fact]
    public void EnergyUnitIgnoresIrrelevantBits()
    {
        var noisy = (ulong.MaxValue & ~(0x1FUL << 8)) | (10UL << 8);
        Assert.Equal(1.0 / 1024, CpuPowerSampler.EnergyUnitJoules(noisy));
    }

    // --- Ctor validation ---

    [Fact]
    public void CtorRejectsBadArguments()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new CpuPowerSampler(null!, () => 0, 1000, Fake.Intel));
        Assert.Throws<ArgumentNullException>(() =>
            new CpuPowerSampler(_ => null, null!, 1000, Fake.Intel));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new CpuPowerSampler(_ => null, () => 0, 0, Fake.Intel));
    }

    // --- Sampler ---

    [Fact]
    public void FirstCallPrimesSecondComputes()
    {
        var fake = new Fake { Timestamp = 0, Energy = 0 };
        var sampler = fake.Sampler();

        Assert.False(sampler.TrySample(out _));

        fake.Timestamp = 2000; // 2 s
        fake.Energy = 2048;    // 2048 * (1/1024) J = 2 J over 2 s = 1 W
        Assert.True(sampler.TrySample(out var watts));
        Assert.Equal(1.0, watts);
    }

    [Fact]
    public void CounterWrapComputes()
    {
        var fake = new Fake { Timestamp = 0, Energy = uint.MaxValue - 511UL };
        var sampler = fake.Sampler();
        Assert.False(sampler.TrySample(out _));

        fake.Timestamp = 1000;
        fake.Energy = 512; // wrapped delta = 1024 -> 1 J over 1 s = 1 W
        Assert.True(sampler.TrySample(out var watts));
        Assert.Equal(1.0, watts);
    }

    [Fact]
    public void GapOver65SecondsReprimes()
    {
        var fake = new Fake { Timestamp = 0, Energy = 0 };
        var sampler = fake.Sampler();
        Assert.False(sampler.TrySample(out _));

        fake.Timestamp = 66_000;
        fake.Energy = 1024;
        Assert.False(sampler.TrySample(out _)); // re-primed, not a 66 s average

        fake.Timestamp = 67_000;
        fake.Energy = 1024 + 2048;
        Assert.True(sampler.TrySample(out var watts));
        Assert.Equal(2.0, watts);
    }

    [Fact]
    public void NonPositiveDtReprimes()
    {
        var fake = new Fake { Timestamp = 1000, Energy = 0 };
        var sampler = fake.Sampler();
        Assert.False(sampler.TrySample(out _));

        fake.Energy = 1024; // same timestamp: dt = 0
        Assert.False(sampler.TrySample(out _));

        fake.Timestamp = 2000;
        fake.Energy = 1024 + 2048;
        Assert.True(sampler.TrySample(out var watts));
        Assert.Equal(2.0, watts);
    }

    [Fact]
    public void Over2000WRejectedThenRecovers()
    {
        var fake = new Fake { Timestamp = 0, Energy = 0 };
        var sampler = fake.Sampler();
        Assert.False(sampler.TrySample(out _));

        fake.Timestamp = 1000;
        fake.Energy = 3_000_000; // ~2929 W: rejected, baseline updated to this read
        Assert.False(sampler.TrySample(out _));

        fake.Timestamp = 2000;
        fake.Energy = 3_000_000 + 2048;
        Assert.True(sampler.TrySample(out var watts));
        Assert.Equal(2.0, watts);
    }

    [Fact]
    public void EnergyNullPreservesBaseline()
    {
        var fake = new Fake { Timestamp = 0, Energy = 0 };
        var sampler = fake.Sampler();
        Assert.False(sampler.TrySample(out _));

        fake.Timestamp = 1000;
        fake.Energy = null;
        Assert.False(sampler.TrySample(out _));

        fake.Timestamp = 2000; // dt measured from the prime, not the failed read
        fake.Energy = 4096;    // 4 J over 2 s = 2 W
        Assert.True(sampler.TrySample(out var watts));
        Assert.Equal(2.0, watts);
    }

    [Fact]
    public void UnitNullLatchesUnavailable()
    {
        var fake = new Fake { Timestamp = 0, Energy = 0, Unit = null };
        var sampler = fake.Sampler();

        Assert.False(sampler.TrySample(out _));
        var callsAfterLatch = fake.Calls;

        fake.Unit = 10UL << 8; // even a now-readable unit must not be retried
        fake.Timestamp = 1000;
        fake.Energy = 1024;
        Assert.False(sampler.TrySample(out _));
        Assert.False(sampler.TrySample(out _));
        Assert.Equal(callsAfterLatch, fake.Calls);
    }

    [Fact]
    public void NullRegistersNeverReads()
    {
        var fake = new Fake();
        var sampler = fake.SamplerNullRegisters();

        Assert.False(sampler.TrySample(out _));
        Assert.Equal(0, fake.Calls);
    }

    [Fact]
    public void ResetPrimesAgain()
    {
        var fake = new Fake { Timestamp = 0, Energy = 0 };
        var sampler = fake.Sampler();
        Assert.False(sampler.TrySample(out _));

        fake.Timestamp = 1000;
        fake.Energy = 1024;
        Assert.True(sampler.TrySample(out _));

        sampler.Reset();

        fake.Timestamp = 2000;
        fake.Energy = 2048;
        Assert.False(sampler.TrySample(out _)); // primes again

        fake.Timestamp = 3000;
        fake.Energy = 2048 + 1024;
        Assert.True(sampler.TrySample(out var watts));
        Assert.Equal(1.0, watts);
    }

    [Fact]
    public void Upper32BitsOfEnergyIgnored()
    {
        var fake = new Fake { Timestamp = 0, Energy = 0xDEADBEEFUL << 32 };
        var sampler = fake.Sampler();
        Assert.False(sampler.TrySample(out _));

        fake.Timestamp = 1000;
        fake.Energy = (0x12345678UL << 32) | 2048;
        Assert.True(sampler.TrySample(out var watts));
        Assert.Equal(2.0, watts);
    }

    // --- Embedded resource ---

    [Fact]
    public void AmdFamily17ResourceEmbedded()
    {
        using var stream = typeof(PawnIo).Assembly.GetManifestResourceStream(
            "Nitrous.assets.pawnio.AMDFamily17.bin");
        Assert.NotNull(stream);
        Assert.True(stream!.Length > 0);
    }

    // --- Inline CPU limit parser ---

    [Theory]
    [InlineData("65", 10, 125, 65)]
    [InlineData("65 W", 10, 125, 65)]
    [InlineData(" 90a ", 10, 125, 90)]
    [InlineData("+45", 10, 125, 45)]
    [InlineData("5", 10, 125, 10)]
    [InlineData("999", 10, 125, 125)]
    public void TryParseLimitValue_ParsesAndClamps(string text, double min, double max, int expected)
    {
        Assert.True(Nitrous.Ui.CpuPowerLimitsSection.TryParseLimitValue(text, min, max, out var parsed));
        Assert.Equal(expected, parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("12.5")]
    [InlineData("W")]
    public void TryParseLimitValue_RejectsInvalid(string? text)
    {
        Assert.False(Nitrous.Ui.CpuPowerLimitsSection.TryParseLimitValue(text, 10, 125, out _));
    }

    [Fact]
    public void TryParseLimitValue_RejectsReversedRange()
    {
        Assert.False(Nitrous.Ui.CpuPowerLimitsSection.TryParseLimitValue("50", 100, 50, out _));
    }

    // --- Wrap-jump guard, unit-read backoff/latch, and per-instance CpuClock ---

    [Theory]
    [InlineData(10_001)]
    [InlineData(65_000)]
    public void GapOver10SecondsReprimes(int gapTicks)
    {
        var fake = new Fake { Timestamp = 0, Energy = 0 };
        var sampler = fake.Sampler(installed: false);
        Assert.False(sampler.TrySample(out _));

        fake.Timestamp = gapTicks;
        fake.Energy = 1024;
        Assert.False(sampler.TrySample(out _));

        fake.Timestamp = gapTicks + 1000;
        fake.Energy = 1024 + 2048;
        Assert.True(sampler.TrySample(out var watts));
        Assert.Equal(2.0, watts);
    }

    [Fact]
    public void GapExactly10SecondsStillSamples()
    {
        var fake = new Fake { Timestamp = 0, Energy = 0 };
        var sampler = fake.Sampler(installed: false);
        Assert.False(sampler.TrySample(out _));

        fake.Timestamp = 10_000;
        fake.Energy = 10_240;
        Assert.True(sampler.TrySample(out var watts));
        Assert.Equal(1.0, watts);
    }

    [Fact]
    public void UnitFailureWithPawnIoInstalledRetriesAfterBackoff()
    {
        var fake = new Fake { Timestamp = 0, Energy = 0, Unit = null };
        var sampler = fake.Sampler(installed: true);

        Assert.False(sampler.TrySample(out _));
        Assert.Equal(1, fake.UnitCalls);

        fake.Unit = 10UL << 8;
        fake.Timestamp = 1000;
        Assert.False(sampler.TrySample(out _));
        Assert.Equal(1, fake.UnitCalls);

        fake.Timestamp = 4999;
        Assert.False(sampler.TrySample(out _));
        Assert.Equal(1, fake.UnitCalls);

        fake.Timestamp = 5000;
        Assert.False(sampler.TrySample(out _));
        Assert.Equal(2, fake.UnitCalls);

        fake.Timestamp = 6000;
        fake.Energy = 1024;
        Assert.True(sampler.TrySample(out var watts));
        Assert.Equal(1.0, watts);
    }

    [Fact]
    public void UnitFailureWithoutPawnIoLatchesUntilReset()
    {
        var fake = new Fake { Timestamp = 0, Energy = 0, Unit = null };
        var sampler = fake.Sampler(installed: false);

        Assert.False(sampler.TrySample(out _));
        var callsAfterLatch = fake.Calls;

        fake.Unit = 10UL << 8;
        fake.Timestamp = 60_000;
        fake.Energy = 1024;
        Assert.False(sampler.TrySample(out _));
        Assert.Equal(callsAfterLatch, fake.Calls);

        sampler.Reset();

        Assert.False(sampler.TrySample(out _));
        Assert.True(fake.UnitCalls >= 2);

        fake.Timestamp = 61_000;
        fake.Energy = 1024 + 1024;
        Assert.True(sampler.TrySample(out var watts));
        Assert.Equal(1.0, watts);
    }

    [Fact]
    public void ResetClearsBackoffSoUnitRetryIsImmediate()
    {
        var fake = new Fake { Timestamp = 0, Energy = 0, Unit = null };
        var sampler = fake.Sampler(installed: true);
        Assert.False(sampler.TrySample(out _));
        Assert.Equal(1, fake.UnitCalls);

        fake.Unit = 10UL << 8;
        fake.Timestamp = 10;
        sampler.Reset();

        Assert.False(sampler.TrySample(out _));
        Assert.Equal(2, fake.UnitCalls);
    }

    [Fact]
    public void DisposingOneCpuClockDoesNotDisposeAnother()
    {
        var first = new CpuClock();
        var second = new CpuClock();
        try
        {
            var secondSupportedBefore = second.Supported;
            first.Dispose();
            Assert.False(first.Supported);
            Assert.False(first.TryRead(out _));
            Assert.Equal(secondSupportedBefore, second.Supported);

            second.Dispose();
            Assert.False(second.Supported);
            Assert.False(second.TryRead(out _));
        }
        finally
        {
            first.Dispose();
            second.Dispose();
        }
    }

    // --- CPU power cap, vendor, and AMD SMU layout ---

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
    [InlineData(true, false, true, false, 20, 65, true)]
    [InlineData(true, true, false, false, 20, 65, true)]
    [InlineData(true, true, true, false, 20, 65, false)]
    [InlineData(true, false, false, false, 65, 65, false)]
    [InlineData(true, false, false, false, 70, 65, false)]
    [InlineData(false, false, false, false, 20, 65, false)]
    [InlineData(true, false, false, true, 20, 65, false)]
    [InlineData(true, false, false, false, 20, null, false)]
    [InlineData(true, false, false, false, 20, 0, false)]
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

        Assert.Null(AmdSmuPowerLimit.Resolve(25, 33));
        Assert.Null(AmdSmuPowerLimit.Resolve(23, 113));
        Assert.Null(AmdSmuPowerLimit.Resolve(0, 0));
    }

    [Fact]
    public void AmdSmuPowerLimit_CurrentOffsets_MapsKnownVersionsAndRejectsUnknown()
    {
        Assert.Equal((0x28, 0x18), AmdSmuPowerLimit.CurrentOffsets(0x001E0005));
        Assert.Equal((0x30, 0x20), AmdSmuPowerLimit.CurrentOffsets(0x004C0009));
        Assert.Equal((-1, 0x30), AmdSmuPowerLimit.CurrentOffsets(0x005D0009));
        Assert.Equal((-1, 0x30), AmdSmuPowerLimit.CurrentOffsets(0x00650005));
        Assert.Equal((-1, 0x30), AmdSmuPowerLimit.CurrentOffsets(0x00650007));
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
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void CpuPowerCap_SkipAmdRestoreOnBattery_Table(
        bool online, bool hasStoredDcCeiling, bool expected)
    {
        Assert.Equal(expected, CpuPowerCap.SkipAmdRestoreOnBattery(online, hasStoredDcCeiling));
    }

    [Fact]
    public void CpuPowerCap_ClampAmdTargets_EnforcesStrictlyLowerOnlyAndStockRestore()
    {
        var ceiling = new CpuPowerCap.AmdCeiling(FastWatts: 54, SlowWatts: 45, StapmWatts: 35, EdcAmps: 110, TdcAmps: 75);

        var raised = CpuPowerCap.ClampAmdTargets(ceiling, pptWatts: 80, edcAmps: 150, tdcAmps: 90);
        Assert.Equal((54, 45, 35, 110, 75), raised);

        var lowered = CpuPowerCap.ClampAmdTargets(ceiling, pptWatts: 28, edcAmps: 80, tdcAmps: 50);
        Assert.Equal((28, 28, 28, 80, 50), lowered);

        var floored = CpuPowerCap.ClampAmdTargets(ceiling, pptWatts: 2, edcAmps: 2, tdcAmps: 2);
        Assert.Equal((CpuPowerCap.FloorWatts, CpuPowerCap.FloorWatts, CpuPowerCap.FloorWatts,
            CpuPowerCap.FloorAmps, CpuPowerCap.FloorAmps), floored);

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
