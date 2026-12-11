using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using Nitrous.Diagnostics;

namespace Nitrous.Managers;

/// <summary>
/// Every active input device, which is what a call, a game or a recorder can end up hearing on.
/// The level here is the one the Sound applet calls "Input volume"; on the Realtek arrays Acer ships
/// the top of that range is +30 dB of boost, and a USB interface comes and goes with its own stored
/// value, so each device is handled on its own.
/// </summary>
internal static class MicrophoneManager
{
    /// <summary>One device's pinned level, in the registry as a single JSON list.</summary>
    public sealed record Pin(string Id, double Level);

    public sealed record State(string Id, string Name, double Level, bool Muted, int Step, int Steps);

    /// <summary>One volume step is ~2% on a 51-step endpoint; this is the tolerance for "unchanged".</summary>
    public const double KeepTolerance = 0.015;

    private const string PinsKey = "MicPins";
    private const int DataFlowCapture = 1;
    private const int RoleConsole = 1;
    private const int StateActive = 0x1;
    private const int ClsContextAll = 23;

    private static readonly Guid IidAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    private static readonly object PinGate = new();

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);

    /// <summary>Every active capture endpoint, sorted the way Windows lists them.</summary>
    public static List<State> Enumerate()
    {
        var result = new List<State>();
        var enumerator = Enumerator();
        if (enumerator is null) return result;

        try
        {
            if (enumerator.EnumAudioEndpoints(DataFlowCapture, StateActive, out var collection) != 0 ||
                collection is null)
            {
                return result;
            }

            try
            {
                collection.GetCount(out var count);
                for (var index = 0; index < count; index++)
                {
                    if (collection.Item(index, out var device) != 0 || device is null) continue;

                    try
                    {
                        if (Read(device) is { } state) result.Add(state);
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(device);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(collection);
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("Microphone: could not list the input devices.", ex);
        }
        finally
        {
            Marshal.ReleaseComObject(enumerator);
        }

        return result.OrderBy(state => state.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>One device by id, or the default input when <paramref name="id"/> is empty.</summary>
    public static State? Read(string? id = null)
    {
        var enumerator = Enumerator();
        if (enumerator is null) return null;

        IMMDevice? device = null;
        try
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                if (enumerator.GetDefaultAudioEndpoint(DataFlowCapture, RoleConsole, out device) != 0)
                    return null;
            }
            else if (enumerator.GetDevice(id, out device) != 0)
            {
                return null;
            }

            return device is null ? null : Read(device);
        }
        catch (Exception ex)
        {
            Logger.Warn("Microphone: could not read the input device.", ex);
            return null;
        }
        finally
        {
            if (device is not null) Marshal.ReleaseComObject(device);
            Marshal.ReleaseComObject(enumerator);
        }
    }

    public static bool SetLevel(string id, double level)
    {
        if (Volume(id) is not { } volume) return false;

        try
        {
            var hr = volume.SetMasterVolumeLevelScalar((float)Math.Clamp(level, 0, 1), IntPtr.Zero);
            if (hr != 0) Logger.Warn($"Microphone: the level write returned 0x{hr:X8}.");
            return hr == 0;
        }
        catch (Exception ex)
        {
            Logger.Warn("Microphone: could not set the input level.", ex);
            return false;
        }
        finally
        {
            Marshal.ReleaseComObject(volume);
        }
    }

    public static bool SetMute(string id, bool muted)
    {
        if (Volume(id) is not { } volume) return false;

        try
        {
            var hr = volume.SetMute(muted ? 1 : 0, IntPtr.Zero);
            if (hr != 0) Logger.Warn($"Microphone: the mute write returned 0x{hr:X8}.");
            return hr == 0;
        }
        catch (Exception ex)
        {
            Logger.Warn("Microphone: could not set mute.", ex);
            return false;
        }
        finally
        {
            Marshal.ReleaseComObject(volume);
        }
    }

    /// <summary>
    /// 0.21.0-test.5 pinned one device under its own keys. Carry that into the list, then drop the
    /// old keys so a pin set there is not silently lost.
    /// </summary>
    public static void MigrateLegacyPin()
    {
        try
        {
            var enabled = SettingsManager.Get("MicKeep", 0) == 1;
            var device = SettingsManager.Get("MicKeepDevice", "");
            var level = SettingsManager.Get("MicKeepLevel", -1);

            if (enabled && device.Length > 0 && level is >= 0 and <= 100 && PinLevel(device) < 0)
                SavePin(device, level / 100.0);
        }
        catch (Exception ex)
        {
            Logger.Warn("Microphone: the old pinned level could not be migrated.", ex);
        }
        finally
        {
            SettingsManager.Delete("MicKeep");
            SettingsManager.Delete("MicKeepDevice");
            SettingsManager.Delete("MicKeepLevel");
        }
    }

    /// <summary>The devices the user pinned, in the order they were pinned.</summary>
    public static List<Pin> Pins    {
        get
        {
            lock (PinGate)
            {
                try
                {
                    var json = SettingsManager.Get(PinsKey, "");
                    if (string.IsNullOrWhiteSpace(json)) return [];

                    var pins = JsonSerializer.Deserialize<List<Pin>>(json) ?? [];
                    return pins
                        .Where(pin => !string.IsNullOrWhiteSpace(pin.Id) && pin.Level is >= 0 and <= 1)
                        .ToList();
                }
                catch (Exception ex)
                {
                    Logger.Warn("Microphone: the pinned levels could not be read.", ex);
                    return [];
                }
            }
        }
    }

    public static double PinLevel(string id)
    {
        var pin = Pins.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
        return pin?.Level ?? -1;
    }

    public static void SavePin(string id, double level)
    {
        if (string.IsNullOrWhiteSpace(id)) return;

        var pins = Pins
            .Where(pin => !string.Equals(pin.Id, id, StringComparison.OrdinalIgnoreCase))
            .ToList();
        pins.Add(new Pin(id, Math.Clamp(level, 0, 1)));
        WritePins(pins);
    }

    public static void RemovePin(string id) =>
        WritePins(Pins.Where(pin => !string.Equals(pin.Id, id, StringComparison.OrdinalIgnoreCase)).ToList());

    /// <summary>The diagnostics bundle: what each device says, and what it is pinned to.</summary>
    public static Dictionary<string, object?> GetDiagnosticsSnapshot()
    {
        var devices = Enumerate();
        var pins = Pins;

        return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["deviceCount"] = devices.Count,
            ["devices"] = devices.Select(device => new Dictionary<string, object?>
            {
                ["id"] = device.Id,
                ["name"] = device.Name,
                ["level"] = Math.Round(device.Level * 100, 1),
                ["muted"] = device.Muted,
                ["steps"] = $"{device.Step}/{device.Steps}",
                ["pinned"] = PinLevel(device.Id) < 0 ? null : Math.Round(PinLevel(device.Id) * 100, 1)
            }).ToList(),
            ["pins"] = pins.Select(pin => new Dictionary<string, object?>
            {
                ["id"] = pin.Id,
                ["level"] = Math.Round(pin.Level * 100, 1)
            }).ToList()
        };
    }

    private static void WritePins(List<Pin> pins)
    {
        lock (PinGate)
        {
            try
            {
                SettingsManager.Save(PinsKey, JsonSerializer.Serialize(pins));
            }
            catch (Exception ex)
            {
                Logger.Warn("Microphone: the pinned levels could not be saved.", ex);
            }
        }
    }

    private static IMMDeviceEnumerator? Enumerator()
    {
        try
        {
            return (IMMDeviceEnumerator)new MMDeviceEnumeratorClass();
        }
        catch (Exception ex)
        {
            Logger.Warn("Microphone: the audio device enumerator is unavailable.", ex);
            return null;
        }
    }

    /// <summary>The volume interface for one endpoint, for callers that keep it (the watcher).</summary>
    internal static IAudioEndpointVolume? OpenVolume(string id) => Volume(id);

    private static IAudioEndpointVolume? Volume(string id)
    {
        var enumerator = Enumerator();
        if (enumerator is null) return null;

        IMMDevice? device = null;
        try
        {
            if (enumerator.GetDevice(id, out device) != 0 || device is null) return null;

            var iid = IidAudioEndpointVolume;
            if (device.Activate(ref iid, ClsContextAll, IntPtr.Zero, out var pointer) != 0 ||
                pointer == IntPtr.Zero)
            {
                return null;
            }

            var volume = (IAudioEndpointVolume)Marshal.GetObjectForIUnknown(pointer);
            Marshal.Release(pointer);
            return volume;
        }
        catch (Exception ex)
        {
            Logger.Warn("Microphone: the input device did not expose a volume control.", ex);
            return null;
        }
        finally
        {
            if (device is not null) Marshal.ReleaseComObject(device);
            Marshal.ReleaseComObject(enumerator);
        }
    }

    private static State? Read(IMMDevice device)
    {
        var iid = IidAudioEndpointVolume;
        if (device.Activate(ref iid, ClsContextAll, IntPtr.Zero, out var pointer) != 0 ||
            pointer == IntPtr.Zero)
        {
            return null;
        }

        var volume = (IAudioEndpointVolume)Marshal.GetObjectForIUnknown(pointer);
        Marshal.Release(pointer);

        try
        {
            device.GetId(out var id);
            volume.GetMasterVolumeLevelScalar(out var level);
            volume.GetMute(out var muted);
            volume.GetVolumeStepInfo(out var step, out var steps);
            return new State(id ?? "", FriendlyName(device), level, muted != 0, step, steps);
        }
        catch (Exception ex)
        {
            Logger.Warn("Microphone: could not read an input device.", ex);
            return null;
        }
        finally
        {
            Marshal.ReleaseComObject(volume);
        }
    }

    private static string FriendlyName(IMMDevice device)
    {
        try
        {
            if (device.OpenPropertyStore(0, out var store) != 0) return "Input device";

            try
            {
                var key = new PropertyKey(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
                var value = new PropVariant();
                store.GetValue(ref key, ref value);
                var name = value.GetString();
                PropVariantClear(ref value);
                return string.IsNullOrWhiteSpace(name) ? "Input device" : name;
            }
            finally
            {
                Marshal.ReleaseComObject(store);
            }
        }
        catch
        {
            return "Input device";
        }
    }
}

[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
internal class MMDeviceEnumeratorClass
{
}

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
    [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
    [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
    [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
}

[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceCollection
{
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int Item(int index, out IMMDevice device);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    [PreserveSig] int Activate(ref Guid iid, int clsContext, IntPtr activationParams, out IntPtr instance);
    [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
    [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    [PreserveSig] int GetState(out int state);
}

[ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int GetAt(int index, out PropertyKey key);
    [PreserveSig] int GetValue(ref PropertyKey key, ref PropVariant value);
    [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
    [PreserveSig] int Commit();
}

[ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioEndpointVolume
{
    [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback notify);
    [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback notify);
    [PreserveSig] int GetChannelCount(out int count);
    [PreserveSig] int SetMasterVolumeLevel(float level, IntPtr context);
    [PreserveSig] int SetMasterVolumeLevelScalar(float level, IntPtr context);
    [PreserveSig] int GetMasterVolumeLevel(out float level);
    [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
    [PreserveSig] int SetChannelVolumeLevel(int channel, float level, IntPtr context);
    [PreserveSig] int SetChannelVolumeLevelScalar(int channel, float level, IntPtr context);
    [PreserveSig] int GetChannelVolumeLevel(int channel, out float level);
    [PreserveSig] int GetChannelVolumeLevelScalar(int channel, out float level);
    [PreserveSig] int SetMute(int mute, IntPtr context);
    [PreserveSig] int GetMute(out int mute);
    [PreserveSig] int GetVolumeStepInfo(out int step, out int stepCount);
}

[ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioEndpointVolumeCallback
{
    [PreserveSig] int OnNotify(IntPtr notifyData);
}

/// <summary>The device notifications the tray listens to: add/remove/state and default changes.</summary>
[ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMNotificationClient
{
    [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int newState);
    [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
    [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
    [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string? defaultDeviceId);
    [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, PropertyKey key);
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal struct PropertyKey
{
    public Guid FormatId;
    public int PropertyId;

    public PropertyKey(Guid formatId, int propertyId)
    {
        FormatId = formatId;
        PropertyId = propertyId;
    }
}

[StructLayout(LayoutKind.Explicit, Size = 24)]
internal struct PropVariant
{
    [FieldOffset(0)] public ushort VarType;
    [FieldOffset(8)] public IntPtr PointerValue;

    public readonly string? GetString() => VarType == 31 && PointerValue != IntPtr.Zero
        ? Marshal.PtrToStringUni(PointerValue)
        : null;
}
