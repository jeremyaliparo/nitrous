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

    public static EventWaitHandle CreateReceiver() =>
        CrossProcessSignal.CreateReceiver(EventName, "Dashboard");

    public static void Notify() =>
        CrossProcessSignal.Notify(EventName, "Dashboard", "could not signal the running tray.");
}
