using System;
using System.Collections.Generic;
using Nitrous.Helpers;
using Nitrous.Managers;
using Xunit;

using Point = System.Windows.Point;

namespace Nitrous.Tests;

public sealed class FanCurveTests
{
    [Fact]
    public void ApplyPointEdit_SnapsClampsAndConstrainsNeighbors()
    {
        var pts = new List<Point> { new(30, 20), new(50, 40), new(75, 70), new(100, 100) };

        // Snap on: 48C/0% -> 50C/1% (clamped to FanSafety.MinPercent), pulled neighbor down.
        var edited = FanCurveHelper.ApplyPointEdit(pts, 1, 48.2, 0, snapToGrid: true, enforceMonotonic: true);
        Assert.Equal(50, edited[1].X);
        Assert.Equal(FanSafety.MinPercent, edited[1].Y);
        Assert.Equal(FanSafety.MinPercent, edited[0].Y); // pulled down by monotonic

        // Attempt to drag index 1 past index 2 (75C): capped at 70C (5C gap when snapped).
        var pushed = FanCurveHelper.ApplyPointEdit(pts, 1, 90, 85, snapToGrid: true, enforceMonotonic: true);
        Assert.Equal(70, pushed[1].X);
        Assert.Equal(85, pushed[1].Y);
        Assert.Equal(85, pushed[2].Y); // pushed up by monotonic
        Assert.Equal(100, pushed[3].Y);

        // Snap off: 2-degree gap and exact integer speed allowed.
        var free = FanCurveHelper.ApplyPointEdit(pts, 1, 74, 33, snapToGrid: false, enforceMonotonic: false);
        Assert.Equal(73, free[1].X);
        Assert.Equal(33, free[1].Y);
        Assert.Equal(20, free[0].Y);
        Assert.Equal(70, free[2].Y);
    }

    [Fact]
    public void TryInsertAndRemovePoint_RespectMinAndMaxBounds()
    {
        var pts = new List<Point> { new(30, 20), new(100, 80) };

        Assert.False(FanCurveHelper.TryRemovePoint(pts, 0, out _));

        Assert.True(FanCurveHelper.TryInsertPoint(pts, 60, 50, snapToGrid: true, enforceMonotonic: true, out var with3, out var idx));
        Assert.Equal(3, with3.Count);
        Assert.Equal(1, idx);
        Assert.Equal(new Point(60, 50), with3[1]);

        var cur = with3;
        for (int i = 0; i < 5; i++)
        {
            Assert.True(FanCurveHelper.TryInsertPoint(cur, 35 + i * 7, 25 + i * 5, snapToGrid: false, enforceMonotonic: false, out cur, out _));
        }

        Assert.Equal(FanCurveHelper.MaxPoints, cur.Count);
        Assert.False(FanCurveHelper.TryInsertPoint(cur, 97, 90, snapToGrid: false, enforceMonotonic: false, out _, out _));

        Assert.True(FanCurveHelper.TryRemovePoint(cur, 1, out var shrunk));
        Assert.Equal(FanCurveHelper.MaxPoints - 1, shrunk.Count);
    }

    [Fact]
    public void HasHotZoneWarning_FlagsLowSpeedAbove90C()
    {
        var safe = new List<Point> { new(30, 20), new(80, 60), new(100, 90) };
        var unsafeCurve = new List<Point> { new(30, 20), new(80, 35), new(100, 50) };

        Assert.False(FanCurveHelper.HasHotZoneWarning(safe));
        Assert.True(FanCurveHelper.HasHotZoneWarning(unsafeCurve));
    }

    [Fact]
    public void ExportAndImport_RoundTripsJsonAndLegacyFormat()
    {
        var cpu = new List<Point> { new(30, 15), new(60, 45), new(90, 90), new(100, 100) };
        var gpu = new List<Point> { new(30, 20), new(65, 55), new(100, 95) };

        var json = FanCurveHelper.ExportCurveText(cpu, gpu);
        Assert.True(FanCurveHelper.TryImportCurveText(json, out var parsedCpu, out var parsedGpu));
        Assert.True(FanCurveHelper.CurvesEqual(cpu, parsedCpu));
        Assert.True(FanCurveHelper.CurvesEqual(gpu, parsedGpu));

        Assert.True(FanCurveHelper.TryImportCurveText("30,10;60,50;100,120", out var legCpu, out var legGpu));
        Assert.Equal(3, legCpu.Count);
        Assert.Equal(100, legCpu[2].Y); // clamped
        Assert.True(FanCurveHelper.CurvesEqual(legCpu, legGpu));

        Assert.False(FanCurveHelper.TryImportCurveText("not-a-curve", out _, out _));
        Assert.False(FanCurveHelper.TryImportCurveText("{\"cpu\":[[30,20]]}", out _, out _));
    }

