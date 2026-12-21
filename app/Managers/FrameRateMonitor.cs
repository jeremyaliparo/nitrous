using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;
using Nitrous.Diagnostics;
using Nitrous.Ui;

namespace Nitrous.Managers;

/// <summary>
/// In-process DirectX presented-FPS collector. Only the foreground window PID is measured;
/// independent swap chains are not summed. No driver polling, game injection or background service.
/// </summary>
internal sealed class FrameRateMonitor
{
    // Provider GUIDs, IDs and payload names verified against PresentMon's generated
    // Microsoft_Windows_DXGI.h / Microsoft_Windows_D3D9.h and Handle*Event in
    // https://github.com/GameTechDev/PresentMon/tree/main/PresentData.
    private static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3d9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private const ulong GraphicsEvents = 0x8000000000000002;
    private const string SessionName = "Nitrous-FrameRate";
    internal const int RefreshIntervalMs = 500;
    private const int FlushIntervalMs = RefreshIntervalMs;
    private static readonly string OwnExecutableName = Path.GetFileNameWithoutExtension(Environment.ProcessPath) ?? "Nitrous";
    private const int MaxChains = 8;
    private const int MaxPending = 128;

    // Calls to SetEnabled are serialized by the tray's overlay gate. Read may run concurrently.
    private volatile Capture? _capture;
    private Task _worker = Task.CompletedTask;

