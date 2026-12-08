using System;
using System.Threading;
using Nitrous.Diagnostics;

namespace Nitrous.Helpers;

/// <summary>
/// Cross-process wake-up used by a second launch to ask the running tray to open its dashboard. Without
/// it, starting Nitrous while it is already running looks like nothing happened: the new process hits
/// the single-instance mutex and exits without a window ever appearing.
/// </summary>
public static class ShowDashboardSignal
{
    private const string EventName = @"Local\Nitrous.ShowDashboard";

    public static EventWaitHandle CreateReceiver()
    {
        try
        {
            return new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
        }
        catch (Exception ex)
        {
            Logger.Warn("Dashboard: could not create the cross-process show event.", ex);
            return new EventWaitHandle(false, EventResetMode.AutoReset);
        }
    }

    public static void Notify()
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(EventName, out var handle))
                return;

            using (handle)
                handle.Set();
        }
        catch (Exception ex)
        {
            Logger.Warn("Dashboard: could not signal the running tray.", ex);
        }
    }
}
