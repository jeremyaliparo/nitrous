using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Nitrous.Managers;

internal static class TelemetryHistoryProtocol
{
    public const int MaxSamples = TelemetryHistory.Capacity;

    private const int Magic = 0x5348544E; // "NTHS"
    private const int Version = 2;

    public static string DefaultPipeName =>
        "Nitrous.TelemetryHistory." + Process.GetCurrentProcess().SessionId;

    public static void Write(Stream stream, IReadOnlyList<HistorySample> samples)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Count > MaxSamples)
            throw new InvalidDataException($"Too many samples: {samples.Count} > {MaxSamples}.");

        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        writer.Write(Version);
        writer.Write(samples.Count);
        foreach (var s in samples)
        {
            writer.Write(s.At.ToBinary());
            writer.Write(s.Cpu);
            writer.Write(s.Gpu);
            writer.Write(s.CpuRpm);
            writer.Write(s.GpuRpm);
            writer.Write(s.CpuUsage);
            writer.Write(s.GpuUsage);
            writer.Write(s.GpuClock);
            writer.Write(s.GpuPower);
            writer.Write(s.GpuPowerLimit);
            writer.Write(s.CpuClock);
            writer.Write(s.CpuPower);
        }
        writer.Flush();
    }

    public static HistorySample[] Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        try
        {
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            int magic = reader.ReadInt32();
            if (magic != Magic)
                throw new InvalidDataException("Invalid telemetry history magic.");
            int version = reader.ReadInt32();
            if (version != Version)
                throw new InvalidDataException($"Unsupported telemetry history version: {version}.");
            int count = reader.ReadInt32();
            if (count < 0 || count > MaxSamples)
                throw new InvalidDataException($"Invalid telemetry history sample count: {count}.");

            var result = new HistorySample[count];
            for (int i = 0; i < count; i++)
            {
                long atBinary = reader.ReadInt64();
                DateTime at;
                try { at = DateTime.FromBinary(atBinary); }
                catch (ArgumentException ex) { throw new InvalidDataException("Invalid sample timestamp.", ex); }
                result[i] = new HistorySample(
                    at,
                    reader.ReadInt32(),
                    reader.ReadInt32(),
                    reader.ReadInt32(),
                    reader.ReadInt32(),
                    reader.ReadInt32(),
                    reader.ReadInt32(),
                    reader.ReadInt32(),
                    reader.ReadDouble(),
                    reader.ReadDouble(),
                    reader.ReadInt32(),
                    reader.ReadDouble());
            }
            return result;
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException("Truncated telemetry history payload.", ex);
        }
    }
}

internal static class TelemetryHistoryClient
{
    public static async Task<HistorySample[]?> TryFetchAsync(
        TimeSpan? timeout = null,
        string? pipeName = null,
        CancellationToken cancellationToken = default)
    {
        var effectiveTimeout = timeout ?? TimeSpan.FromMilliseconds(300);
        var name = pipeName ?? TelemetryHistoryProtocol.DefaultPipeName;
        try
        {
            // Blocking connect/read must not run on the caller's (UI) thread.
            return await Task.Run(() => Fetch(name, effectiveTimeout, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    private static HistorySample[]? Fetch(string pipeName, TimeSpan timeout, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int timeoutMs = (int)Math.Clamp(timeout.TotalMilliseconds, 1, int.MaxValue);
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.In);
        client.Connect(timeoutMs);
        cancellationToken.ThrowIfCancellationRequested();
        return TelemetryHistoryProtocol.Read(client);
    }
}
