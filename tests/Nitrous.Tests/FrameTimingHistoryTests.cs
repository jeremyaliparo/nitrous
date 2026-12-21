using Nitrous.Managers;
using Nitrous.Ui;
using Xunit;

namespace Nitrous.Tests;

public sealed class FrameTimingHistoryTests
{
    [Fact]
    public void ConstantRateProducesFiniteFrameTimeAndAverage()
    {
        var history = new FrameTimingHistory();
        for (int i = 0; i <= 1200; i++) history.Add(i * 10, i * 10);
        var snapshot = history.Read(12000, true, true);
        Assert.Equal(100d, snapshot.Fps, 5);
        Assert.Equal(10d, snapshot.FrameTimeMs, 5);
        Assert.Equal(100d, snapshot.AverageFps, 5);
        Assert.Equal(100d, snapshot.LowFps1, 5);
        Assert.Equal(100d, snapshot.LowFps01, 5);
    }

    [Fact]
    public void InsufficientSamplesAndIdleAreUnavailable()
    {
        var history = new FrameTimingHistory();
        history.Add(0, 0);
        Assert.Equal(default(FrameRateSnapshot), history.Read(0, true, true));
        history.Add(20, 20);
        Assert.Equal(50d, history.Read(20, true, true).Fps, 5);
        Assert.Equal(0d, history.Read(20, true, true).LowFps1);
        Assert.Equal(default(FrameRateSnapshot), history.Read(3000, true, true));
        history.Add(4000, 4000);
        Assert.Equal(default(FrameRateSnapshot), history.Read(4000, true, true));
    }

    [Fact]
    public void SlowestIntervalsAreAveragedNotAnAverageOfInstantaneousFps()
    {
        var history = new FrameTimingHistory();
        double t = 0;
        history.Add(t, 0);
        for (int i = 0; i < 99; i++)
        {
            t += 10;
            history.Add(t, (long)t);
        }
        t += 100;
        history.Add(t, (long)t);
        Assert.Equal(10d, history.Read((long)t, true, true).LowFps1, 5);
        Assert.Equal(0d, history.Read((long)t, true, true).LowFps01);
    }

    [Fact]
    public void ExistingMetricsAndDefaultsArePreserved()
    {
        var old = MonitorOverlayPreferences.ParseMetrics(MonitorOverlayPreferences.DefaultMetricsString);
        Assert.Equal(MonitorMetric.None, old & MonitorMetric.FrameMetrics);
        var all = old | MonitorMetric.FrameMetrics;
        Assert.Equal(all, MonitorOverlayPreferences.ParseMetrics(MonitorOverlayPreferences.SerializeMetrics(all)));
        Assert.Equal("cpu_temp,cpu_load,gpu_temp,gpu_load,ram", MonitorOverlayPreferences.SerializeMetrics(old));
    }
}
