using System;
using System.Management;
using System.Threading.Tasks;
using Nitrous.Diagnostics;

namespace Nitrous.Managers;

/// <summary>
/// Acer's firmware events, which is how the Mode (power-mode) key announces itself on the models
/// whose firmware leaves switching to software.
///
/// The class is <c>APGeEvent</c> in root\WMI, and each event's <c>EventDetail</c> starts with the
/// kind and its value. Kind 7 with value 4 or 5 is the Mode key - the AN515 family sends
/// <c>07 04 01</c> - and switching the mode is left to software, which is why the key does nothing
/// on such a machine with no Acer app running. The AN16S-61 does not raise this event at all: its
/// key arrives as a raw HID report (<c>04 85 FF</c> on the Acer gaming collection), which
/// <see cref="Nitrous.Hooks.NitroKeyHook"/> carries, so this watcher stays idle rather than
/// reporting a press that did not happen.
///
/// The touchpad hotkey emits <c>01 82 00</c> (disabled) or <c>01 82 01</c> (enabled).
///
/// WMI ends the subscription when its service restarts, so it is re-established.
/// </summary>
internal static class FirmwareEvents
{
    private const string Namespace = @"\\.\root\WMI";
    private const string EventClass = "APGeEvent";
    private const byte ModeKeyKind = 7;
    private static readonly TimeSpan RestartDelay = TimeSpan.FromSeconds(5);

    private static readonly object Gate = new();
    private static ManagementEventWatcher? _watcher;
    private static bool _stopping;

    /// <summary>Raised on a worker thread for each Mode-key press.</summary>
    public static event Action? ModeKeyPressed;

    /// <summary>Raised on a worker thread for each touchpad hotkey change; true is enabled.</summary>
    public static event Action<bool>? TouchpadChanged;

    /// <summary>Starts watching; false when this model has no event class. Safe to call twice.</summary>
    public static bool Start()
    {
        lock (Gate)
        {
            if (_watcher != null) return true;

            var watcher = new ManagementEventWatcher(
                new ManagementScope(Namespace),
                new WqlEventQuery($"SELECT * FROM {EventClass}"));

            watcher.EventArrived += OnEventArrived;
            watcher.Stopped += OnStopped;

            try
            {
                watcher.Start();
            }
            catch (Exception ex)
            {
                // A diagnostic watcher must never take the tray down: a model without the class,
                // or a WMI that refuses the subscription, simply leaves the key unread.
                watcher.Dispose();
                Logger.Info($"Firmware events: not watched ({ex.GetType().Name}), so the mode key cannot be read here.");
                return false;
            }

            _watcher = watcher;
            _stopping = false;
            Logger.Info("Firmware events: watching APGeEvent.");
            return true;
        }
    }

    public static void Stop()
    {
        ManagementEventWatcher? watcher;
        lock (Gate)
        {
            _stopping = true;
            watcher = _watcher;
            _watcher = null;
        }

        if (watcher is null) return;
        watcher.EventArrived -= OnEventArrived;
        watcher.Stopped -= OnStopped;
        try
        {
            watcher.Stop();
        }
        catch (ManagementException)
        {
            // Already gone.
        }

        watcher.Dispose();
    }

    private static void OnEventArrived(object sender, EventArrivedEventArgs e)
    {
        try
        {
            var detail = e.NewEvent["EventDetail"] as byte[];

            if (IsModeKey(detail))
            {
                Logger.Info("Firmware event: mode key pressed.");
                ModeKeyPressed?.Invoke();
            }
            else if (TryTouchpadState(detail, out var enabled))
            {
                Logger.Info($"Firmware event: touchpad {(enabled ? "enabled" : "disabled")}.");
                try { TouchpadChanged?.Invoke(enabled); }
                catch (Exception ex) { Logger.Warn("Firmware event: touchpad handler failed.", ex); }
            }
            else
            {
                Logger.Info($"Firmware event: unhandled detail {FormatDetail(detail)}.");
            }
        }
        finally
        {
            // Release the event's COM object now instead of leaving it to the finalizer.
            try { e.NewEvent?.Dispose(); } catch { }
        }
    }

    internal static string FormatDetail(byte[]? detail) =>
        detail is null ? "null" : Convert.ToHexString(detail.AsSpan(0, Math.Min(detail.Length, 16)));

    /// <summary>Kind 7 with value 4 or 5 is the Mode key; anything else is another event.</summary>
    internal static bool IsModeKey(byte[]? detail) =>
        detail is { Length: >= 2 } && detail[0] == ModeKeyKind && detail[1] is 4 or 5;

    /// <summary>Kind 1, value 0x82, state 0/1/2 is the touchpad hotkey. Enable is measured as 1 (AN16S-61) and 2 (ANV15-52); 0 is disabled.</summary>
    internal static bool TryTouchpadState(byte[]? detail, out bool enabled)
    {
        if (detail is { Length: >= 3 } && detail[0] == 1 && detail[1] == 0x82 && detail[2] is 0 or 1 or 2)
        {
            enabled = detail[2] != 0;
            return true;
        }

        enabled = false;
        return false;
    }

    private static void OnStopped(object sender, StoppedEventArgs e)
    {
        ManagementEventWatcher? stopped;
        lock (Gate)
        {
            if (_stopping) return;
            stopped = _watcher;
            _watcher = null;
        }

        try { stopped?.Dispose(); } catch { }

        _ = Task.Delay(RestartDelay).ContinueWith(_ =>
        {
            if (!_stopping) Start();
        }, TaskScheduler.Default);
    }
}
