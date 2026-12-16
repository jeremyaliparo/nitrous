using System;
using System.Threading;
using Nitrous.Diagnostics;

namespace Nitrous.Helpers;

/// <summary>
/// Cross-process wake-up used by the tray to tell the dashboard that Fn + Win changed the Windows
/// key lock state.
/// </summary>
public static class WindowsKeyLockChangeSignal
{
    private const string EventName = @"Local\Nitrous.WindowsKeyLockChanged";

    public static EventWaitHandle CreateReceiver() =>
        CrossProcessSignal.CreateReceiver(EventName, "Windows key lock");

    public static void Notify() =>
        CrossProcessSignal.Notify(EventName, "Windows key lock", "could not signal the dashboard about the change.");
}
