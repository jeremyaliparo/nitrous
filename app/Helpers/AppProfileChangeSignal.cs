using System;
using System.Threading;
using Nitrous.Diagnostics;

namespace Nitrous.Helpers;

/// <summary>
/// Cross-process wake-up used by the dashboard to tell the tray that a rule, a power mode or a fan
/// mode changed. The app-profile engine re-evaluates from its live process set; this is not a poll.
/// </summary>
public static class AppProfileChangeSignal
{
    private const string EventName = @"Local\Nitrous.AppProfilesChanged";

    public static EventWaitHandle CreateReceiver() =>
        CrossProcessSignal.CreateReceiver(EventName, "App profiles");

    public static void Notify() =>
        CrossProcessSignal.Notify(EventName, "App profiles", "could not signal the tray about the change.");
}
