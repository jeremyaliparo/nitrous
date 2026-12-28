using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Nitrous.Diagnostics;

namespace Nitrous.Managers;

/// <summary>
/// One-time full charge: temporarily releases the 80% charge limit until the battery
/// reports 100%, then restores it. Event-driven only — evaluated on startup, power-state
/// changes and battery-percentage notifications; no timers or polling.
/// </summary>
internal static class ChargeOnce
{
    public const string ActiveKey = "ChargeOnceActive";

    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static bool IsActive => SettingsManager.Get(ActiveKey, 0) == 1;

    public static bool EffectiveLimitEnabled(bool configuredLimit, bool chargeOnceActive) =>
        configuredLimit && !chargeOnceActive;

    internal readonly record struct BatteryPowerState(int Percent, bool OnAc, bool Charging);

    internal enum StartResult
    {
        Started,
        AlreadyActive,
        LimitOff,
        NotOnAc,
        AlreadyFull,
        CalibrationActive,
        BatteryUnavailable,
        FirmwareRefused
    }

    internal enum EvaluateDecision
    {
        None,
        RestoreLimit,
        ClearWithoutWrite
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    internal static BatteryPowerState? ReadBatteryState()
    {
        if (!GetSystemPowerStatus(out var status))
            return null;

        var percent = status.BatteryLifePercent == 255 ? -1 : status.BatteryLifePercent;
        return new BatteryPowerState(
            percent,
            status.ACLineStatus == 1,
            (status.BatteryFlag & 8) != 0);
    }

    internal static StartResult ValidateStart(
        bool limitOn, bool active, int batteryPercent, bool onAc, bool calibrationActive)
    {
        if (!limitOn) return StartResult.LimitOff;
        if (active) return StartResult.AlreadyActive;
        if (calibrationActive) return StartResult.CalibrationActive;
        if (!onAc) return StartResult.NotOnAc;
        if (batteryPercent < 0) return StartResult.BatteryUnavailable;
        if (batteryPercent >= 100) return StartResult.AlreadyFull;
        return StartResult.Started;
    }

    internal static EvaluateDecision Decide(bool active, bool limitOn, int batteryPercent)
    {
        if (!active) return EvaluateDecision.None;
        if (!limitOn) return EvaluateDecision.ClearWithoutWrite;
        if (batteryPercent >= 100) return EvaluateDecision.RestoreLimit;
        return EvaluateDecision.None;
    }

    public static async Task<StartResult> StartAsync()
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        var savedThisCall = false;
        try
        {
            var limitOn = SettingsManager.Get("ChargeLimit", 0) == 1;
            var active = IsActive;
            var battery = ReadBatteryState();
            var calibration = await Task.Run(() => AcerWmiManager.GetBatteryCalibration())
                .ConfigureAwait(false);
            var calibrationActive = calibration is { Active: true };

            var result = ValidateStart(
                limitOn,
                active,
                battery?.Percent ?? -1,
                battery?.OnAc ?? false,
                calibrationActive);
            if (result != StartResult.Started)
                return result;

            SettingsManager.Save(ActiveKey, 1);
            savedThisCall = true;
            Logger.Info("Battery charge once: started; 80% limit released.");

            var ok = await AcerWmiManager.SetChargeLimitAsync(false).ConfigureAwait(false);
            if (!ok)
            {
                SettingsManager.Delete(ActiveKey);
                savedThisCall = false;
                Logger.Warn("Battery charge once: firmware refused to release the 80% limit.");
                return StartResult.FirmwareRefused;
            }

            return StartResult.Started;
        }
        catch (Exception ex)
        {
            Logger.Warn("Battery charge once: start failed.", ex);
            if (savedThisCall)
            {
                SettingsManager.Delete(ActiveKey);
                savedThisCall = false;
            }
            return StartResult.FirmwareRefused;
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task<bool> CancelAsync()
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!IsActive) return true;

            SettingsManager.Delete(ActiveKey);

            if (SettingsManager.Get("ChargeLimit", 0) != 1)
                return true;

            var ok = await AcerWmiManager.SetChargeLimitAsync(true).ConfigureAwait(false);
            if (ok)
                Logger.Info("Battery charge once: cancelled; 80% limit restored.");
            else
                Logger.Warn("Battery charge once: cancelled but firmware refused to restore the 80% limit.");
            return ok;
        }
        catch (Exception ex)
        {
            Logger.Warn("Battery charge once: cancel failed.", ex);
            return false;
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task EvaluateAsync()
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!IsActive) return;

            var limitOn = SettingsManager.Get("ChargeLimit", 0) == 1;
            var battery = ReadBatteryState();
            var decision = Decide(true, limitOn, battery?.Percent ?? -1);

            switch (decision)
            {
                case EvaluateDecision.ClearWithoutWrite:
                    SettingsManager.Delete(ActiveKey);
                    Logger.Info("Battery charge once: limit is off; pending charge cleared.");
                    break;

                case EvaluateDecision.RestoreLimit:
                    SettingsManager.Delete(ActiveKey);
                    var ok = await AcerWmiManager.SetChargeLimitAsync(true).ConfigureAwait(false);
                    if (ok)
                        Logger.Info("Battery charge once: battery reached 100%; 80% limit restored.");
                    else
                        Logger.Warn("Battery charge once: battery reached 100% but firmware refused to restore the 80% limit.");
                    break;
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("Battery charge once: evaluation failed.", ex);
        }
        finally
        {
            Gate.Release();
        }
    }

    public static void ClearActive(string reason)
    {
        if (!IsActive) return;
        SettingsManager.Delete(ActiveKey);
        Logger.Info($"Battery charge once: cleared ({reason}).");
    }
}
