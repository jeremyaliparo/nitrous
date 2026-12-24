using System;
using System.Collections.Generic;

namespace Nitrous.Ui.Charts;

/// <summary>One timestamped value in chart epoch milliseconds.</summary>
public readonly record struct ChartSamplePoint(double TimeMs, double Value);

/// <summary>
/// One data series inside a <see cref="ChartPlotSnapshot"/>. Multiple series in the same
/// <see cref="ScaleGroup"/> share one Y axis and raster layer; series in different scale groups
/// rescale independently while scrolling in lockstep on the same clock.
/// </summary>
public sealed class ChartSeriesSnapshot
{
    public required int ColorSlot { get; init; }
    public required int ScaleGroup { get; init; }
    public required ChartSamplePoint[][] Runs { get; init; }
    public required double Min { get; init; }
    public required double Max { get; init; }
    public double FillOpacity { get; init; }
    public bool Dashed { get; init; }
    public bool Visible { get; init; } = true;
    public ulong ContentKey { get; init; }
    public ulong GeometryHash { get; init; }
}

/// <summary>
/// Immutable snapshot published by the view model whenever chart data, span, or visible series
/// change. Carries enough overscan before the visible window so continuous scrolling and cubic
/// tangents stay exact at both plot edges.
/// </summary>
public sealed class ChartPlotSnapshot
{
    private static readonly long EpochTicks = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Unspecified).Ticks;
    private static readonly object WallClockGate = new();
    private static double _wallOriginMs = (DateTime.Now.Ticks - EpochTicks) / (double)TimeSpan.TicksPerMillisecond;
    private static long _wallOriginTicks = System.Diagnostics.Stopwatch.GetTimestamp();

    public required ulong ContentKey { get; init; }
    public required double LatestSampleMs { get; init; }
    public required double OldestSampleMs { get; init; }
    public required double WindowEndMs { get; init; }
    public required double SpanMs { get; init; }
    public required double IntervalMs { get; init; }
    public required IReadOnlyList<ChartSeriesSnapshot> Series { get; init; }

    /// <summary>Optional horizontal reference line (e.g. GPU power limit) in its scale group's units.</summary>
    public double? ReferenceValue { get; init; }
    public int ReferenceScaleGroup { get; init; }

    /// <summary>True when this snapshot was produced by a newly recorded live sample.</summary>
    public bool IsNewSample { get; init; }

    /// <summary>
    /// High-resolution monotonic wall time in chart ms, avoiding Windows' 15.6 ms
    /// <see cref="DateTime.Now"/> quantization so sample handoffs never micro-stutter.
    /// Automatically re-anchors after sleep/hibernate or manual system clock jumps (&gt; 250 ms).
    /// </summary>
    public static double NowChartMs() => NowChartMs(System.Diagnostics.Stopwatch.GetTimestamp());

    public static double NowChartMs(long nowTicks)
    {
        var rawNowMs = (DateTime.Now.Ticks - EpochTicks) / (double)TimeSpan.TicksPerMillisecond;
        lock (WallClockGate)
        {
            var monotonic = _wallOriginMs + ((nowTicks - _wallOriginTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            if (Math.Abs(rawNowMs - monotonic) > 250.0)
            {
                _wallOriginMs = rawNowMs;
                _wallOriginTicks = nowTicks;
                return rawNowMs;
            }
            return monotonic;
        }
    }

    public static DateTime NowHighRes() => FromChartMs(NowChartMs());

    public static double ToChartMs(DateTime timestamp) =>
        (timestamp.Ticks - EpochTicks) / (double)TimeSpan.TicksPerMillisecond;

    public static DateTime FromChartMs(double chartMs) =>
        new(EpochTicks + (long)Math.Round(chartMs * TimeSpan.TicksPerMillisecond));

    public static ulong CombineHash(params ulong[] values)
    {
        ulong hash = 14695981039346656037UL;
        foreach (var value in values)
        {
            hash ^= value;
            hash *= 1099511628211UL;
        }
        return hash;
    }
}
