using System;
using System.Threading;
using Nitrous.Diagnostics;

namespace Nitrous.Helpers;

/// <summary>
/// Shared named-<see cref="EventWaitHandle"/> helper for cross-process tray/dashboard wake-ups.
/// </summary>
internal static class CrossProcessSignal
{
    public static EventWaitHandle CreateReceiver(string eventName, string scope)
    {
        try
        {
            return new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
        }
        catch (Exception ex)
        {
            Logger.Warn($"{scope}: could not create the cross-process change event.", ex);
            return new EventWaitHandle(false, EventResetMode.AutoReset);
        }
    }

    public static void Notify(string eventName, string scope, string failureMessage)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(eventName, out var handle))
                return;

            using (handle)
                handle.Set();
        }
        catch (Exception ex)
        {
            Logger.Warn($"{scope}: {failureMessage}", ex);
        }
    }
}
