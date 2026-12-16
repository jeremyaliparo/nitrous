using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Threading;
using System.Threading.Tasks;
using Nitrous.Diagnostics;

namespace Nitrous.Managers;

/// <summary>
/// Push-based process start/stop notifications from WMI's <c>Win32_ProcessStartTrace</c> and
/// <c>Win32_ProcessStopTrace</c>. WMI receives these from the kernel's process-notify path, so this
/// is not a polling query; the tray only wakes when a process actually starts or stops.
///
/// One snapshot is taken when the subscription starts (to include apps already running) and again
/// after a WMI restart or a resume, because events can be missed while the subscription is down.
/// </summary>
internal sealed class ProcessEventWatcher : IDisposable
{
    private static readonly TimeSpan RestartDelay = TimeSpan.FromSeconds(5);

    private readonly object _gate = new();
    private readonly Dictionary<string, int> _counts = new(StringComparer.OrdinalIgnoreCase);

    private ManagementEventWatcher? _startWatcher;
    private ManagementEventWatcher? _stopWatcher;
    private string[] _executables = [];
    private bool _stopping;
    private int _restarting;

    /// <summary>Raised for every process start/stop with the executable name (no extension).</summary>
    public event Action<string, bool>? ProcessChanged;

    /// <summary>Raised after a fresh snapshot, so the consumer can reconcile missed events.</summary>
    public event Action? Resynced;

    public bool IsRunning { get; private set; }

    /// <summary>
    /// Watches only the named executables (file names with extension). The filter matters: with no
    /// filter WMI marshals every process start/stop on the system into this process, and each one
    /// carries native memory that is only released at the next collection - which made an idle tray
    /// grow by tens of MB per minute. An empty list is not watched at all.
    /// </summary>
    public bool Start(IReadOnlyCollection<string> executables)
    {
        lock (_gate)
        {
            if (IsRunning) return true;
            if (executables.Count == 0) return false;

            _executables = [.. executables];

            try
            {
                _startWatcher = Create("Win32_ProcessStartTrace", OnProcessStarted);
                _stopWatcher = Create("Win32_ProcessStopTrace", OnProcessStopped);
                _startWatcher.Start();
                _stopWatcher.Start();
                SnapshotLocked();
                IsRunning = true;
                Logger.Info($"App profiles: process events active for {_executables.Length} app(s) " +
                            $"({_counts.Count} processes tracked).");
                return true;
            }
            catch (Exception ex)
            {
                Logger.Warn("App profiles: process event subscription failed.", ex);
                DisposeWatchersLocked();
                IsRunning = false;
                return false;
            }
        }
    }

