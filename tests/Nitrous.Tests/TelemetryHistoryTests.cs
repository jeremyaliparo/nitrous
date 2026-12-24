using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public sealed class TelemetryHistoryTests
{
    private static readonly DateTime Base = new(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);

    private static HistorySample Sample(int seconds, int marker = 0) =>
        new(Base.AddSeconds(seconds), 50 + marker, 60 + marker, 2000 + marker, 2100 + marker,
            10 + marker, 20 + marker, 1800 + marker, 42.5 + marker, 100.0 + marker, 4000 + marker,
            17.25 + marker);

    private static List<HistorySample> Samples(params int[] seconds) =>
        seconds.Select(s => Sample(s)).ToList();

    // --- Ring ---

    [Fact]
    public void RingWrapsAndSnapshotIsChronological()
    {
        var ring = new TelemetryHistoryRing(capacity: 3);
        for (int i = 0; i < 5; i++) ring.Add(Sample(i));
        Assert.Equal(3, ring.Count);
        Assert.Equal(3, ring.Capacity);
        Assert.Equal(Samples(2, 3, 4), ring.Snapshot());
    }

    [Fact]
    public void RingDefaultCapacityAndClear()
    {
        var ring = new TelemetryHistoryRing();
        Assert.Equal(TelemetryHistory.Capacity, ring.Capacity);
        Assert.Equal(0, ring.Count);
        ring.Add(Sample(0));
        ring.Add(Sample(2));
        Assert.Equal(Samples(0, 2), ring.Snapshot());
        ring.Clear();
        Assert.Equal(0, ring.Count);
        Assert.Empty(ring.Snapshot());
        ring.Add(Sample(4));
        Assert.Equal(Samples(4), ring.Snapshot());
    }

    [Fact]
    public void RingSmallCapacityConstructor()
    {
        var ring = new TelemetryHistoryRing(capacity: 1);
        ring.Add(Sample(0));
        ring.Add(Sample(2));
        Assert.Equal(1, ring.Count);
        Assert.Equal(Samples(2), ring.Snapshot());
        Assert.Throws<ArgumentOutOfRangeException>(() => new TelemetryHistoryRing(0));
    }

    [Fact]
    public void RingParallelAddsKeepCountBoundedAndDistinct()
    {
        var ring = new TelemetryHistoryRing(capacity: 100);
        Parallel.For(0, 1000, i => ring.Add(Sample(i)));
        Assert.Equal(100, ring.Count);
        var snapshot = ring.Snapshot();
        Assert.Equal(100, snapshot.Count);
        Assert.Equal(100, snapshot.Select(s => s.At).Distinct().Count());
    }

    // --- Merge ---

    [Fact]
    public void MergeEmptySnapshotReturnsCopyOfLocal()
    {
        var local = Samples(0, 2, 4);
        var merged = TelemetryHistory.Merge(local, Array.Empty<HistorySample>());
        Assert.Equal(local, merged);
        Assert.NotSame(local, merged);
        var mergedNull = TelemetryHistory.Merge(local, null!);
        Assert.Equal(local, mergedNull);
        Assert.NotSame(local, mergedNull);
    }

    [Fact]
    public void MergeKeepsLocalOutsideSnapshotIntervalDropsInside()
    {
        var local = Samples(0, 6, 10, 20); // snapshot covers [10,20]
        var snapshot = Samples(10, 14, 20);
        // Distinct markers prove snapshot samples are the ones kept.
        snapshot = snapshot.Select((s, i) => s with { Cpu = 900 + i }).ToList();
        var merged = TelemetryHistory.Merge(local, snapshot);
        Assert.Equal(new[] { 0, 6, 10, 14, 20 }, merged.Select(s => (int)(s.At - Base).TotalSeconds));
        Assert.Equal(900, merged.Single(s => s.At == Base.AddSeconds(10)).Cpu);
        Assert.Equal(902, merged.Single(s => s.At == Base.AddSeconds(20)).Cpu);
    }

    [Fact]
    public void MergeSnapshotWinsSameAt()
    {
        var local = new[] { Sample(10, marker: 1) };
        var snapshot = new[] { Sample(10, marker: 7) };
        var merged = TelemetryHistory.Merge(local, snapshot);
        Assert.Single(merged);
        Assert.Equal(snapshot[0], merged[0]);
    }

    [Fact]
    public void MergeSortsOutputAndDoesNotMutateInputs()
    {
        var local = Samples(30, 0);
        var snapshot = Samples(20, 10);
        var localCopy = local.ToList();
        var snapshotCopy = snapshot.ToList();
        var merged = TelemetryHistory.Merge(local, snapshot);
        Assert.Equal(new[] { 0, 10, 20, 30 }, merged.Select(s => (int)(s.At - Base).TotalSeconds));
        Assert.Equal(localCopy, local);
        Assert.Equal(snapshotCopy, snapshot);
    }

    [Fact]
    public void MergeTrimsOldestToCapacity()
    {
        var local = Samples(0, 2);
        var snapshot = Samples(4, 6, 8);
        var merged = TelemetryHistory.Merge(local, snapshot, capacity: 3);
        Assert.Equal(Samples(4, 6, 8), merged);
    }

    // --- Protocol ---

    private static byte[] WriteToBytes(IReadOnlyList<HistorySample> samples)
    {
        using var ms = new MemoryStream();
        TelemetryHistoryProtocol.Write(ms, samples);
        return ms.ToArray();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(450)]
    public void ProtocolRoundTrip(int count)
    {
        var samples = Enumerable.Range(0, count).Select(i => Sample(i * 2, i % 7)).ToArray();
        // Give distinct fractional/Kind data a chance to round-trip via ToBinary.
        if (count > 0)
            samples[0] = samples[0] with { At = Base.AddTicks(1234567) };
        var read = TelemetryHistoryProtocol.Read(new MemoryStream(WriteToBytes(samples)));
        Assert.Equal(samples, read);
    }

    [Fact]
    public void ProtocolRejectsBadMagic()
    {
        var bytes = WriteToBytes(Samples(0, 2));
        bytes[0] ^= 0xFF;
        Assert.Throws<InvalidDataException>(() => TelemetryHistoryProtocol.Read(new MemoryStream(bytes)));
    }

    [Fact]
    public void ProtocolRejectsWrongVersion()
    {
        // Version 1 (the pre-CpuPower layout) and any other non-2 version must be rejected.
        foreach (var wrong in new[] { 1, 999 })
        {
            var bytes = WriteToBytes(Samples(0, 2));
            Array.Copy(BitConverter.GetBytes(wrong), 0, bytes, 4, 4);
            Assert.Throws<InvalidDataException>(() => TelemetryHistoryProtocol.Read(new MemoryStream(bytes)));
        }
    }

    [Fact]
    public void HistorySampleCpuPowerDefaultsToZero()
    {
        var sample = new HistorySample(Base, 50, 60, 2000, 2100, 10, 20, 1800, 42.5, 100.0, 4000);
        Assert.Equal(0, sample.CpuPower);
        Assert.Equal(0, default(HistorySample).CpuPower);
    }

    [Fact]
    public void ProtocolRejectsCountAboveMax()
    {
        var bytes = WriteToBytes(Samples(0));
        Array.Copy(BitConverter.GetBytes(TelemetryHistoryProtocol.MaxSamples + 1), 0, bytes, 8, 4);
        Assert.Throws<InvalidDataException>(() => TelemetryHistoryProtocol.Read(new MemoryStream(bytes)));
    }

    [Fact]
    public void ProtocolRejectsTruncatedPayload()
    {
        var bytes = WriteToBytes(Samples(0, 2, 4));
        var truncated = bytes[..^1];
        Assert.Throws<InvalidDataException>(() => TelemetryHistoryProtocol.Read(new MemoryStream(truncated)));
        var headerOnly = bytes[..5];
        Assert.Throws<InvalidDataException>(() => TelemetryHistoryProtocol.Read(new MemoryStream(headerOnly)));
    }

    // --- Named pipe client ---

    [Fact]
    public async Task ClientFetchesSnapshotFromPipe()
    {
        var name = "Nitrous.TelemetryHistory.test." + Guid.NewGuid().ToString("N");
        var expected = Samples(0, 2, 4).ToArray();

        var server = Task.Run(() =>
        {
            using var pipe = new NamedPipeServerStream(
                name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            pipe.WaitForConnection();
            TelemetryHistoryProtocol.Write(pipe, expected);
            pipe.Flush();
        });

        var fetched = await TelemetryHistoryClient.TryFetchAsync(
            timeout: TimeSpan.FromSeconds(5), pipeName: name);
        await server;
        Assert.Equal(expected, fetched);
    }

    [Fact]
    public async Task ClientReturnsNullForMissingPipeWithinTimeout()
    {
        var name = "Nitrous.TelemetryHistory.test." + Guid.NewGuid().ToString("N");
        var sw = Stopwatch.StartNew();
        var fetched = await TelemetryHistoryClient.TryFetchAsync(
            timeout: TimeSpan.FromMilliseconds(300), pipeName: name);
        sw.Stop();
        Assert.Null(fetched);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Took {sw.Elapsed}");
    }
}
