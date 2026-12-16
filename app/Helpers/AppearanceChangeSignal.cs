using System;
using System.Threading;
using Nitrous.Diagnostics;

namespace Nitrous.Helpers;

/// <summary>
/// Cross-process wake-up used by the dashboard to tell the tray that a tray-visible appearance
/// choice changed. The tray also polls every ten seconds, so this is a latency optimization:
/// a missing signal only makes the change take up to one poll interval.
/// </summary>
public static class AppearanceChangeSignal
{
    private const string EventName = @"Local\Nitrous.AppearanceChanged";

    public static EventWaitHandle CreateReceiver() =>
        CrossProcessSignal.CreateReceiver(EventName, "Appearance");

    public static void Notify() =>
        CrossProcessSignal.Notify(EventName, "Appearance", "could not signal the tray about the change.");
}
