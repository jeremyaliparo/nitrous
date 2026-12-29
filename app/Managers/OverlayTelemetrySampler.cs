using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Nitrous.Enums;
using Nitrous.Helpers;
using Nitrous.Ui;

namespace Nitrous.Managers;

internal readonly record struct OverlayTelemetrySnapshot(
    int CpuTemp,
    int CpuLoad,
    int CpuClockMhz,
    int CpuRpm,
    int GpuTemp,
    int GpuLoad,
    int GpuClockMhz,
    double GpuPowerW,
    int GpuVramUsedMb,
    int GpuVramTotalMb,
    int GpuRpm,
    bool GpuAsleep,
    double RamUsedGb,
    double RamTotalGb,
    int RamPercent,
    int BatteryPercent,
    bool BatteryOnline,
    bool HasBattery,
    PowerProfile Profile,
    FrameRateSnapshot FrameRate = default,
    double GpuPowerLimitW = 0);

/// <summary>
/// Selective hardware telemetry sampler for the tray overlay.
/// Only queries the hardware providers required by the user's selected metrics, never wakes a
/// sleeping dGPU, and allocates no managed objects on steady-state ticks.
/// </summary>
internal sealed class OverlayTelemetrySampler : IDisposable
{
    private readonly CpuClock _cpuClock = new();
    private readonly object _stateGate = new();
    private bool _haveCpuSample;
    private ulong _cpuIdle;
    private ulong _cpuKernel;
    private ulong _cpuUser;
    private bool _cpuClockOpened;
    private readonly FrameRateMonitor _frames = new();

    public void StartFrameSession() => _frames.StartSession();

    // The tray reconciles this under its overlay gate, independently of in-flight samples.
    public void SetFrameMetricsEnabled(bool enabled) => _frames.SetEnabled(enabled);

    public FrameRateSnapshot ReadFrameMetrics(MonitorMetric mask) => _frames.Read(mask);

