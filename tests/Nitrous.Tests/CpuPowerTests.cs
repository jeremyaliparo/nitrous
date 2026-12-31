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

        public CpuPowerSampler Sampler(CpuPowerSampler.Registers? registers = null) =>
            new(Read, () => Timestamp, 1000, registers ?? Intel);

        public CpuPowerSampler SamplerNullRegisters() =>
            new(Read, () => Timestamp, 1000, null);

        private ulong? Read(uint register)
        {
            Calls++;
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
}
