using System.Diagnostics;
using Nitrous.Enums;
using Nitrous.Managers;
using Nitrous.Ui;
using Xunit;

namespace Nitrous.Tests;

public sealed class TelemetryHistoryCollectorTests
{
    private const MonitorMetric BaseMask =
        MonitorMetric.CpuTemp | MonitorMetric.CpuFan | MonitorMetric.GpuTemp | MonitorMetric.GpuFan | MonitorMetric.CpuLoad;

    private static OverlayTelemetrySnapshot MakeSnapshot(
        int cpuTemp = 55, int gpuTemp = 65, int cpuLoad = 10, int gpuLoad = 20,
        int cpuClockMhz = 4000, int gpuClockMhz = 1800, double gpuPowerW = 42.5,
        double gpuPowerLimitW = 80, int cpuRpm = 2000, int gpuRpm = 2100) =>
        new(
            CpuTemp: cpuTemp,
            CpuLoad: cpuLoad,
            CpuClockMhz: cpuClockMhz,
            CpuRpm: cpuRpm,
            GpuTemp: gpuTemp,
            GpuLoad: gpuLoad,
            GpuClockMhz: gpuClockMhz,
            GpuPowerW: gpuPowerW,
            GpuVramUsedMb: 0,
            GpuVramTotalMb: 0,
            GpuRpm: gpuRpm,
            GpuAsleep: false,
            RamUsedGb: 0,
            RamTotalGb: 0,
            RamPercent: 0,
            BatteryPercent: 0,
            BatteryOnline: false,
            HasBattery: false,
            Profile: PowerProfile.Balanced,
            GpuPowerLimitW: gpuPowerLimitW);

    private static string UniquePipe() =>
        "Nitrous.TelemetryHistory.test." + Guid.NewGuid().ToString("N");

