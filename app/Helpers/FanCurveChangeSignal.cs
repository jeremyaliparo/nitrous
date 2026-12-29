using System.Threading;

namespace Nitrous.Helpers;

/// <summary>
/// Cross-process wake-up used by the dashboard/curve editor to tell the tray fan engine that
/// curve waypoints or policy settings changed. The tray also polls every two seconds, so this
/// only eliminates the wait and resets the ramp/smoother immediately.
/// </summary>
public static class FanCurveChangeSignal
{
    private const string EventName = @"Local\Nitrous.FanCurveChanged";

    public static EventWaitHandle CreateReceiver() =>
        CrossProcessSignal.CreateReceiver(EventName, "FanCurve");

    public static void Notify() =>
        CrossProcessSignal.Notify(EventName, "FanCurve", "could not signal the tray about the curve change.");
}
