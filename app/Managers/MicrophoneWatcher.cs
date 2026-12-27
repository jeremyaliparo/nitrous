using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Nitrous.Diagnostics;

namespace Nitrous.Managers;

/// <summary>
/// Push notifications for the input devices: a level or mute change on any active capture endpoint,
/// and a device added, removed or switched as the default. Core Audio raises these on its own
/// threads, so the handlers do nothing but raise <see cref="Changed"/> - the tray decides what to
/// write and from which thread.
///
/// This is what the level guard listens to instead of polling: a pinned level is put back as soon as
/// another program writes it, and a slow timer in the tray remains only as the fallback for a missed
/// notification (a device arriving while the machine was asleep, for example).
/// </summary>
internal sealed class MicrophoneWatcher : IDisposable
{
    private readonly object _gate = new();
    private readonly IMMDeviceEnumerator _enumerator;
    private readonly CallbackHub _hub;
    private readonly List<Subscription> _subscriptions = [];
    private int _pending;
    private bool _disposed;

    public MicrophoneWatcher()
    {
        _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorClass();
        _hub = new CallbackHub(this);

        var hr = _enumerator.RegisterEndpointNotificationCallback(_hub);
        if (hr != 0)
        {
            Marshal.ReleaseComObject(_enumerator);
            throw new InvalidOperationException($"Device notifications refused (0x{hr:X8}).");
        }
    }

    /// <summary>The registry changed or a device came/went; false when notifications are unavailable.</summary>
    public event Action? Changed;

    /// <summary>True when at least one endpoint is reporting volume changes.</summary>
    public bool HasVolumeSubscriptions
    {
        get { lock (_gate) return _subscriptions.Count > 0; }
    }

    /// <summary>
    /// Rebuilds the per-endpoint volume subscriptions from the devices that exist now. A device that
    /// comes back gets a fresh interface rather than reusing one that belonged to the old instance.
    /// </summary>
    public void Sync()
    {
        lock (_gate)
        {
            if (_disposed) return;

            UnsubscribeAll();

            foreach (var device in MicrophoneManager.Enumerate())
            {
                var volume = MicrophoneManager.OpenVolume(device.Id);
                if (volume is null) continue;

                var client = new VolumeClient(this);
                if (volume.RegisterControlChangeNotify(client) == 0)
                {
                    _subscriptions.Add(new Subscription(volume, client));
                    continue;
                }

                Marshal.ReleaseComObject(volume);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            UnsubscribeAll();

            try { _enumerator.UnregisterEndpointNotificationCallback(_hub); }
            catch (Exception ex) { Logger.Warn("Microphone: could not stop the device notifications.", ex); }

            Marshal.ReleaseComObject(_enumerator);
        }
    }

    private void UnsubscribeAll()
    {
        foreach (var subscription in _subscriptions)
        {
            try { subscription.Volume.UnregisterControlChangeNotify(subscription.Client); }
            catch (Exception) { /* the endpoint went away; nothing to unregister */ }

            Marshal.ReleaseComObject(subscription.Volume);
        }

        _subscriptions.Clear();
    }

    /// <summary>
    /// Called on a Core Audio thread. Coalesced into one resubscribe+notify pass so a burst (a mute
    /// change next to a device switch) does not rebuild the subscriptions several times.
    /// </summary>
    private void OnEndpointEvent()
    {
        if (_disposed) return;
        if (System.Threading.Interlocked.Exchange(ref _pending, 1) != 0) return;

        _ = Task.Run(async () =>
        {
            // Let a device finish arriving before the enumerator is asked about it.
            await Task.Delay(150);

            try
            {
                if (_disposed) return;

                Sync();
                Changed?.Invoke();
            }
            catch (Exception ex)
            {
                Logger.Warn("Microphone: a device notification could not be handled.", ex);
            }
            finally
            {
                System.Threading.Volatile.Write(ref _pending, 0);
            }
        });
    }

    private sealed record Subscription(IAudioEndpointVolume Volume, VolumeClient Client);

    [ComVisible(true)]
    private sealed class VolumeClient(MicrophoneWatcher owner) : IAudioEndpointVolumeCallback
    {
        public int OnNotify(IntPtr notifyData)
        {
            owner.OnEndpointEvent();
            return 0;
        }
    }

    [ComVisible(true)]
    private sealed class CallbackHub(MicrophoneWatcher owner) : IMMNotificationClient
    {
        public int OnDeviceStateChanged(string deviceId, int newState)
        {
            owner.OnEndpointEvent();
            return 0;
        }

        public int OnDeviceAdded(string deviceId)
        {
            owner.OnEndpointEvent();
            return 0;
        }

        public int OnDeviceRemoved(string deviceId)
        {
            owner.OnEndpointEvent();
            return 0;
        }

        public int OnDefaultDeviceChanged(int flow, int role, string? defaultDeviceId)
        {
            owner.OnEndpointEvent();
            return 0;
        }

        public int OnPropertyValueChanged(string deviceId, PropertyKey key)
        {
            // Fires for every property write on every endpoint; the volume callback covers the level.
            return 0;
        }
    }
}
