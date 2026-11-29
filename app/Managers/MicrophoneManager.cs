using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Nitrous.Diagnostics;

namespace Nitrous.Managers;

/// <summary>
/// The default input device, which is the only capture endpoint a call, a game or a voice recorder
/// hears on. The level here is the one the Sound applet calls "Input volume"; on the Realtek arrays
/// Acer ships, the top of that range is +30 dB of boost, so it is worth keeping where it was put -
/// nothing in Windows restores it, and anything that writes it changes what the microphone sounds
/// like for every app at once.
/// </summary>
internal static class MicrophoneManager
{
    public const string KeepKey = "MicKeep";
    public const string KeepDeviceKey = "MicKeepDevice";
    public const string KeepLevelKey = "MicKeepLevel";

    /// <summary>One volume step is ~2% on a 51-step endpoint; this is the tolerance for "unchanged".</summary>
    public const double KeepTolerance = 0.015;

    private const int DataFlowCapture = 1;
    private const int RoleConsole = 1;
    private const int ClsContextAll = 23;

    private static readonly Guid IidAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);

    public sealed record State(string Id, string Name, double Level, bool Muted, int Step, int Steps);

    public static bool KeepEnabled => SettingsManager.Get(KeepKey, 0) == 1;

    public static string KeepDevice => SettingsManager.Get(KeepDeviceKey, "");

    /// <summary>The level to hold, or -1 when "keep" was never set.</summary>
    public static double KeepLevel => SettingsManager.Get(KeepLevelKey, -1) / 100.0;

    public static void SaveKeepTarget(string deviceId, double level)
    {
        SettingsManager.Save(KeepDeviceKey, deviceId);
        SettingsManager.Save(KeepLevelKey, (int)Math.Round(level * 100));
    }

    public static void SetKeepEnabled(bool enabled) => SettingsManager.Save(KeepKey, enabled ? 1 : 0);

    /// <summary>The default input device, or null when Windows has no active capture endpoint.</summary>
    public static State? Read()
    {
        var device = DefaultCapture();
        if (device is null) return null;

        var volume = Volume(device, out var id);
        if (volume is null) return null;

        try
        {
            volume.GetMasterVolumeLevelScalar(out var level);
            volume.GetMute(out var muted);
            volume.GetVolumeStepInfo(out var step, out var steps);
            return new State(id, FriendlyName(device), level, muted != 0, step, steps);
        }
        catch (Exception ex)
        {
            Logger.Warn("Microphone: could not read the input level.", ex);
            return null;
        }
        finally
        {
            Marshal.ReleaseComObject(volume);
        }
    }

    /// <summary>What the diagnostics bundle records: the device, its level, and the keep target.</summary>
    public static Dictionary<string, object?> GetDiagnosticsSnapshot()
    {
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var state = Read();

        result["available"] = state is not null;
        if (state is not null)
        {
            result["device"] = state.Name;
            result["deviceId"] = state.Id;
            result["level"] = Math.Round(state.Level * 100, 1);
            result["muted"] = state.Muted;
            result["steps"] = $"{state.Step}/{state.Steps}";
        }

        result["keepEnabled"] = KeepEnabled;
        result["keepDevice"] = KeepDevice;
        result["keepLevel"] = KeepLevel < 0 ? null : Math.Round(KeepLevel * 100, 1);
        return result;
    }

    /// <summary>Sets the default input level; false when the endpoint refused the write.</summary>
    public static bool SetLevel(double level)
    {
        var device = DefaultCapture();
        if (device is null) return false;

        var volume = Volume(device, out _);
        if (volume is null) return false;

        try
        {
            var scalar = (float)Math.Clamp(level, 0, 1);
            var hr = volume.SetMasterVolumeLevelScalar(scalar, IntPtr.Zero);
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

    public static bool SetMute(bool muted)    {
        var device = DefaultCapture();
        if (device is null) return false;

        var volume = Volume(device, out _);
        if (volume is null) return false;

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

    private static IMMDevice? DefaultCapture()
    {
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorClass();
            return enumerator.GetDefaultAudioEndpoint(DataFlowCapture, RoleConsole, out var device) == 0
                ? device
                : null;
        }
        catch (Exception ex)
        {
            Logger.Warn("Microphone: no input device answered.", ex);
            return null;
        }
    }

    private static IAudioEndpointVolume? Volume(IMMDevice device, out string id)
    {
        id = "";
        try
        {
            device.GetId(out var deviceId);
            id = deviceId ?? "";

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
    [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
    [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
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

[StructLayout(LayoutKind.Explicit)]
internal struct PropVariant
{
    [FieldOffset(0)] public ushort VarType;
    [FieldOffset(8)] public IntPtr PointerValue;

    public readonly string? GetString() => VarType == 31 && PointerValue != IntPtr.Zero
        ? Marshal.PtrToStringUni(PointerValue)
        : null;
}