    [Fact]
    public void CustomPresets_SaveLoadDelete_UsesSettingsOverlay()
    {
        using var _ = SettingsManager.UseOverlay();

        var cpu = new List<Point> { new(30, 10), new(70, 55), new(100, 95) };
        var gpu = new List<Point> { new(30, 15), new(70, 60), new(100, 100) };

        Assert.True(FanCurveHelper.SaveCustomPreset("Desk Quiet", cpu, gpu));
        var loaded = FanCurveHelper.LoadCustomPresets();
        Assert.Single(loaded);
        Assert.Equal("Desk Quiet", loaded[0].Name);
        Assert.True(FanCurveHelper.CurvesEqual(cpu, loaded[0].CpuPoints));
        Assert.True(FanCurveHelper.CurvesEqual(gpu, loaded[0].GpuPoints));

        Assert.True(FanCurveHelper.DeleteCustomPreset("Desk Quiet"));
        Assert.Empty(FanCurveHelper.LoadCustomPresets());
    }

    [Fact]
    public void TempSmoother_AveragesWindowAndBypassesAt90C()
    {
        var smoother = new TempSmoother();
        var t0 = new DateTime(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);
        var window = FanCurveResponse.WindowFor(FanCurveResponse.Smooth5s);

        Assert.Equal(50, smoother.Sample(50, window, t0));
        Assert.Equal(60, smoother.Sample(70, window, t0.AddSeconds(2)));
        // Evicts t0 sample once > 5s old
        Assert.Equal(65, smoother.Sample(60, window, t0.AddSeconds(6)));
        // Ignores 0 readings
        Assert.Equal(0, smoother.Sample(0, window, t0.AddSeconds(7)));
        // Hard safety bypass at >= 90C
        Assert.Equal(92, smoother.Sample(92, window, t0.AddSeconds(8)));
        // Queue was cleared on bypass, so next normal reading starts clean
        Assert.Equal(55, smoother.Sample(55, window, t0.AddSeconds(9)));
    }

    [Fact]
    public void GpuSleepFanPolicy_ResolvesAllPoliciesWithoutWakingGpu()
    {
        var gpuCurve = new List<Point> { new(30, 10), new(100, 100) };

        var (awakeTarget, awakeTemp) = GpuSleepFanPolicy.ResolveGpuTarget(65, 50, 30, gpuCurve, GpuSleepFanPolicy.Minimum, 25);
        Assert.Equal(FanCurveHelper.InterpolateSpeed(gpuCurve, 65), awakeTarget);
        Assert.Equal(65, awakeTemp);

        var (followTarget, followTemp) = GpuSleepFanPolicy.ResolveGpuTarget(0, 58, 42, gpuCurve, GpuSleepFanPolicy.FollowCpu, 25);
        Assert.Equal(42, followTarget);
        Assert.Equal(58, followTemp);

        var (minTarget, minTemp) = GpuSleepFanPolicy.ResolveGpuTarget(0, 92, 95, gpuCurve, GpuSleepFanPolicy.Minimum, 25);
        Assert.Equal(FanSafety.MinPercent, minTarget);
        Assert.Equal(0, minTemp);

        var (fixedTarget, fixedTemp) = GpuSleepFanPolicy.ResolveGpuTarget(0, 70, 55, gpuCurve, GpuSleepFanPolicy.Fixed, 150);
        Assert.Equal(100, fixedTarget); // clamped
        Assert.Equal(0, fixedTemp);
    }

    [Fact]
    public void FanCurveAudition_LeaseLifecycleWorks()
    {
        using var _ = SettingsManager.UseOverlay();
        var t0 = new DateTime(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);

        Assert.False(FanCurveAudition.IsActive(t0));
        FanCurveAudition.StartLease(t0, TimeSpan.FromSeconds(10));
        Assert.True(FanCurveAudition.IsActive(t0.AddSeconds(5)));
        Assert.False(FanCurveAudition.IsActive(t0.AddSeconds(11)));

        FanCurveAudition.StartLease(t0, TimeSpan.FromSeconds(10));
        FanCurveAudition.ClearLease();
        Assert.False(FanCurveAudition.IsActive(t0));
    }

    [Theory]
    [InlineData(-10, 1)]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(65, 65)]
    [InlineData(150, 100)]
    public void FanSafety_Clamp_EnforcesBounds(int input, int expected) =>
        Assert.Equal(expected, FanSafety.Clamp(input));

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
    public void FanRamp_UnknownFallsBackToBalancedAndOffIsZero()
    {
        Assert.Equal(FanRamp.PerSecondFor(FanRamp.Balanced), FanRamp.PerSecondFor("localized-label"));
        Assert.Equal(0, FanRamp.PerSecondFor(FanRamp.Off));
    }
}
