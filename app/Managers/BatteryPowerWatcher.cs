using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Nitrous.Diagnostics;

namespace Nitrous.Managers;

/// <summary>
/// Hidden window registered for battery-percentage power-setting notifications, so a
/// charge-once evaluation can react to the battery reaching 100% without polling.
/// </summary>
internal sealed class BatteryPowerWatcher : NativeWindow, IDisposable
{
    internal static readonly Guid BatteryPercentageGuid =
        new Guid("A7AD8041-B45A-4CAE-87A3-EECBB468A9E1");

    private const int WM_POWERBROADCAST = 0x0218;
    private const int PBT_APMPOWERSTATUSCHANGE = 0x000A;
    private const int PBT_APMRESUMEAUTOMATIC = 0x0012;
    private const int PBT_POWERSETTINGCHANGE = 0x8013;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr RegisterPowerSettingNotification(
        IntPtr hRecipient, ref Guid powerSettingGuid, int Flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterPowerSettingNotification(IntPtr handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerBroadcastSetting
    {
        public Guid PowerSetting;
        public uint DataLength;
        public uint Data;
    }

    private IntPtr _registrationHandle;
    private bool _disposed;

    public event Action? BatteryChanged;

    internal static bool IsBatterySetting(Guid g) => g == BatteryPercentageGuid;

    public BatteryPowerWatcher()
    {
        CreateHandle(new CreateParams());

        var guid = BatteryPercentageGuid;
        // Flags 0 = DEVICE_NOTIFY_WINDOW_HANDLE: notify this window handle.
        _registrationHandle = RegisterPowerSettingNotification(Handle, ref guid, 0);
        if (_registrationHandle == IntPtr.Zero)
            Logger.Warn($"Battery watcher: RegisterPowerSettingNotification failed (error {Marshal.GetLastWin32Error()}).");
    }

    private void RaiseBatteryChanged()
    {
        try { BatteryChanged?.Invoke(); }
        catch (Exception ex) { Logger.Warn("Battery watcher: handler failed.", ex); }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_POWERBROADCAST)
        {
            var wParam = m.WParam.ToInt64();

            if (wParam == PBT_POWERSETTINGCHANGE && m.LParam != IntPtr.Zero)
            {
                try
                {
                    var setting = Marshal.PtrToStructure<PowerBroadcastSetting>(m.LParam);
                    if (IsBatterySetting(setting.PowerSetting))
                        RaiseBatteryChanged();
                }
                catch (Exception ex)
                {
                    Logger.Warn("Battery watcher: failed to read power setting.", ex);
                }
                m.Result = (IntPtr)1;
                return;
            }

            if (wParam == PBT_APMPOWERSTATUSCHANGE || wParam == PBT_APMRESUMEAUTOMATIC)
            {
                RaiseBatteryChanged();
                m.Result = (IntPtr)1;
                return;
            }
        }

        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_registrationHandle != IntPtr.Zero)
        {
            UnregisterPowerSettingNotification(_registrationHandle);
            _registrationHandle = IntPtr.Zero;
        }

        DestroyHandle();
    }
}
