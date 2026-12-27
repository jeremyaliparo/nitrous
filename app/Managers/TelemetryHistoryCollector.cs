using System;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using Nitrous.Diagnostics;
using Nitrous.Enums;
using Nitrous.Ui;

namespace Nitrous.Managers;

/// <summary>
/// Tray-side telemetry history collector: samples the existing overlay sampler on the
/// history poll interval into a ring buffer and serves snapshots over a named pipe.
/// Never touches hardware directly; deep-GPU reads go through
/// <see cref="OverlayTelemetrySampler"/>, which owns the D3 (sleeping GPU) guards.
/// </summary>
internal sealed class TelemetryHistoryCollector : IDisposable
{
    private readonly NvidiaGpuManager _gpuManager;
    private readonly Func<PowerProfile> _activeProfile;
    private readonly string _pipeName;
    private readonly TimeSpan _pollInterval;
    private readonly Func<MonitorMetric, PowerProfile, CancellationToken, Task<OverlayTelemetrySnapshot>>? _sampleOverride;
    private readonly Func<double>? _cpuPowerOverride;

    private readonly TelemetryHistoryRing _ring = new();
    private readonly OverlayTelemetrySampler _sampler = new();
    private readonly CpuPowerSampler _cpuPowerSampler = new();

    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Task? _samplingTask;
    private Task? _serverTask;
    private NamedPipeServerStream? _activeStream;
    private bool _disposed;

    public TelemetryHistoryCollector(
        NvidiaGpuManager gpuManager,
        Func<PowerProfile>? activeProfile = null,
        string? pipeName = null,
        TimeSpan? pollInterval = null,
        Func<MonitorMetric, PowerProfile, CancellationToken, Task<OverlayTelemetrySnapshot>>? sampleOverride = null,
        Func<double>? cpuPowerOverride = null)
    {
        ArgumentNullException.ThrowIfNull(gpuManager);
        _gpuManager = gpuManager;
        _activeProfile = activeProfile ?? (() => default);
        _pipeName = string.IsNullOrWhiteSpace(pipeName) ? TelemetryHistoryProtocol.DefaultPipeName : pipeName;
        _pollInterval = pollInterval ?? TelemetryHistory.PollInterval;
        if (_pollInterval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(pollInterval), "Poll interval must be positive.");
        _sampleOverride = sampleOverride;
        _cpuPowerOverride = cpuPowerOverride;
    }

    internal static MonitorMetric BuildMask(bool deepGpuEnabled, bool deepCpuEnabled)
    {
        var mask = MonitorMetric.CpuTemp | MonitorMetric.CpuFan |
                   MonitorMetric.GpuTemp | MonitorMetric.GpuFan |
                   MonitorMetric.CpuLoad;
        if (deepGpuEnabled)
            mask |= MonitorMetric.GpuLoad | MonitorMetric.GpuClock | MonitorMetric.GpuPower;
        if (deepCpuEnabled)
            mask |= MonitorMetric.CpuClock;
        return mask;
    }

    internal static bool TryMap(OverlayTelemetrySnapshot snapshot, DateTime at, out HistorySample sample, double cpuPower = 0)
    {
        // Mirrors DashboardViewModel.AppendHistory: no temperatures, no sample.
        if (snapshot.CpuTemp <= 0 && snapshot.GpuTemp <= 0)
        {
            sample = default;
            return false;
        }

        sample = new HistorySample(
            at,
            snapshot.CpuTemp,
            Math.Max(0, snapshot.GpuTemp),
            Math.Max(0, snapshot.CpuRpm),
            Math.Max(0, snapshot.GpuRpm),
            Math.Max(0, snapshot.CpuLoad),
            Math.Max(0, snapshot.GpuLoad),
            Math.Max(0, snapshot.GpuClockMhz),
            Math.Max(0, snapshot.GpuPowerW),
            Math.Max(0, snapshot.GpuPowerLimitW),
            Math.Max(0, snapshot.CpuClockMhz),
            Math.Max(0, cpuPower));
        return true;
    }

    internal bool IsRunning
    {
        get
        {
            lock (_gate)
                return !_disposed && _cts is { IsCancellationRequested: false };
        }
    }

    internal int RingCount => _ring.Count;

    internal HistorySample[] SnapshotHistory() => _ring.Snapshot().ToArray();

    public void Start(CancellationToken parentToken)
    {
        CancellationTokenSource? staleCts;
        Task? staleSampling;
        Task? staleServer;
        lock (_gate)
        {
            if (_disposed)
                return;
            if (_cts is { IsCancellationRequested: false })
                return; // already running: idempotent

            staleCts = _cts;
            staleSampling = _samplingTask;
            staleServer = _serverTask;

            var cts = CancellationTokenSource.CreateLinkedTokenSource(parentToken);
            _cts = cts;
            var token = cts.Token;
            _samplingTask = Task.Run(() => SamplingLoopAsync(token));
            _serverTask = Task.Run(() => ServerLoopAsync(token));
        }

        ScheduleCtsDisposal(staleCts, staleSampling, staleServer);
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        NamedPipeServerStream? stream;
        Task? sampling;
        Task? server;
        lock (_gate)
        {
            cts = _cts;
            _cts = null;
            stream = _activeStream;
            _activeStream = null;
            sampling = _samplingTask;
            server = _serverTask;
        }

        try { cts?.Cancel(); } catch { }
        // Disposing the active stream unblocks a pending WaitForConnection promptly.
        try { stream?.Dispose(); } catch { }

        _ring.Clear();

        try { _sampler.Reset(); } catch { }
        try { _cpuPowerSampler.Reset(); } catch { }

        ScheduleCtsDisposal(cts, sampling, server);
    }

