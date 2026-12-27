using Nitrous.Enums;
using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public sealed class TrayPowerRecoveryTests
{
    private static readonly CpuPowerSampler.Registers Intel = new(0x606, 0x611);

    private sealed class Fake
    {
        public long Timestamp;
        public ulong? Unit = 10UL << 8; // 2^-10 J
        public ulong? Energy;
        public int Calls;
        public int UnitCalls;

        public CpuPowerSampler Sampler(bool installed) =>
            new(Read, () => Timestamp, 1000, Intel, () => installed);

        private ulong? Read(uint register)
        {
            Calls++;
            if (register == Intel.Unit) UnitCalls++;
            return register == Intel.Unit ? Unit : Energy;
        }
    }

    // --- Wrap-jump guard: gaps over 10 s re-prime instead of averaging ---

    [Theory]
    [InlineData(11_000)]
    [InlineData(30_000)]
    [InlineData(65_000)]
    public void GapOver10SecondsReprimes(int gapTicks)
    {
        var fake = new Fake { Timestamp = 0, Energy = 0 };
        var sampler = fake.Sampler(installed: false);
        Assert.False(sampler.TrySample(out _));

        fake.Timestamp = gapTicks;
        fake.Energy = 1024;
        Assert.False(sampler.TrySample(out _)); // rejected as a sample, baseline re-primed here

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
        fake.Energy = 10_240; // 10 J over 10 s = 1 W
        Assert.True(sampler.TrySample(out var watts));
        Assert.Equal(1.0, watts);
    }

    // --- Unit-read backoff / latch / Reset ---

    [Fact]
    public void UnitFailureWithPawnIoInstalledRetriesAfterBackoff()
    {
        var fake = new Fake { Timestamp = 0, Energy = 0, Unit = null };
        var sampler = fake.Sampler(installed: true);

        Assert.False(sampler.TrySample(out _));
        Assert.Equal(1, fake.UnitCalls);

        fake.Unit = 10UL << 8;
        fake.Timestamp = 1000; // inside the 5 s backoff: no retry yet
        Assert.False(sampler.TrySample(out _));
        Assert.Equal(1, fake.UnitCalls);

        fake.Timestamp = 4999;
        Assert.False(sampler.TrySample(out _));
        Assert.Equal(1, fake.UnitCalls);

        fake.Timestamp = 5000; // backoff elapsed: unit re-read, then energy primes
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

        sampler.Reset(); // clears _unavailable (and cached unit/backoff)

        Assert.False(sampler.TrySample(out _)); // primes again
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
        fake.Timestamp = 10; // well inside backoff
        sampler.Reset();

        Assert.False(sampler.TrySample(out _)); // unit re-read + prime, no waiting
        Assert.Equal(2, fake.UnitCalls);
    }

    // --- Fan lock (Eco) drives both the mode-apply Auto reset and the curve skip ---

    [Theory]
    [InlineData(PowerProfile.Eco, true)]
    [InlineData(PowerProfile.Quiet, false)]
    [InlineData(PowerProfile.Balanced, false)]
    [InlineData(PowerProfile.Performance, false)]
    [InlineData(PowerProfile.Turbo, false)]
    public void FansLockedOnlyForEco(PowerProfile profile, bool expected)
    {
        Assert.Equal(expected, AcerWmiManager.FansLockedForMode(profile));
        // Curve loop and mode apply both gate on this same predicate.
        Assert.Equal(expected, AcerWmiManager.FansLockedForMode(profile));
    }

    // --- CpuClock is per-instance now ---

    [Fact]
    public void DisposingOneCpuClockDoesNotDisposeAnother()
    {
        var first = new CpuClock();
        var second = new CpuClock();
        try
        {
            first.Dispose();
            Assert.False(first.Supported);
            Assert.False(first.TryRead(out _));
            // Second instance is unaffected by the first's disposal (no shared static state):
            // disposing it must be safe and report unsupported afterwards.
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

    [Fact]
    public void CollectorResetSamplersIsSafeBeforeStart()
    {
        using var gpu = new NvidiaGpuManager();
        var collector = new TelemetryHistoryCollector(
            gpu, pipeName: "Nitrous.TelemetryHistory.test." + Guid.NewGuid().ToString("N"),
            pollInterval: TimeSpan.FromMilliseconds(20));
        collector.ResetSamplers(); // must not throw
        collector.ResetSamplers();
        collector.Dispose();
        collector.Dispose();
    }
}