    private static async Task WaitUntilAsync(Func<bool> condition, string message)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(3))
        {
            if (condition())
                return;
            await Task.Delay(10);
        }

        Assert.Fail($"{message} (condition still false after {sw.Elapsed})");
    }

    private static async Task StopAndWaitAsync(TelemetryHistoryCollector collector)
    {
        collector.Dispose();
        var wait = collector.WaitForStopAsync();
        var completed = await Task.WhenAny(wait, Task.Delay(TimeSpan.FromSeconds(3)));
        Assert.Same(wait, completed);
        await wait;
    }

    // --- BuildMask ---

    [Theory]
    // Expected ints: base 539; +GpuLoad|GpuClock|GpuPower (224) = 763; +CpuClock (4) = 543; both = 767.
    [InlineData(false, false, 539)]
    [InlineData(true, false, 763)]
    [InlineData(false, true, 543)]
    [InlineData(true, true, 767)]
    public void BuildMaskMatchesDeepFlagsExactly(bool deepGpu, bool deepCpu, int expected)
    {
        var mask = TelemetryHistoryCollector.BuildMask(deepGpu, deepCpu);

        Assert.Equal(expected, (int)mask);
        Assert.Equal(0, (int)(mask & (MonitorMetric.Ram | MonitorMetric.Battery | MonitorMetric.GpuVram |
                                     MonitorMetric.PowerMode | MonitorMetric.FrameMetrics)));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void BuildMaskAlwaysIncludesBaseAndConditionals(bool deepGpu, bool deepCpu)
    {
        var mask = TelemetryHistoryCollector.BuildMask(deepGpu, deepCpu);

        Assert.Equal(BaseMask, mask & BaseMask);
        Assert.Equal(deepGpu, (mask & MonitorMetric.GpuLoad) != 0);
        Assert.Equal(deepGpu, (mask & MonitorMetric.GpuClock) != 0);
        Assert.Equal(deepGpu, (mask & MonitorMetric.GpuPower) != 0);
        Assert.Equal(deepCpu, (mask & MonitorMetric.CpuClock) != 0);
    }

    // --- TryMap ---

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-1, -5)]
    [InlineData(0, -1)]
    [InlineData(-3, 0)]
    public void TryMapReturnsFalseWhenBothTempsNonPositive(int cpuTemp, int gpuTemp)
    {
        var ok = TelemetryHistoryCollector.TryMap(
            MakeSnapshot(cpuTemp: cpuTemp, gpuTemp: gpuTemp), DateTime.Now, out var sample);

        Assert.False(ok);
        Assert.Equal(default, sample);
    }

    [Fact]
    public void TryMapMapsPositiveValuesExactly()
    {
        var at = new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Local);
        var snapshot = MakeSnapshot(
            cpuTemp: 61, gpuTemp: 72, cpuLoad: 33, gpuLoad: 44,
            cpuClockMhz: 4100, gpuClockMhz: 1900, gpuPowerW: 55.5,
            gpuPowerLimitW: 80, cpuRpm: 2500, gpuRpm: 2600);

        var ok = TelemetryHistoryCollector.TryMap(snapshot, at, out var sample, cpuPower: 45.5);

        Assert.True(ok);
        Assert.Equal(45.5, sample.CpuPower);
        Assert.Equal(at, sample.At);
        Assert.Equal(61, sample.Cpu);
        Assert.Equal(72, sample.Gpu);
        Assert.Equal(2500, sample.CpuRpm);
        Assert.Equal(2600, sample.GpuRpm);
        Assert.Equal(33, sample.CpuUsage);
        Assert.Equal(44, sample.GpuUsage);
        Assert.Equal(1900, sample.GpuClock);
        Assert.Equal(55.5, sample.GpuPower);
        Assert.Equal(80, sample.GpuPowerLimit);
        Assert.Equal(4100, sample.CpuClock);
    }

    [Fact]
    public void TryMapClampsNegativesToZeroAndPreservesTemperatures()
    {
        var snapshot = MakeSnapshot(
            cpuTemp: 58, gpuTemp: 70, cpuLoad: -1, gpuLoad: -1,
            cpuClockMhz: -100, gpuClockMhz: -200, gpuPowerW: -3.5,
            gpuPowerLimitW: -10, cpuRpm: -1, gpuRpm: -2);

        var ok = TelemetryHistoryCollector.TryMap(snapshot, DateTime.Now, out var sample, cpuPower: -7.5);

        Assert.True(ok);
        Assert.Equal(0, sample.CpuPower);
        Assert.Equal(58, sample.Cpu);
        Assert.Equal(70, sample.Gpu);
        Assert.Equal(0, sample.CpuRpm);
        Assert.Equal(0, sample.GpuRpm);
        Assert.Equal(0, sample.CpuUsage);
        Assert.Equal(0, sample.GpuUsage);
        Assert.Equal(0, sample.GpuClock);
        Assert.Equal(0, sample.CpuClock);
        Assert.Equal(0, sample.GpuPower);
        Assert.Equal(0, sample.GpuPowerLimit);
    }

    [Theory]
    [InlineData(33.25, 33.25)]
    [InlineData(0, 0)]
    [InlineData(-1, 0)]
    public void TryMapMapsCpuPowerClampedToZero(double cpuPower, double expected)
    {
        // 3-arg callers (default) keep CpuPower at 0; covered by the omitted-arg call below.
        var ok = TelemetryHistoryCollector.TryMap(MakeSnapshot(), DateTime.Now, out var sample, cpuPower);
        Assert.True(ok);
        Assert.Equal(expected, sample.CpuPower);

        var okDefault = TelemetryHistoryCollector.TryMap(MakeSnapshot(), DateTime.Now, out var defaultSample);
        Assert.True(okDefault);
        Assert.Equal(0, defaultSample.CpuPower);
    }

    [Fact]
    public void TryMapClampsNegativeGpuTempButKeepsCpuTempAsIs()
    {
        // Mirrors AppendHistory: Gpu = Max(0, gpuTemp), Cpu = cpuTemp unchanged.
        var ok = TelemetryHistoryCollector.TryMap(
            MakeSnapshot(cpuTemp: -2, gpuTemp: 66), DateTime.Now, out var sample);

        Assert.True(ok);
        Assert.Equal(-2, sample.Cpu);
        Assert.Equal(66, sample.Gpu);

        var ok2 = TelemetryHistoryCollector.TryMap(
            MakeSnapshot(cpuTemp: 57, gpuTemp: -9), DateTime.Now, out var sample2);

        Assert.True(ok2);
        Assert.Equal(57, sample2.Cpu);
        Assert.Equal(0, sample2.Gpu);
    }

    // --- End-to-end ---

    [Fact]
    public async Task CollectorRecordsFetchesOverPipeMergesAndStopsCleanly()
    {
        var pipeName = UniquePipe();
        using var gpu = new NvidiaGpuManager();
        var counter = 0;
        OverlayTelemetrySnapshot Next(MonitorMetric mask, PowerProfile profile, CancellationToken ct)
        {
            var n = Interlocked.Increment(ref counter);
            return MakeSnapshot(
                cpuTemp: 54 + n, gpuTemp: 64 + n, cpuLoad: 10 + n, gpuLoad: 20 + n,
                cpuRpm: 2000 + n, gpuRpm: 2100 + n, gpuPowerLimitW: 80);
        }

        var collector = new TelemetryHistoryCollector(
            gpu,
            pipeName: pipeName,
            pollInterval: TimeSpan.FromMilliseconds(25),
            sampleOverride: (mask, profile, ct) => Task.FromResult(Next(mask, profile, ct)),
            cpuPowerOverride: () => 37.5);

        collector.Start(CancellationToken.None);
        collector.Start(CancellationToken.None); // idempotent while running
        try
        {
            Assert.True(collector.IsRunning);
            await WaitUntilAsync(
                () => collector.SnapshotHistory().Length >= 3,
                "Collector did not record at least 3 samples within 3s.");

            var fetched = await TelemetryHistoryClient.TryFetchAsync(
                timeout: TimeSpan.FromSeconds(1), pipeName: pipeName);
            Assert.NotNull(fetched);
            Assert.True(fetched!.Length >= 3, $"Expected >=3 fetched samples, got {fetched.Length}.");

            for (int i = 1; i < fetched.Length; i++)
                Assert.True(fetched[i].At >= fetched[i - 1].At, $"Samples not chronological at {i}.");

            // First tick is counter=1; ticks are consecutive with no drops.
            Assert.Equal(55, fetched[0].Cpu);
            Assert.Equal(65, fetched[0].Gpu);
            Assert.Equal(80, fetched[0].GpuPowerLimit);
            Assert.All(fetched, s => Assert.Equal(37.5, s.CpuPower));
            for (int i = 1; i < fetched.Length; i++)
                Assert.Equal(fetched[i - 1].Cpu + 1, fetched[i].Cpu);

            // Dashboard handoff: snapshot interval wins, local outside is kept.
            var before = fetched[0] with { At = fetched[0].At.AddSeconds(-30), Cpu = 999 };
            var insideDuplicate = fetched[0] with { Cpu = 888 };
            var after = fetched[^1] with { At = fetched[^1].At.AddSeconds(30), Cpu = 777 };
            var merged = TelemetryHistory.Merge(new[] { insideDuplicate, after, before }, fetched);

            Assert.Contains(before, merged);
            Assert.Contains(after, merged);
            Assert.Single(merged, s => s.At == fetched[0].At);
            Assert.Equal(fetched[0], merged.Single(s => s.At == fetched[0].At));
            Assert.Equal(37.5, merged.Single(s => s.At == fetched[0].At).CpuPower);
            Assert.DoesNotContain(merged, s => s.Cpu == 888);
            for (int i = 1; i < merged.Count; i++)
                Assert.True(merged[i].At >= merged[i - 1].At, $"Merged samples not chronological at {i}.");
        }
        finally
        {
            await StopAndWaitAsync(collector);
        }

        Assert.False(collector.IsRunning);
        Assert.Equal(0, collector.RingCount);
        Assert.Empty(collector.SnapshotHistory());

        var afterStop = await TelemetryHistoryClient.TryFetchAsync(
            timeout: TimeSpan.FromMilliseconds(150), pipeName: pipeName);
        Assert.Null(afterStop);

        collector.Dispose(); // double dispose is safe
    }

    [Fact]
    public async Task CollectorSurvivesFirstTickThrowing()
    {
        var pipeName = UniquePipe();
        using var gpu = new NvidiaGpuManager();
        var counter = 0;

        var collector = new TelemetryHistoryCollector(
            gpu,
            pipeName: pipeName,
            pollInterval: TimeSpan.FromMilliseconds(20),
            sampleOverride: (mask, profile, ct) =>
            {
                var n = Interlocked.Increment(ref counter);
                if (n == 1)
                    throw new InvalidOperationException("Synthetic first-tick failure.");
                return Task.FromResult(MakeSnapshot(cpuTemp: 54 + n, gpuTemp: 64 + n));
            });

        collector.Start(CancellationToken.None);
        try
        {
            await WaitUntilAsync(
                () => collector.SnapshotHistory().Length >= 1,
                "Collector did not record a sample after the first tick threw.");

            Assert.True(collector.IsRunning);
            Assert.True(Volatile.Read(ref counter) >= 2, $"Expected >=2 calls, got {counter}.");
            Assert.Equal(56, collector.SnapshotHistory()[0].Cpu); // n=2 succeeded
        }
        finally
        {
            await StopAndWaitAsync(collector);
        }

        Assert.False(collector.IsRunning);
    }

    [Fact]
    public async Task DisposeBeforeStartAndDoubleDisposeAreSafe()
    {
        using var gpu = new NvidiaGpuManager();
        var collector = new TelemetryHistoryCollector(
            gpu, pipeName: UniquePipe(), pollInterval: TimeSpan.FromMilliseconds(20));

        collector.Dispose();
        collector.Dispose();

        var wait = collector.WaitForStopAsync();
        var completed = await Task.WhenAny(wait, Task.Delay(TimeSpan.FromSeconds(1)));
        Assert.Same(wait, completed);
        Assert.False(collector.IsRunning);
        Assert.Equal(0, collector.RingCount);
        Assert.Empty(collector.SnapshotHistory());

        collector.Start(CancellationToken.None); // after dispose: safe no-op
        Assert.False(collector.IsRunning);
    }
}
