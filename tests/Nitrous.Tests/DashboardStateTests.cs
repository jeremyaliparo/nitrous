using System;
using System.Threading;
using System.Threading.Tasks;
using Nitrous.Helpers;
using Nitrous.Managers;
using Nitrous.Mvvm;
using Xunit;

namespace Nitrous.Tests;

public sealed class DashboardStateTests
{
    [Fact]
    public async Task ActionDebouncer_CancelDropsPendingAction()
    {
        using var debouncer = new ActionDebouncer();
        var count = 0;

        debouncer.Debounce(30, () => Interlocked.Increment(ref count));
        debouncer.Cancel();
        await Task.Delay(120);
        Assert.Equal(0, count);

        // Flush after Cancel must not resurrect the dropped action.
        debouncer.Flush();
        Assert.Equal(0, count);

        // The debouncer stays usable after a cancel.
        debouncer.Debounce(30, () => Interlocked.Increment(ref count));
        await Task.Delay(120);
        Assert.Equal(1, count);
    }

    [Fact]
    public void FanRamp_OptionsAreCanonicalAndUnknownFallsBackToBalancedRate()
    {
        Assert.Equal(new[] { FanRamp.Off, FanRamp.Gentle, FanRamp.Balanced, FanRamp.Fast }, FanRamp.Options);
        Assert.Equal(FanRamp.PerSecondFor(FanRamp.Balanced), FanRamp.PerSecondFor("localized-label"));
        Assert.Equal(0, FanRamp.PerSecondFor(FanRamp.Off));
    }

    [Fact]
    public void ClampOffsets_NegativesClampedToZeroWhenNotAllowed()
    {
        var wasAllowed = NvidiaGpuManager.NegativeOffsetsAllowed;
        try
        {
            SettingsManager.Save(NvidiaGpuManager.NegativeOffsetsKey, 0);
            var core = NvidiaGpuManager.ClampOffsets(-50, -200, out var memory);
            Assert.Equal(0, core);
            Assert.Equal(0, memory);
        }
        finally
        {
            SettingsManager.Save(NvidiaGpuManager.NegativeOffsetsKey, wasAllowed ? 1 : 0);
        }
    }

    [Fact]
    public void ClampOffsets_ClampsToCeilings()
    {
        var core = NvidiaGpuManager.ClampOffsets(9999, 9999, out var memory);
        Assert.Equal(NvidiaGpuManager.MaxCoreOffset, core);
        Assert.Equal(NvidiaGpuManager.MaxMemoryOffset, memory);
        Assert.Equal("+100", NvidiaGpuManager.FormatOffset(100));
        Assert.Equal("0", NvidiaGpuManager.FormatOffset(0));
    }
}
