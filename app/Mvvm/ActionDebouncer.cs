using System;
using System.Threading;
using Nitrous.Diagnostics;

namespace Nitrous.Mvvm;

public sealed class ActionDebouncer : IDisposable
{
    private readonly object _gate = new();
    private System.Threading.Timer? _timer;
    private Action? _pendingAction;
    private long _dueAtTick;
    private bool _disposed;

    public void Debounce(int milliseconds, Action action)
    {
        lock (_gate)
        {
            if (_disposed) return;

            var delay = Math.Max(0, milliseconds);
            _pendingAction = action;
            _dueAtTick = Environment.TickCount64 + delay;

            if (_timer is null)
            {
                _timer = new System.Threading.Timer(OnTimerElapsed, null, delay, Timeout.Infinite);
            }
            else
            {
                _timer.Change(delay, Timeout.Infinite);
            }
        }
    }

    private void OnTimerElapsed(object? _)
    {
        Action? pending;
        lock (_gate)
        {
            if (_disposed || _pendingAction is null) return;

            var remaining = _dueAtTick - Environment.TickCount64;
            if (remaining > 0)
            {
                _timer?.Change(remaining, Timeout.Infinite);
                return;
            }

            pending = _pendingAction;
            _pendingAction = null;
        }

        InvokeSafely(pending);
    }

    /// <summary>
    /// Runs a pending action immediately. Used when a window closes before the debounce
    /// interval elapses, so the last slider position is still persisted.
    /// </summary>
    public void Flush()
    {
        Action? pending;
        lock (_gate)
        {
            if (_disposed) return;

            _timer?.Change(Timeout.Infinite, Timeout.Infinite);
            pending = _pendingAction;
            _pendingAction = null;
        }

        InvokeSafely(pending);
    }

    /// <summary>Drops a pending action without running it; used when the mode it belonged to is left.</summary>
    public void Cancel()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _timer?.Change(Timeout.Infinite, Timeout.Infinite);
            _pendingAction = null;
        }
    }

    private static void InvokeSafely(Action? action)
    {
        if (action == null) return;

        try { action(); }
        catch (Exception ex) { Logger.Warn("Debounced action failed.", ex); }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
            _pendingAction = null;
        }
    }
}
