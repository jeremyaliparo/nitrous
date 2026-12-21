using System;
using System.Buffers;
using System.Collections.Generic;

namespace Nitrous.Managers;

// Zero/default values mean unavailable, never zero FPS. Frame times are presentation-start
// intervals, not GPU render durations or measured screen refresh intervals.
internal readonly record struct FrameRateSnapshot(
    double Fps, double FrameTimeMs, double AverageFps, double LowFps1, double LowFps01);

/// <summary>Bounded history for one swap chain. All timestamps are ETW monotonic milliseconds.</summary>
internal sealed class FrameTimingHistory
{
    internal const double HistoryMs = 30000;
    internal const double CurrentMs = 500;
    internal const double StaleMs = 1200;
    internal const double GapResetMs = 2500;
    private const int MinimumIntervals = 3;
    private const double MinimumSpanMs = 50;
    internal const int Capacity = 32768;
    private readonly Queue<(double End, double Interval)> _intervals = new();
    private double _last = double.NaN;
    public long LastArrival { get; private set; }
    public double LastTimestamp => _last;

    public void Add(double timestamp, long arrival)
    {
        if (!double.IsFinite(timestamp) || timestamp < 0) return;
        if (double.IsFinite(_last))
        {
            var delta = timestamp - _last;
            if (delta <= 0) return; // Duplicate or out-of-order event.
            if (delta > GapResetMs)
                _intervals.Clear(); // Do not mix stats across an idle/focus gap.
            else
            {
                if (_intervals.Count == Capacity) _intervals.Dequeue();
                _intervals.Enqueue((timestamp, delta));
            }
        }
        _last = timestamp;
        LastArrival = arrival;
        while (_intervals.TryPeek(out var first) && timestamp - first.End > HistoryMs)
            _intervals.Dequeue();
    }

    public int RecentFrameCount(long now)
    {
        if (_intervals.Count < MinimumIntervals || now - LastArrival > StaleMs) return 0;
        int count = 0;
        double span = 0;
        foreach (var (end, interval) in _intervals)
        {
            if (_last - end >= CurrentMs) continue;
            count++;
            span += interval;
        }
        return count >= MinimumIntervals && span >= MinimumSpanMs ? count : 0;
    }

    public FrameRateSnapshot Read(long now, bool low1, bool low01)
    {
        if (_intervals.Count < MinimumIntervals || now - LastArrival > StaleMs) return default;
        double total = 0, currentTotal = 0;
        int currentCount = 0;
        foreach (var (end, interval) in _intervals)
        {
            total += interval;
            if (_last - end < CurrentMs)
            {
                currentTotal += interval;
                currentCount++;
            }
        }
        if (currentCount < MinimumIntervals || currentTotal < MinimumSpanMs || total <= 0) return default;
        double one = 0, pointOne = 0;
        bool haveOne = low1 && _intervals.Count >= 100;
        bool havePointOne = low01 && _intervals.Count >= 1000;
        if (haveOne || havePointOne)
        {
            var values = ArrayPool<double>.Shared.Rent(_intervals.Count);
            try
            {
                int index = 0;
                foreach (var item in _intervals) values[index++] = item.Interval;
                Array.Sort(values, 0, index);
                if (haveOne) one = Low(values, index, 0.01);
                if (havePointOne) pointOne = Low(values, index, 0.001);
            }
            finally { ArrayPool<double>.Shared.Return(values); }
        }
        return new FrameRateSnapshot(
            1000 * currentCount / currentTotal, currentTotal / currentCount,
            1000 * _intervals.Count / total, one, pointOne);
    }

    private static double Low(double[] sorted, int count, double fraction)
    {
        // FPS equivalent of the mean of the slowest fraction of frame intervals.
        var n = Math.Max(1, (int)Math.Ceiling(count * fraction));
        double sum = 0;
        for (int i = count - n; i < count; i++) sum += sorted[i];
        return 1000 * n / sum;
    }
}
