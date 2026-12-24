using System;
using System.Collections.Generic;
using System.Linq;

namespace Nitrous.Managers;

internal readonly record struct HistorySample(
    DateTime At, int Cpu, int Gpu, int CpuRpm, int GpuRpm, int CpuUsage, int GpuUsage,
    int GpuClock, double GpuPower, double GpuPowerLimit, int CpuClock, double CpuPower = 0);

internal static class TelemetryHistory
{
    public const int Capacity = 450;
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    public static List<HistorySample> Merge(
        IReadOnlyList<HistorySample> local,
        IReadOnlyList<HistorySample> snapshot,
        int capacity = Capacity)
    {
        if (snapshot is null || snapshot.Count == 0)
            return local is null ? new List<HistorySample>() : new List<HistorySample>(local);

        var sortedSnapshot = snapshot.OrderBy(s => s.At).ToList();
        var first = sortedSnapshot[0].At;
        var last = sortedSnapshot[^1].At;

        var combined = new List<HistorySample>(sortedSnapshot.Count + (local?.Count ?? 0));
        combined.AddRange(sortedSnapshot);
        if (local is not null)
        {
            foreach (var sample in local)
            {
                if (sample.At < first || sample.At > last)
                    combined.Add(sample);
            }
        }

        // Stable sort keeps snapshot entries ahead of local ones at the same At,
        // so dedupe-by-first-wins prefers the canonical snapshot sample.
        var sorted = combined.OrderBy(s => s.At).ToList();
        var result = new List<HistorySample>(sorted.Count);
        foreach (var sample in sorted)
        {
            if (result.Count > 0 && result[^1].At == sample.At)
                continue;
            result.Add(sample);
        }

        if (capacity <= 0)
            return new List<HistorySample>();
        if (result.Count > capacity)
            result.RemoveRange(0, result.Count - capacity);
        return result;
    }
}

internal sealed class TelemetryHistoryRing
{
    private readonly object _gate = new();
    private readonly HistorySample[] _buffer;
    private int _head; // next write position; oldest entry when full
    private int _count;

    public TelemetryHistoryRing(int capacity = TelemetryHistory.Capacity)
    {
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        _buffer = new HistorySample[capacity];
    }

    public int Capacity => _buffer.Length;

    public int Count
    {
        get { lock (_gate) return _count; }
    }

    public void Add(HistorySample sample)
    {
        lock (_gate)
        {
            _buffer[_head] = sample;
            _head = (_head + 1) % _buffer.Length;
            if (_count < _buffer.Length)
                _count++;
        }
    }

    public List<HistorySample> Snapshot()
    {
        lock (_gate)
        {
            var result = new List<HistorySample>(_count);
            if (_count < _buffer.Length)
            {
                for (int i = 0; i < _count; i++)
                    result.Add(_buffer[i]);
            }
            else
            {
                for (int i = 0; i < _buffer.Length; i++)
                    result.Add(_buffer[(_head + i) % _buffer.Length]);
            }
            return result;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _head = 0;
            _count = 0;
        }
    }
}
