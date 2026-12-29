using System;
using System.Collections.Generic;
using System.Globalization;
using Nitrous.Managers;

using Point = System.Windows.Point;

namespace Nitrous.Helpers;

/// <summary>Temperature smoothing presets for the fan curve engine.</summary>
public static class FanCurveResponse
{
    public const string SettingKey = "FanCurveResponse";

    public const string Instant = "Instant";
    public const string Smooth3s = "Smooth3s";
    public const string Smooth5s = "Smooth5s";

    public static readonly string[] Options = { Instant, Smooth3s, Smooth5s };

    public static string Normalize(string? value) => value switch
    {
        Smooth3s => Smooth3s,
        Smooth5s => Smooth5s,
        _ => Instant
    };

    public static TimeSpan WindowFor(string? value) => Normalize(value) switch
    {
        Smooth3s => TimeSpan.FromSeconds(3),
        Smooth5s => TimeSpan.FromSeconds(5),
        _ => TimeSpan.Zero
    };
}

/// <summary>
/// Rolling-window temperature smoother for bursty laptop loads.
/// Always bypassed at or above <see cref="FanRamp.NeverRampDownAtOrAbove"/> so thermal protection
/// is never delayed. Not thread-safe; the engine owns one instance per sensor.
/// </summary>
public sealed class TempSmoother
{
    private readonly Queue<(DateTime At, int Temp)> _samples = new();

    public void Reset() => _samples.Clear();

    public int Sample(int rawTemp, TimeSpan window, DateTime now)
    {
        if (rawTemp <= 0)
            return 0;

        if (window <= TimeSpan.Zero || rawTemp >= FanRamp.NeverRampDownAtOrAbove)
        {
            _samples.Clear();
            return rawTemp;
        }

        _samples.Enqueue((now, rawTemp));
        while (_samples.Count > 0 && now - _samples.Peek().At > window)
            _samples.Dequeue();

        if (_samples.Count == 0)
            return rawTemp;

        double sum = 0;
        foreach (var entry in _samples)
            sum += entry.Temp;

        return (int)Math.Round(sum / _samples.Count);
    }
}

/// <summary>Fan target policy when the dGPU is asleep (D3) and reports 0 °C.</summary>
public static class GpuSleepFanPolicy
{
    public const string SettingKey = "FanCurveGpuSleepPolicy";
    public const string FixedSpeedSettingKey = "FanCurveGpuSleepFixedSpeed";
    public const int DefaultFixedSpeed = 20;

    public const string FollowCpu = "FollowCpu";
    public const string Minimum = "Minimum";
    public const string Fixed = "Fixed";

    public static readonly string[] Options = { FollowCpu, Minimum, Fixed };

    public static string Normalize(string? value) => value switch
    {
        Minimum => Minimum,
        Fixed => Fixed,
        _ => FollowCpu
    };

    /// <summary>
    /// Resolves the GPU target speed and ramp temperature without waking a sleeping dGPU.
    /// Returns RampTemp = 0 for Minimum/Fixed when asleep so ramp-down eases smoothly without
    /// coupling to the CPU temperature's 90 °C override.
    /// </summary>
    public static (int TargetSpeed, int RampTemp) ResolveGpuTarget(
        int effectiveGpuTemp,
        int cpuTemp,
        int cpuTargetSpeed,
        List<Point> gpuCurve,
        string? policy,
        int fixedSpeed)
    {
        if (effectiveGpuTemp > 0)
        {
            return (
                FanSafety.Clamp(FanCurveHelper.InterpolateSpeed(gpuCurve, effectiveGpuTemp)),
                effectiveGpuTemp);
        }

        return Normalize(policy) switch
        {
            Minimum => (FanSafety.MinPercent, 0),
            Fixed => (FanSafety.Clamp(fixedSpeed), 0),
            _ => (FanSafety.Clamp(cpuTargetSpeed), cpuTemp)
        };
    }
}

/// <summary>
/// Short-lived lease written while the fan curve editor auditions a manual fan speed.
/// The tray engine yields while the lease is valid; if the UI crashes, the lease expires on its own.
/// </summary>
public static class FanCurveAudition
{
    public const string LeaseKey = "FanCurveAuditionUntilUtc";

    public static void StartLease(TimeSpan duration) =>
        StartLease(DateTime.UtcNow, duration);

    public static void StartLease(DateTime utcNow, TimeSpan duration)
    {
        var until = utcNow + (duration > TimeSpan.Zero ? duration : TimeSpan.Zero);
        SettingsManager.Save(LeaseKey, until.Ticks.ToString(CultureInfo.InvariantCulture));
    }

    public static void ClearLease() =>
        SettingsManager.Save(LeaseKey, "");

    public static bool IsActive(DateTime utcNow)
    {
        var raw = SettingsManager.Get(LeaseKey, "");
        return !string.IsNullOrEmpty(raw) &&
               long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ticks) &&
               ticks > utcNow.Ticks;
    }
}