    public void SetEnabled(bool enabled)
    {
        if (enabled == (_capture is not null)) return;
        if (!enabled)
        {
            var old = _capture!;
            _capture = null;
            try { old.Cancel.Cancel(); }
            catch (Exception ex) { Logger.Warn("Overlay FPS: trace stop failed.", ex); }
            _ = _worker.ContinueWith(_ => old.Cancel.Dispose(), TaskScheduler.Default);
            return;
        }

        var capture = new Capture();
        var previous = _worker;
        _capture = capture;
        // Serialize session lifetime, including rapid off/on toggles. The stable name also lets
        // TraceEvent reclaim an orphaned Nitrous trace session after a forced exit.
        _worker = Task.Factory.StartNew(() =>
        {
            previous.GetAwaiter().GetResult();
            CaptureEvents(capture);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public FrameRateSnapshot Read(MonitorMetric mask)
    {
        var capture = _capture;
        if (capture is null) return default;
        var foregroundPid = ForegroundPid();
        lock (capture.Gate)
        {
            if (capture.ObservedPid != foregroundPid)
            {
                capture.ObservedPid = foregroundPid;
                var target = IsEligiblePid(foregroundPid) ? foregroundPid : 0;
                Volatile.Write(ref capture.Pid, target);
                capture.TargetSince = DateTime.UtcNow;
                capture.Pending.Clear();
                capture.Chains.Clear();
                return default;
            }
            if (capture.Pid == 0 || capture.Cancel.IsCancellationRequested) return default;

            var now = Environment.TickCount64;
            FrameTimingHistory? best = null;
            int bestCount = 0;
            // Prefer a sustained active swap chain over a short burst from a secondary chain.
            // Do not sum game, UI, video and other streams together.
            foreach (var history in capture.Chains.Values)
            {
                var count = history.RecentFrameCount(now);
                if (count > bestCount)
                {
                    best = history;
                    bestCount = count;
                }
            }
            return best?.Read(now, (mask & MonitorMetric.LowFps1) != 0,
                (mask & MonitorMetric.LowFps01) != 0) ?? default;
        }
    }

    private sealed class Capture
    {
        public readonly CancellationTokenSource Cancel = new();
        public readonly object Gate = new();
        public int ObservedPid = -1;
        public int Pid;
        public DateTime TargetSince = DateTime.UtcNow;
        public readonly Dictionary<int, PendingPresent> Pending = new();
        public readonly Dictionary<(Guid Provider, ulong SwapChain), FrameTimingHistory> Chains = new();
        public bool ReportedDecodeError;
        public int EventsLost;
    }

    private readonly record struct PendingPresent(Guid Provider, int StopId, ulong Chain,
        double Start, bool Ignore);

    private static void CaptureEvents(Capture capture)
    {
        var token = capture.Cancel.Token;
        if (token.IsCancellationRequested) return;
        try
        {
            using var session = new TraceEventSession(SessionName)
            {
                StopOnDispose = true,
                BufferSizeMB = 8
            };
            session.EnableProvider(Dxgi, TraceEventLevel.Verbose, GraphicsEvents,
                new TraceEventProviderOptions { EventIDsToEnable = new List<int> { 42, 43, 55, 56 } });
            session.EnableProvider(D3d9, TraceEventLevel.Verbose, GraphicsEvents,
                new TraceEventProviderOptions { EventIDsToEnable = new List<int> { 1, 2 } });
            using var registration = token.Register(() => session.Stop(noThrow: true));
            if (token.IsCancellationRequested) return;
            var source = session.Source;
            source.Dynamic.All += data =>
            {
                try
                {
                    lock (capture.Gate)
                    {
                        if (token.IsCancellationRequested) return;
                        var lost = source.EventsLost;
                        if (capture.EventsLost != lost)
                        {
                            capture.EventsLost = lost;
                            capture.Pending.Clear();
                            capture.Chains.Clear();
                        }
                        HandleEvent(capture, data);
                    }
                }
                catch (Exception ex)
                {
                    if (!capture.ReportedDecodeError)
                    {
                        capture.ReportedDecodeError = true;
                        Logger.Warn("Overlay FPS: graphics event could not be decoded.", ex);
                    }
                }
            };
            Logger.Info("Overlay FPS: monitoring DirectX presentation events (500 ms refresh).");
            // ETW's normal real-time buffer flush can take around a second for sparse streams.
            // Flush only while an eligible foreground target exists. Keep this off UI/hardware
            // sampling threads; no GPU provider or driver query is involved.
            using var flushCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            var flush = Task.Run(() => FlushLoopAsync(session, capture, flushCts.Token));
            try { source.Process(); }
            finally
            {
                flushCts.Cancel();
                flush.GetAwaiter().GetResult();
            }
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                Logger.Warn("Overlay FPS: ETW capture unavailable; other metrics will continue.", ex);
        }
        finally
        {
            lock (capture.Gate)
            {
                capture.Pending.Clear();
                capture.Chains.Clear();
            }
        }
    }

    private static async Task FlushLoopAsync(TraceEventSession session, Capture capture, CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(FlushIntervalMs));
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                if (Volatile.Read(ref capture.Pid) == 0) continue;
                session.Flush();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                Logger.Warn("Overlay FPS: fast ETW flush unavailable; using normal ETW buffering.", ex);
        }
    }

    private static void HandleEvent(Capture capture, TraceEvent data)
    {
        if (capture.Pid == 0 || data.ProcessID != capture.Pid ||
            data.TimeStamp.ToUniversalTime() < capture.TargetSince) return;
        var provider = data.ProviderGuid;
        bool dxgi = provider == Dxgi;
        if (!dxgi && provider != D3d9) return;

        var id = (int)data.ID;
        bool start = dxgi ? id is 42 or 55 : id == 1;
        bool stop = dxgi ? id is 43 or 56 : id == 2;
        if (!start && !stop) return;
        var thread = data.ThreadID;
        var time = data.TimeStampRelativeMSec;
        if (start)
        {
            // Some runtimes nest an MPO present in another present. Count the outer pair only.
            if (capture.Pending.TryGetValue(thread, out var previous) &&
                previous.StopId != id + 1 && time - previous.Start < FrameTimingHistory.StaleMs)
                return;
            if (capture.Pending.Count >= MaxPending) capture.Pending.Clear();
            var chain = data.PayloadByName(dxgi ? "pIDXGISwapChain" : "pSwapchain");
            var flags = data.PayloadByName("Flags");
            if (chain is null || flags is null)
            {
                capture.Pending.Remove(thread);
                return;
            }
            ulong address = ToUnsigned(chain);
            var flagBits = ToUnsigned(flags);
            bool ignore = address == 0 || (dxgi ? (flagBits & 1) != 0 : (flagBits & 4) != 0);
            capture.Pending[thread] = new PendingPresent(provider, id + 1, address, time, ignore);
            return;
        }

        if (!capture.Pending.TryGetValue(thread, out var pending) ||
            pending.Provider != provider || pending.StopId != id) return;
        capture.Pending.Remove(thread);
        // S_OK only: don't count test, failed, occluded or otherwise non-successful submissions.
        var result = data.PayloadByName("Result");
        if (pending.Ignore || result is null || ToUnsigned(result) != 0 ||
            time < pending.Start || time - pending.Start > FrameTimingHistory.StaleMs) return;

        var key = (provider, pending.Chain);
        if (!capture.Chains.TryGetValue(key, out var history))
        {
            if (capture.Chains.Count >= MaxChains)
            {
                var oldest = capture.Chains.MinBy(pair => pair.Value.LastArrival).Key;
                capture.Chains.Remove(oldest);
            }
            history = new FrameTimingHistory();
            capture.Chains.Add(key, history);
        }
        history.Add(pending.Start, Environment.TickCount64);
    }

    private static ulong ToUnsigned(object value) => value switch
    {
        IntPtr pointer => unchecked((ulong)pointer.ToInt64()),
        UIntPtr pointer => pointer.ToUInt64(),
        int signed => unchecked((uint)signed),
        long signed => unchecked((ulong)signed),
        _ => Convert.ToUInt64(value)
    };

    private static int ForegroundPid()
    {
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero || window == GetShellWindow()) return 0;
        GetWindowThreadProcessId(window, out uint pid);
        return pid == Environment.ProcessId ? 0 : (int)pid;
    }

    private static bool IsEligiblePid(int pid)
    {
        if (pid <= 0 || pid == Environment.ProcessId) return false;
        try
        {
            using var process = Process.GetProcessById(pid);
            return !IsExcludedProcess(process.ProcessName, OwnExecutableName);
        }
        catch
        {
            // The window may have closed while we looked up its PID.
            return false;
        }
    }

    internal static bool IsExcludedProcess(string? processName, string ownExecutableName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return true;
        // Dashboard and tray are separate instances of the same executable, including
        // arbitrary renamed builds. Other Nitrous versions are also excluded.
        if (processName.Equals(ownExecutableName, StringComparison.OrdinalIgnoreCase) ||
            processName.Equals("Nitrous", StringComparison.OrdinalIgnoreCase) ||
            processName.StartsWith("Nitrous-", StringComparison.OrdinalIgnoreCase)) return true;
        return processName.ToLowerInvariant() is "explorer" or "dwm" or "shellexperiencehost" or
            "startmenuexperiencehost" or "searchhost" or "textinputhost" or "lockapp";
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
}
