using System;
using System.Threading;
using Nitrous.Diagnostics;

namespace Nitrous.Helpers;

/// <summary>Event-driven commands sent between the dashboard, launcher, and tray engine.</summary>
public static class EngineControlSignal
{
    private const string TrayVisibilityEvent = @"Local\Nitrous.TrayVisibilityChanged";
    private const string ShowDashboardEvent = @"Local\Nitrous.ShowDashboard";
    private const string QuitEvent = @"Local\Nitrous.Quit";
    private const string QuitCommandEvent = @"Local\Nitrous.QuitCommand";

    public static EventWaitHandle CreateTrayVisibilityReceiver() => CreateReceiver(TrayVisibilityEvent);
    public static EventWaitHandle CreateShowDashboardReceiver() => CreateReceiver(ShowDashboardEvent);
    public static EventWaitHandle CreateQuitReceiver() => CreateReceiver(QuitEvent);
    public static EventWaitHandle CreateQuitCommandReceiver() => CreateReceiver(QuitCommandEvent);

    public static bool NotifyTrayVisibilityChanged() => Notify(TrayVisibilityEvent, "tray visibility");
    public static bool NotifyShowDashboard() => Notify(ShowDashboardEvent, "dashboard launch");
    public static bool NotifyQuit() => Notify(QuitEvent, "quit");
    public static bool NotifyQuitCommand() => Notify(QuitCommandEvent, "command-line quit");

    private static EventWaitHandle CreateReceiver(string name)
    {
        try
        {
            return new EventWaitHandle(false, EventResetMode.AutoReset, name);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Engine control: could not create event '{name}'.", ex);
            return new EventWaitHandle(false, EventResetMode.AutoReset);
        }
    }

    private static bool Notify(string name, string command)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(name, out var handle))
                return false;

            using (handle)
                handle.Set();
            return true;
        }
        catch (Exception ex)
        {
            Logger.Warn($"Engine control: could not signal {command}.", ex);
            return false;
        }
    }
}