    /// <summary>Re-primes the sampler-owned clocks and the RAPL sampler after suspend/resume.</summary>
    public void ResetSamplers()
    {
        try { _sampler.Reset(); } catch { }
        try { _cpuPowerSampler.Reset(); } catch { }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
        }

        // Do not block: Stop cancels and disposes the pipe; tasks unwind in the background.
        Stop();
        try { _sampler.Dispose(); } catch { }
    }

    internal Task WaitForStopAsync()
    {
        Task? sampling;
        Task? server;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            sampling = _samplingTask;
            server = _serverTask;
            cts = _cts;
        }

        if (sampling is null && server is null)
            return Task.CompletedTask;

        return WaitInternalAsync(sampling, server, cts);
    }

    private async Task WaitInternalAsync(Task? sampling, Task? server, CancellationTokenSource? cts)
    {
        try
        {
            if (sampling is not null && server is not null)
                await Task.WhenAll(sampling, server).ConfigureAwait(false);
            else if (sampling is not null)
                await sampling.ConfigureAwait(false);
            else if (server is not null)
                await server.ConfigureAwait(false);
        }
        catch
        {
            // Background loops swallow their own failures; this is belt-and-braces.
        }
        finally
        {
            if (cts is not null)
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_cts, cts))
                        _cts = null;
                }
                try { cts.Dispose(); } catch { }
            }
        }
    }

    private static void ScheduleCtsDisposal(CancellationTokenSource? cts, Task? sampling, Task? server)
    {
        if (cts is null)
            return;

        Task all;
        if (sampling is not null && server is not null)
            all = Task.WhenAll(sampling, server);
        else if (sampling is not null)
            all = sampling;
        else if (server is not null)
            all = server;
        else
        {
            try { cts.Dispose(); } catch { }
            return;
        }

        _ = all.ContinueWith(
            _ => { try { cts.Dispose(); } catch { } },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private async Task SamplingLoopAsync(CancellationToken token)
    {
        try
        {
            using var timer = new PeriodicTimer(_pollInterval);
            var failureLogged = false;

            while (!token.IsCancellationRequested)
            {
                try
                {
                    var deepGpu = SettingsManager.Get("DeepGpuTelemetry", 1) == 1;
                    var deepCpu = SettingsManager.Get("DeepCpuTelemetry", 1) == 1;
                    var mask = BuildMask(deepGpu, deepCpu);
                    var snapshot = _sampleOverride is not null
                        ? await _sampleOverride(mask, _activeProfile(), token).ConfigureAwait(false)
                        : await _sampler.SampleAsync(mask, _gpuManager, _activeProfile(), token, deepGpuOverride: deepGpu).ConfigureAwait(false);

                    double cpuPower = 0;
                    if (deepCpu)
                        cpuPower = _cpuPowerOverride is not null ? _cpuPowerOverride() : (_sampleOverride is null && _cpuPowerSampler.TrySample(out var watts) ? Math.Max(0, watts) : 0);
                    else
                        _cpuPowerSampler.Reset();

                    if (TryMap(snapshot, DateTime.Now, out var sample, cpuPower))
                        _ring.Add(sample);

                    failureLogged = false;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (!failureLogged)
                    {
                        failureLogged = true;
                        Logger.Warn("Telemetry history sampling failed.", ex);
                    }
                }

                if (token.IsCancellationRequested)
                    break;

                bool ticked;
                try
                {
                    ticked = await timer.WaitForNextTickAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }

                if (!ticked)
                    break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            // Never throw from a background task. Normal ticks are already logged
            // (first failure only) inside the loop; this covers timer setup/teardown.
            try { Logger.Warn("Telemetry history sampling loop ended unexpectedly.", ex); } catch { }
        }
    }

    private async Task ServerLoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                NamedPipeServerStream? server = null;
                var served = false;
                try
                {
                    server = new NamedPipeServerStream(
                        _pipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    lock (_gate)
                        _activeStream = server;

                    await server.WaitForConnectionAsync(token).ConfigureAwait(false);

                    TelemetryHistoryProtocol.Write(server, _ring.Snapshot());
                    try { server.Flush(); } catch { }
                    served = true;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    // Normal shutdown.
                }
                catch (ObjectDisposedException) when (token.IsCancellationRequested)
                {
                    // Stop() disposed the active stream to unblock us.
                }
                catch (Exception)
                {
                    // Transient pipe-busy/IO failures: dispose below and retry.
                    if (token.IsCancellationRequested)
                    {
                        // Cancellation raced with disposal.
                    }
                }
                finally
                {
                    if (server is not null)
                    {
                        lock (_gate)
                        {
                            if (ReferenceEquals(_activeStream, server))
                                _activeStream = null;
                        }
                        try { server.Dispose(); } catch { }
                    }
                }

                if (token.IsCancellationRequested)
                    break;

                if (!served)
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(250), token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch
        {
            // Never throw from a background task.
        }
    }
}
