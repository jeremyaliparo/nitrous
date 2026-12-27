using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Nitrous.Diagnostics;
using Nitrous.Ui;

namespace Nitrous.Managers;

/// <summary>
/// In-process DirectX presented-FPS collector. Only the foreground window PID is measured;
/// independent swap chains are not summed. No driver polling, game injection or background service.
/// Consumes DXGI/D3D9 present ETW events directly via advapi32.
/// </summary>
internal sealed class FrameRateMonitor
{
    // Provider GUIDs, IDs and payload layouts verified against PresentMon's generated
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

    private const uint WnodeFlagTracedGuid = 0x00020000;
    private const uint EventTraceIndependentSessionMode = 0x08000000;
    private const uint EventTraceRealTimeMode = 0x00000100;
    private const uint ProcessTraceModeRealTime = 0x100;
    private const uint ProcessTraceModeEventRecord = 0x10000000;
    private const uint ProcessTraceModeRawTimestamp = 0x1000;
    private const uint EventTraceControlStop = 1;
    private const uint EventTraceControlFlush = 3;
    private const uint ErrorAlreadyExists = 183;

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
        // a fresh enable reclaim an orphaned Nitrous trace session after a forced exit.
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
        string? endedMessage = null;
        string? changeMessage = null;
        FrameRateSnapshot result;
        lock (capture.Gate)
        {
            if (capture.ObservedPid != foregroundPid)
            {
                if (capture.Pid != 0)
                    endedMessage = $"Overlay FPS: {capture.TargetName} (pid {capture.Pid}) ended: {capture.TargetStarts} present starts, {capture.TargetFrames} frames accepted.";
                capture.ObservedPid = foregroundPid;
                string name = string.Empty;
                var eligible = foregroundPid > 0 && foregroundPid != Environment.ProcessId &&
                    TryDescribeProcess(foregroundPid, out name) &&
                    !IsExcludedProcess(name, OwnExecutableName);
                var target = eligible ? foregroundPid : 0;
                Volatile.Write(ref capture.Pid, target);
                capture.TargetName = eligible ? name : string.Empty;
                capture.TargetStarts = 0;
                capture.TargetFrames = 0;
                capture.TargetSince = capture.LastTimestampTicks;
                capture.Pending.Clear();
                capture.Chains.Clear();
                if (eligible)
                    changeMessage = $"Overlay FPS: tracking {name} (pid {foregroundPid}).";
                else if (foregroundPid != 0)
                    changeMessage = string.IsNullOrEmpty(name)
                        ? $"Overlay FPS: ignoring foreground pid {foregroundPid}."
                        : $"Overlay FPS: ignoring foreground pid {foregroundPid} ({name}).";
                result = default;
            }
            else if (capture.Pid == 0 || capture.Cancel.IsCancellationRequested)
            {
                result = default;
            }
            else
            {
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
                result = best?.Read(now, (mask & MonitorMetric.LowFps1) != 0,
                    (mask & MonitorMetric.LowFps01) != 0) ?? default;
            }
        }
        if (endedMessage is not null) Logger.Info(endedMessage);
        if (changeMessage is not null) Logger.Info(changeMessage);
        return result;
    }

    private sealed class Capture
    {
        public readonly CancellationTokenSource Cancel = new();
        public readonly object Gate = new();
        public int ObservedPid = -1;
        public int Pid;
        // Raw QPC ticks (ClientContext=1, RAW_TIMESTAMP). TargetSince is a tick value,
        // not a DateTime; 0 means "no event observed yet".
        public long TargetSince;
        public long LastTimestampTicks;
        public long BaseTimestampTicks;
        public readonly Dictionary<int, PendingPresent> Pending = new();
        public readonly Dictionary<(Guid Provider, ulong SwapChain), FrameTimingHistory> Chains = new();
        public bool ReportedDecodeError;
        public string TargetName = string.Empty;
        public int TargetStarts;
        public int TargetFrames;
    }

    private readonly record struct PendingPresent(Guid Provider, int StopId, ulong Chain,
        double Start, bool Ignore);

    /// <summary>Decoded DXGI/D3D9 present event. For starts <see cref="FlagsOrResult"/> is Flags;
    /// for stops it is the HRESULT Result.</summary>
    internal readonly record struct DecodedPresent(bool IsStart, Guid Provider, ulong SwapChain,
        uint FlagsOrResult, bool Ignore)
    {
        public bool IsSuccessfulResult => !IsStart && FlagsOrResult == 0;
    }

    internal static bool TryDecodePresent(Guid provider, int eventId, ReadOnlySpan<byte> payload,
        out DecodedPresent decoded, bool is32Bit = false)
    {
        decoded = default;
        bool dxgi = provider == Dxgi;
        if (!dxgi && provider != D3d9) return false;
        bool isStart = dxgi ? eventId is 42 or 55 : eventId == 1;
        bool isStop = dxgi ? eventId is 43 or 56 : eventId == 2;
        if (!isStart && !isStop) return false;

        if (isStart)
        {
            // pIDXGISwapChain / pSwapchain (pointer @0), Flags (uint after pointer);
            // 32-bit WoW64 events carry 4-byte pointers (EVENT_HEADER_FLAG_32_BIT_HEADER).
            int ptrSize = is32Bit ? 4 : 8;
            if (payload.Length < ptrSize + 4) return false;
            ulong chain = is32Bit
                ? BinaryPrimitives.ReadUInt32LittleEndian(payload)
                : BinaryPrimitives.ReadUInt64LittleEndian(payload);
            uint flags = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(ptrSize, 4));
            // DXGI_PRESENT_TEST (bit 1) / D3DPRESENT_DONOTFLIP (bit 4) are not presented frames.
            bool ignore = chain == 0 || (dxgi ? (flags & 1) != 0 : (flags & 4) != 0);
            decoded = new DecodedPresent(true, provider, chain, flags, ignore);
            return true;
        }

        // Result (uint @0); min 4 bytes.
        if (payload.Length < 4) return false;
        uint result = BinaryPrimitives.ReadUInt32LittleEndian(payload);
        decoded = new DecodedPresent(false, provider, 0, result, false);
        return true;
    }

    private static unsafe void CaptureEvents(Capture capture)
    {
        var token = capture.Cancel.Token;
        if (token.IsCancellationRequested) return;

        IntPtr startProps = IntPtr.Zero, stopProps = IntPtr.Zero, flushProps = IntPtr.Zero;
        IntPtr logfilePtr = IntPtr.Zero, loggerNamePtr = IntPtr.Zero;
        ulong sessionHandle = 0, traceHandle = ulong.MaxValue;
        CancellationTokenRegistration registration = default;
        EventRecordCallbackDelegate? callback = null;
        try
        {
            startProps = AllocProperties();
            stopProps = AllocProperties();
            flushProps = AllocProperties();

            uint rc = StartTraceW(out sessionHandle, SessionName, startProps);
            if (rc == ErrorAlreadyExists)
            {
                // Orphaned session from a previous (crashed/killed) run: reclaim it and retry once.
                ControlTraceW(0, SessionName, stopProps, EventTraceControlStop);
                Thread.Sleep(100);
                sessionHandle = 0;
                rc = StartTraceW(out sessionHandle, SessionName, startProps);
            }
            if (rc != 0) throw new Win32Exception((int)rc);

            var dxgi = Dxgi;
            var d3d9 = D3d9;
            var parameters = new EnableTraceParameters { Version = 2 };
            rc = EnableTraceEx2(sessionHandle, ref dxgi, 1, 5, GraphicsEvents, 0, 0,
                (IntPtr)(&parameters));
            if (rc != 0) throw new Win32Exception((int)rc);
            rc = EnableTraceEx2(sessionHandle, ref d3d9, 1, 5, GraphicsEvents, 0, 0,
                (IntPtr)(&parameters));
            if (rc != 0) throw new Win32Exception((int)rc);

            if (token.IsCancellationRequested) return;

            callback = record =>
            {
                try { HandleNativeEvent(capture, record); }
                catch { /* Never let an exception escape the native ETW callback. */ }
            };

            logfilePtr = (IntPtr)NativeMemory.AllocZeroed((nuint)sizeof(EventTraceLogfileW));
            loggerNamePtr = Marshal.StringToCoTaskMemUni(SessionName);
            var logfile = (EventTraceLogfileW*)logfilePtr;
            logfile->LoggerName = loggerNamePtr;
            logfile->LogFileMode = ProcessTraceModeRealTime | ProcessTraceModeEventRecord |
                ProcessTraceModeRawTimestamp;
            logfile->EventRecordCallback = Marshal.GetFunctionPointerForDelegate(callback);
            logfile->Context = IntPtr.Zero;

            ulong opened = OpenTraceW(logfilePtr);
            if (opened == ulong.MaxValue) throw new Win32Exception(Marshal.GetLastWin32Error());
            traceHandle = opened;

            Logger.Info("Overlay FPS: monitoring DirectX presentation events (500 ms refresh).");
            // ETW's normal real-time buffer flush can take around a second for sparse streams.
            // Flush only while an eligible foreground target exists. Keep this off UI/hardware
            // sampling threads; no GPU provider or driver query is involved.
            using var flushCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            var flush = Task.Run(() => FlushLoopAsync(flushProps, capture, flushCts.Token));
            uint processRc;
            try
            {
                registration = token.Register(() =>
                {
                    try { ControlTraceW(0, SessionName, stopProps, EventTraceControlStop); }
                    catch { /* Stop is best-effort; ProcessTrace exits when the session stops. */ }
                });
                if (token.IsCancellationRequested)
                {
                    // Register already fired if cancellation raced us; ProcessTrace on a
                    // stopped session returns promptly. Nothing extra needed.
                }
                processRc = ProcessTrace(new[] { traceHandle }, 1, IntPtr.Zero, IntPtr.Zero);
            }
            finally
            {
                flushCts.Cancel();
                flush.GetAwaiter().GetResult();
                registration.Dispose();
            }
            if (processRc != 0 && !token.IsCancellationRequested)
                throw new Win32Exception((int)processRc);
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                Logger.Warn("Overlay FPS: ETW capture unavailable; other metrics will continue.", ex);
        }
        finally
        {
            string? stoppedMessage = null;
            lock (capture.Gate)
            {
                if (capture.Pid != 0)
                    stoppedMessage = $"Overlay FPS: {capture.TargetName} (pid {capture.Pid}) stopped: {capture.TargetStarts} present starts, {capture.TargetFrames} frames accepted.";
                capture.Pending.Clear();
                capture.Chains.Clear();
            }
            if (stoppedMessage is not null) Logger.Info(stoppedMessage);
            if (sessionHandle != 0 && stopProps != IntPtr.Zero)
            {
                try { ControlTraceW(0, SessionName, stopProps, EventTraceControlStop); }
                catch { }
            }
            if (traceHandle is not 0 and not ulong.MaxValue)
            {
                try { CloseTrace(traceHandle); } catch { }
            }
            if (logfilePtr != IntPtr.Zero) NativeMemory.Free((void*)logfilePtr);
            if (loggerNamePtr != IntPtr.Zero) Marshal.FreeCoTaskMem(loggerNamePtr);
            if (startProps != IntPtr.Zero) NativeMemory.Free((void*)startProps);
            if (stopProps != IntPtr.Zero) NativeMemory.Free((void*)stopProps);
            if (flushProps != IntPtr.Zero) NativeMemory.Free((void*)flushProps);
            GC.KeepAlive(callback);
        }
    }

    private static unsafe IntPtr AllocProperties()
    {
        int structSize = sizeof(EventTraceProperties);
        int total = structSize + (SessionName.Length + 1) * 2;
        IntPtr ptr = (IntPtr)NativeMemory.AllocZeroed((nuint)total);
        var props = (EventTraceProperties*)ptr;
        props->Wnode.BufferSize = (uint)total;
        props->Wnode.Flags = WnodeFlagTracedGuid;
        props->Wnode.ClientContext = 1; // QPC timestamps
        props->BufferSize = 64;
        props->MinimumBuffers = 128;
        props->MaximumBuffers = 170; // ~8.5 MB at 64 KB/buffer, matching the old 8 MB session
        props->LogFileMode = EventTraceIndependentSessionMode | EventTraceRealTimeMode;
        props->FlushTimer = 1;
        props->LogFileNameOffset = 0;
        props->LoggerNameOffset = (uint)structSize;
        char* name = (char*)((byte*)ptr + structSize);
        for (int i = 0; i < SessionName.Length; i++) name[i] = SessionName[i];
        name[SessionName.Length] = '\0';
        return ptr;
    }

    private static async Task FlushLoopAsync(IntPtr flushProps, Capture capture, CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(FlushIntervalMs));
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                if (Volatile.Read(ref capture.Pid) == 0) continue;
                ControlTraceW(0, SessionName, flushProps, EventTraceControlFlush);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                Logger.Warn("Overlay FPS: fast ETW flush unavailable; using normal ETW buffering.", ex);
        }
    }

    private static unsafe void HandleNativeEvent(Capture capture, EventRecord* record)
    {
        try
        {
            if (record is null) return;
            var header = record->EventHeader;
            long ticks = header.TimeStamp;
            string? firstFrameMessage = null;
            lock (capture.Gate)
            {
                if (capture.BaseTimestampTicks == 0) capture.BaseTimestampTicks = ticks;
                if (ticks > capture.LastTimestampTicks) capture.LastTimestampTicks = ticks;
                if (capture.Cancel.IsCancellationRequested) return;
                if (capture.Pid == 0 || header.ProcessId != capture.Pid ||
                    ticks < capture.TargetSince) return;

                var provider = header.ProviderId;
                int id = header.Id;
                bool dxgi = provider == Dxgi;
                bool isStart = dxgi ? id is 42 or 55 : provider == D3d9 && id == 1;
                bool isStop = dxgi ? id is 43 or 56 : provider == D3d9 && id == 2;
                if (!isStart && !isStop) return;
                if (isStart) capture.TargetStarts++;

                var thread = header.ThreadId;
                double time = (ticks - capture.BaseTimestampTicks) * 1000.0 / Stopwatch.Frequency;
                ReadOnlySpan<byte> payload = record->UserData == IntPtr.Zero || record->UserDataLength == 0
                    ? ReadOnlySpan<byte>.Empty
                    : new ReadOnlySpan<byte>((void*)record->UserData, record->UserDataLength);

                if (!TryDecodePresent(provider, id, payload, out var decoded,
                    is32Bit: (header.Flags & 0x0020) != 0))
                {
                    if (isStart) capture.Pending.Remove(thread);
                    else if (capture.Pending.TryGetValue(thread, out var stale) &&
                             stale.Provider == provider && stale.StopId == id)
                        capture.Pending.Remove(thread);
                    return;
                }

                if (isStart)
                {
                    // Some runtimes nest an MPO present in another present. Count the outer pair only.
                    if (capture.Pending.TryGetValue(thread, out var previous) &&
                        previous.StopId != id + 1 && time - previous.Start < FrameTimingHistory.StaleMs)
                        return;
                    if (capture.Pending.Count >= MaxPending) capture.Pending.Clear();
                    capture.Pending[thread] = new PendingPresent(provider, id + 1,
                        decoded.SwapChain, time, decoded.Ignore);
                    return;
                }

                if (!capture.Pending.TryGetValue(thread, out var pending) ||
                    pending.Provider != provider || pending.StopId != id) return;
                capture.Pending.Remove(thread);
                // S_OK only: don't count test, failed, occluded or otherwise non-successful submissions.
                if (pending.Ignore || !decoded.IsSuccessfulResult ||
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
                capture.TargetFrames++;
                if (capture.TargetFrames == 1)
                    firstFrameMessage = $"Overlay FPS: first frame from {capture.TargetName} (pid {capture.Pid}).";
            }
            if (firstFrameMessage is not null) Logger.Info(firstFrameMessage);
        }
        catch (Exception ex)
        {
            if (!capture.ReportedDecodeError)
            {
                capture.ReportedDecodeError = true;
                Logger.Warn("Overlay FPS: graphics event could not be decoded.", ex);
            }
        }
    }

    private static int ForegroundPid()
    {
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero || window == GetShellWindow()) return 0;
        GetWindowThreadProcessId(window, out uint pid);
        return pid == Environment.ProcessId ? 0 : (int)pid;
    }

    private static bool TryDescribeProcess(int pid, out string name)
    {
        name = string.Empty;
        if (pid <= 0) return false;
        try
        {
            using var process = Process.GetProcessById(pid);
            name = process.ProcessName;
            return true;
        }
        catch
        {
            // The window may have closed while we looked up its PID.
            name = string.Empty;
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

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint StartTraceW(out ulong traceHandle, string instanceName, IntPtr properties);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern uint EnableTraceEx2(ulong traceHandle, ref Guid providerId, uint controlCode,
        byte level, ulong matchAnyKeyword, ulong matchAllKeyword, uint timeout, IntPtr parameters);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ulong OpenTraceW(IntPtr logfile);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern uint ProcessTrace(ulong[] handles, uint handleCount,
        IntPtr startTime, IntPtr endTime);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint ControlTraceW(ulong traceHandle, string? instanceName,
        IntPtr properties, uint controlCode);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern uint CloseTrace(ulong traceHandle);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private unsafe delegate void EventRecordCallbackDelegate(EventRecord* record);

    [StructLayout(LayoutKind.Sequential)]
    internal struct WnodeHeader
    {
        public uint BufferSize;
        public uint ProviderId;
        public ulong HistoricalContext;
        public ulong TimeStamp;
        public Guid Guid;
        public uint ClientContext;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EventTraceProperties
    {
        public WnodeHeader Wnode;
        public uint BufferSize;
        public uint MinimumBuffers;
        public uint MaximumBuffers;
        public uint MaximumFileSize;
        public uint LogFileMode;
        public uint FlushTimer;
        public uint EnableFlags;
        public int AgeLimit;
        public uint NumberOfBuffers;
        public uint FreeBuffers;
        public uint EventsLost;
        public uint BuffersWritten;
        public uint LogBuffersLost;
        public uint RealTimeBuffersLost;
        public IntPtr LoggerThreadId;
        public uint LogFileNameOffset;
        public uint LoggerNameOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EnableTraceParameters
    {
        public uint Version;
        public uint EnableProperty;
        public uint ControlFlags;
        public Guid SourceId;
        public IntPtr EnableFilterDesc;
        public int FilterDescCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EventHeader
    {
        public ushort Size;
        public ushort HeaderType;
        public ushort Flags;
        public ushort EventProperty;
        public int ThreadId;
        public int ProcessId;
        public long TimeStamp;
        public Guid ProviderId;
        public ushort Id;
        public byte Version;
        public byte Channel;
        public byte Level;
        public byte Opcode;
        public ushort Task;
        public ulong Keyword;
        public uint KernelTime;
        public uint UserTime;
        public Guid ActivityId;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EventRecord
    {
        public EventHeader EventHeader;
        public uint BufferContext;
        public ushort ExtendedDataCount;
        public ushort UserDataLength;
        public IntPtr ExtendedData;
        public IntPtr UserData;
        public IntPtr UserContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EventTraceHeader
    {
        public ushort Size;
        public ushort FieldTypeFlags;
        public byte Type;
        public byte Level;
        public ushort Version;
        public int ThreadId;
        public int ProcessId;
        public long TimeStamp;
        public Guid Guid;
        public uint KernelTime;
        public uint UserTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EventTrace
    {
        public EventTraceHeader Header;
        public uint InstanceId;
        public uint ParentInstanceId;
        public Guid ParentGuid;
        public IntPtr MofData;
        public int MofLength;
        public uint BufferContext;
    }

    // TRACE_LOGFILE_HEADER fields incl. TIME_ZONE_INFORMATION (0xAC bytes); opaque here.
    [System.Runtime.CompilerServices.InlineArray(280)]
    [StructLayout(LayoutKind.Sequential)]
    internal struct TraceLogfileHeader
    {
        private byte _reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EventTraceLogfileW
    {
        public IntPtr LogFileName;
        public IntPtr LoggerName;
        public long CurrentTime;
        public uint BuffersRead;
        public uint LogFileMode;
        public EventTrace CurrentEvent;
        public TraceLogfileHeader LogfileHeader;
        public IntPtr BufferCallback;
        public uint BufferSize;
        public uint Filled;
        public uint EventsLost;
        public IntPtr EventRecordCallback;
        public uint IsKernelTrace;
        public IntPtr Context;
    }
}