    /// <summary>The current running names; a copy, so the caller can evaluate without the lock.</summary>
    public HashSet<string> RunningNames()
    {
        lock (_gate)
            return new HashSet<string>(_counts.Keys, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Replaces the tracked counts with a fresh process snapshot. Call after resume/WMI restart.</summary>
    public void Resync()
    {
        lock (_gate)
        {
            if (!IsRunning) return;
            SnapshotLocked();
        }

        RaiseResynced();
    }

    public void Dispose()
    {
        _stopping = true;
        lock (_gate)
        {
            DisposeWatchersLocked();
            IsRunning = false;
            _counts.Clear();
        }
    }

    private ManagementEventWatcher Create(string eventClass, EventArrivedEventHandler handler)
    {
        var watcher = new ManagementEventWatcher(
            new ManagementScope(@"\\.\root\cimv2"),
            new WqlEventQuery(Query(eventClass)));
        watcher.EventArrived += handler;
        watcher.Stopped += OnWatcherStopped;
        return watcher;
    }

    /// <summary>
    /// WQL for the watched executables. WMI filters intrinsic trace events itself, so the process
    /// only receives the app starts and stops it cares about.
    /// </summary>
    private string Query(string eventClass) => BuildWqlQuery(eventClass, _executables);

    /// <summary>
    /// WQL for the watched executables. WMI filters intrinsic trace events itself, so the process
    /// only receives the app starts and stops it cares about.
    /// </summary>
    internal static string BuildWqlQuery(string eventClass, string[] executables)
    {
        if (executables.Length == 0) return $"SELECT * FROM {eventClass}";

        var predicate = string.Join(" OR ",
            executables.Select(name =>
                $"ProcessName = '{name.Replace("\\", "\\\\").Replace("'", "\\'")}'"));
        return $"SELECT * FROM {eventClass} WHERE {predicate}";
    }

    private void OnProcessStarted(object sender, EventArrivedEventArgs e)
    {
        try
        {
            var name = Normalize(e.NewEvent["ProcessName"]);
            if (name.Length == 0) return;

            lock (_gate)
            {
                _counts.TryGetValue(name, out var count);
                _counts[name] = count + 1;
            }

            RaiseChanged(name, started: true);
        }
        finally
        {
            // Release the event's COM object now instead of leaving it to the finalizer.
            try { e.NewEvent?.Dispose(); } catch { }
        }
    }

    private void OnProcessStopped(object sender, EventArrivedEventArgs e)
    {
        try
        {
            var name = Normalize(e.NewEvent["ProcessName"]);
            if (name.Length == 0) return;

            lock (_gate)
            {
                if (_counts.TryGetValue(name, out var count))
                {
                    if (count <= 1) _counts.Remove(name);
                    else _counts[name] = count - 1;
                }
            }

            RaiseChanged(name, started: false);
        }
        finally
        {
            try { e.NewEvent?.Dispose(); } catch { }
        }
    }

    private void OnWatcherStopped(object? sender, StoppedEventArgs e)
    {
        if (_stopping) return;
        if (Interlocked.Exchange(ref _restarting, 1) != 0) return;

        Logger.Warn("App profiles: the process event subscription stopped; resubscribing.");
        _ = Task.Run(async () =>
        {
            try
            {
                TimeSpan[] delays = [RestartDelay, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30)];
                foreach (var delay in delays)
                {
                    await Task.Delay(delay).ConfigureAwait(false);
                    if (_stopping) return;

                    lock (_gate)
                    {
                        DisposeWatchersLocked();
                        IsRunning = false;
                    }

                    if (Start(_executables))
                    {
                        RaiseResynced();
                        return;
                    }
                }

                Logger.Warn("App profiles: could not resubscribe to process events after retries.");
            }
            finally
            {
                Interlocked.Exchange(ref _restarting, 0);
            }
        });
    }

    private void SnapshotLocked()
    {
        _counts.Clear();

        HashSet<string>? watched = null;
        if (_executables.Length > 0)
        {
            watched = new HashSet<string>(_executables.Length, StringComparer.OrdinalIgnoreCase);
            foreach (var exe in _executables)
            {
                var normalized = Normalize(exe);
                if (normalized.Length > 0) watched.Add(normalized);
            }
        }

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var name = process.ProcessName;
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (watched is not null && !watched.Contains(name)) continue;

                _counts.TryGetValue(name, out var count);
                _counts[name] = count + 1;
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            finally
            {
                process.Dispose();
            }
        }
    }

    private static string Normalize(object? value)
    {
        var raw = value?.ToString();
        if (string.IsNullOrWhiteSpace(raw)) return "";
        return Path.GetFileNameWithoutExtension(raw).Trim();
    }

    private void RaiseChanged(string name, bool started)
    {
        try
        {
            ProcessChanged?.Invoke(name, started);
        }
        catch (Exception ex)
        {
            Logger.Warn("App profiles: a process-event handler failed.", ex);
        }
    }

    private void RaiseResynced()
    {
        try
        {
            Resynced?.Invoke();
        }
        catch (Exception ex)
        {
            Logger.Warn("App profiles: a resync handler failed.", ex);
        }
    }

    private void DisposeWatchersLocked()
    {
        if (_startWatcher != null)
        {
            _startWatcher.EventArrived -= OnProcessStarted;
            _startWatcher.Stopped -= OnWatcherStopped;
            try { _startWatcher.Stop(); } catch (ManagementException) { }
            _startWatcher.Dispose();
            _startWatcher = null;
        }

        if (_stopWatcher != null)
        {
            _stopWatcher.EventArrived -= OnProcessStopped;
            _stopWatcher.Stopped -= OnWatcherStopped;
            try { _stopWatcher.Stop(); } catch (ManagementException) { }
            _stopWatcher.Dispose();
            _stopWatcher = null;
        }
    }
}