    public async Task<OverlayTelemetrySnapshot> SampleAsync(
        MonitorMetric mask,
        NvidiaGpuManager gpuManager,
        PowerProfile activeProfile,
        CancellationToken ct,
        bool? deepGpuOverride = null)
    {
        var needEc = (mask & (MonitorMetric.CpuTemp | MonitorMetric.CpuFan |
                              MonitorMetric.GpuTemp | MonitorMetric.GpuFan)) != 0;
        var needCpuLoad = (mask & MonitorMetric.CpuLoad) != 0;
        var needCpuClock = (mask & MonitorMetric.CpuClock) != 0;
        var needRam = (mask & MonitorMetric.Ram) != 0;
        var needBattery = (mask & MonitorMetric.Battery) != 0;
        var needDeepGpu = (mask & (MonitorMetric.GpuLoad | MonitorMetric.GpuClock |
                                   MonitorMetric.GpuPower | MonitorMetric.GpuVram)) != 0;

        int cpuTemp = 0, cpuRpm = 0, gpuTemp = 0, gpuRpm = 0;
        if (needEc)
        {
            var ec = await Task.Run(AcerWmiManager.GetSystemTelemetry, ct).ConfigureAwait(false);
            cpuTemp = ec.CpuTemp;
            cpuRpm = ec.CpuRpm;
            gpuTemp = ec.GpuTemp;
            gpuRpm = ec.GpuRpm;
        }

        var cpuLoad = -1;
        lock (_stateGate)
        {
            if (needCpuLoad)
                cpuLoad = ReadCpuUsageLocked() ?? -1;
            else
                _haveCpuSample = false;
        }

        var cpuClockMhz = 0;
        lock (_stateGate)
        {
            if (needCpuClock)
            {
                _cpuClockOpened = true;
                if (_cpuClock.TryRead(out var mhz))
                    cpuClockMhz = (int)Math.Round(mhz);
            }
            else if (_cpuClockOpened)
            {
                _cpuClockOpened = false;
                _cpuClock.Close();
            }
        }

        double ramUsedGb = 0, ramTotalGb = 0;
        var ramPercent = 0;
        if (needRam)
            ReadMemory(out ramUsedGb, out ramTotalGb, out ramPercent);

        var batteryPercent = 0;
        var batteryOnline = false;
        var hasBattery = false;
        if (needBattery)
        {
            var power = SystemInformation.PowerStatus;
            batteryOnline = power.PowerLineStatus == PowerLineStatus.Online;
            hasBattery = power.BatteryChargeStatus != BatteryChargeStatus.NoSystemBattery &&
                         power.BatteryLifePercent <= 1.0f;
            if (hasBattery)
                batteryPercent = Math.Clamp((int)Math.Round(power.BatteryLifePercent * 100f), 0, 100);
        }

        var gpuLoad = -1;
        var gpuClockMhz = 0;
        var gpuPowerW = 0.0;
        var gpuPowerLimitW = 0.0;
        var gpuVramUsedMb = 0;
        var gpuVramTotalMb = 0;
        var gpuAsleep = false;

        var needDriverGpuTemp = (mask & MonitorMetric.GpuTemp) != 0 && gpuTemp == 0;
        if (needDeepGpu || needDriverGpuTemp)
        {
            gpuAsleep = GpuPowerState.IsAsleep;
            var deepGpuEnabled = deepGpuOverride ?? (SettingsManager.Get("DeepGpuTelemetry", 1) == 1);
            if (!gpuAsleep && deepGpuEnabled)
            {
                var smi = await gpuManager.GetNvmlTelemetryAsync(ct).ConfigureAwait(false);
                gpuAsleep = gpuManager.IsGpuSleeping;
                if (smi.HasData)
                {
                    if (gpuTemp == 0 && smi.CoreTemp > 0)
                        gpuTemp = smi.CoreTemp;
                    gpuLoad = smi.GpuLoad;
                    gpuClockMhz = smi.CurrentCoreClock;
                    gpuPowerW = smi.PowerDrawW;
                    gpuPowerLimitW = smi.EnforcedPowerLimitW;
                    gpuVramUsedMb = smi.VramUsedMb;
                    gpuVramTotalMb = smi.VramTotalMb;
                }
            }
        }

        return new OverlayTelemetrySnapshot(
            cpuTemp,
            cpuLoad,
            cpuClockMhz,
            cpuRpm,
            gpuTemp,
            gpuLoad,
            gpuClockMhz,
            gpuPowerW,
            gpuVramUsedMb,
            gpuVramTotalMb,
            gpuRpm,
            gpuAsleep,
            ramUsedGb,
            ramTotalGb,
            ramPercent,
            batteryPercent,
            batteryOnline,
            hasBattery,
            activeProfile,
            GpuPowerLimitW: gpuPowerLimitW);
    }

    public void Reset()
    {
        _frames.SetEnabled(false);
        lock (_stateGate)
        {
            _haveCpuSample = false;
            _cpuIdle = 0;
            _cpuKernel = 0;
            _cpuUser = 0;
            if (_cpuClockOpened)
            {
                _cpuClockOpened = false;
                _cpuClock.Close();
            }
        }
    }

    public void Dispose()
    {
        Reset();
        _frames.Dispose();
        _cpuClock.Dispose();
    }

    private int? ReadCpuUsageLocked()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
            return null;

        if (!_haveCpuSample)
        {
            _haveCpuSample = true;
            _cpuIdle = idle;
            _cpuKernel = kernel;
            _cpuUser = user;
            return null;
        }

        var idleDelta = idle - _cpuIdle;
        var total = (kernel - _cpuKernel) + (user - _cpuUser);
        _cpuIdle = idle;
        _cpuKernel = kernel;
        _cpuUser = user;

        if (total == 0)
            return null;

        return Math.Clamp((int)Math.Round(100.0 * ((double)total - idleDelta) / total), 0, 100);
    }

    private static void ReadMemory(out double usedGb, out double totalGb, out int percent)
    {
        usedGb = 0;
        totalGb = 0;
        percent = 0;

        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref status) || status.ullTotalPhys == 0)
            return;

        const double gb = 1024.0 * 1024.0 * 1024.0;
        totalGb = status.ullTotalPhys / gb;
        usedGb = (status.ullTotalPhys - status.ullAvailPhys) / gb;
        percent = Math.Clamp((int)status.dwMemoryLoad, 0, 100);
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }
}
