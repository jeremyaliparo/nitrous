using System;
using System.Linq;
using System.Runtime.InteropServices;
using NvAPIWrapper;
using NvAPIWrapper.GPU;
using NvAPIWrapper.Native;
using NvAPIWrapper.Native.GPU;
using Nitrous.Diagnostics;
using Nitrous.Enums;
using Nitrous.Helpers;
using Nitrous.Localization;

namespace Nitrous.Managers;

/// <summary>
/// A cap on the GPU's boost clock: the write is NVML's locked clocks (the call `nvidia-smi -lgc 0,N` makes),
/// and the read-back is NVAPI's clock-boost lock.
///
/// Two different surfaces on purpose, and the split is not obvious:
/// - **Writing** through `NvAPI_GPU_SetClockBoostLock` directly is a different operation - it pins a point
///   on the V/F curve by voltage. G-Helper, which ships this feature, shells out to
///   `nvidia-smi -lgc 0,clock` and so do we, through the same NVML entry point.
/// - **Reading** has no NVML equivalent on this driver (`nvmlDeviceGetGpuLockedClocks` is not exported), but
///   the driver stores the active cap in MHz in the *voltage* field of the first clock-boost lock entry.
///   That is how G-Helper reports it, and it was confirmed here: with `-lgc 0,1500` the entry reads
///   `Manual, 1500 mV`.
///
/// Held per power profile, and written only when "Manage GPU tuning" is on.
/// </summary>
internal static class GpuClockLimit
{
    private const string NvmlDll = "nvml.dll";
    private const uint ClockGraphics = 0;
    private static readonly object MaxClockGate = new();
    private static int? _cachedStockMaximumMhz;

    /// <summary>Below this a cap is indistinguishable from idle; G-Helper uses 400 and so do we.</summary>
    public const int FloorMhz = 400;

    /// <summary>
    /// The top the cap may be set to: the driver's own maximum plus the core offset, because the offset
    /// lifts the V/F curve above the stock table. Measured on the AN16S-61: a 3150 MHz lock above the
    /// 3090 MHz stock maximum was accepted and read back as held. A negative offset does not lower the
    /// range - it only lowers what the card will actually reach.
    /// </summary>
    public static int CeilingFor(int stockMaximum, int coreOffset) =>
        Math.Max(FloorMhz, stockMaximum + Math.Max(0, coreOffset));

    public readonly record struct Result(bool Ok, string Message);

    /// <summary>Whether Nitrous may write GPU settings at all - the one gate the GPU page exposes.</summary>
    public static bool Managing => SettingsManager.Get("ManageGpuClocks", 0) == 1;

    /// <summary>The cap chosen for a profile, or zero for none.</summary>
    public static int SavedFor(PowerProfile profile) =>
        Math.Max(0, SettingsManager.Get(KeyFor(profile), 0));

    public static void SaveFor(PowerProfile profile, int mhz) =>
        SettingsManager.Save(KeyFor(profile), Math.Max(0, mhz));

    private static string KeyFor(PowerProfile profile) => $"GpuClockLimit_{profile}";

    /// <summary>
    /// The cap the driver currently holds, in MHz, or zero when there is none. Read from the NVAPI lock
    /// entry because NVML exposes no getter for it.
    /// </summary>
    public static int? CurrentCapMhz()
    {
        if (GpuPowerState.IsAsleep) return null;

        try
        {
            NVIDIA.Initialize();

            var gpu = LaptopGpu();
            if (gpu is null) return null;

            var locks = GPUApi.GetClockBoostLock(gpu.Handle).ClockBoostLocks;
            if (locks.Length == 0) return null;

            var first = locks[0];
            var mhz = (int)(first.VoltageInMicroV / 1000);

            return first.LockMode == ClockLockMode.None || mhz <= 0 ? 0 : mhz;
        }
        catch (Exception ex)
        {
            Logger.Warn($"GPU clock limit: the current cap could not be read: {ex.Message}");
            return null;
        }
    }

    /// <summary>The GPU's maximum boost clock, which bounds what may be offered. Null when unavailable.</summary>
    public static int? MaximumMhz()
    {
        lock (MaxClockGate)
        {
            if (_cachedStockMaximumMhz is { } cached) return cached;
        }

        if (GpuPowerState.IsAsleep) return null;

        var value = NvmlHost.ReadMaxClockMhz();
        if (value is > 0)
        {
            lock (MaxClockGate) _cachedStockMaximumMhz = value;
        }

        return value;
    }

    /// <summary>Called inside the short-lived <see cref="NvmlHost"/> child process only.</summary>
    internal static int? ReadMaxClockInProcess()
    {
        if (GpuPowerState.IsAsleep) return null;

        var initialized = false;
        try
        {
            if (NvmlInit() != 0) return null;
            initialized = true;

            if (NvmlDevice(0, out _) is not { } handle) return null;
            if (NvmlGetMaxClock(handle, ClockGraphics, out var mhz) != 0) return null;

            return (int)mhz;
        }
        catch (Exception ex)
        {
            Logger.Warn($"GPU clock limit: the maximum clock could not be read: {ex.Message}");
            return null;
        }
        finally
        {
            if (initialized && !GpuPowerState.IsAsleep)
                try { NvmlShutdown(); } catch { }
        }
    }

    /// <summary>
    /// Applies a cap, or clears it, then reads the driver back and says what it actually holds. A cap at or
    /// above the ceiling is treated as "no cap", which is also what G-Helper does. The ceiling follows the
    /// core offset, so a cap can sit above the stock maximum where the offset puts the clock there.
    /// </summary>
    public static Result Apply(int? mhz, int coreOffset)
    {
        if (GpuPowerState.IsAsleep)
            return new Result(false, Loc.T("The GPU is asleep."));

        try
        {
            // Fast no-op check via NVAPI (already loaded in-process) so clearing an already-uncapped
            // GPU or re-applying an active cap never spawns a child or loads nvml.dll.
            if (mhz is null or <= 0)
            {
                if (CurrentCapMhz() == 0)
                {
                    Logger.Info("GPU clock limit: requested no cap, driver reports no cap.");
                    return new Result(true, Loc.T("No cap; the GPU boosts freely."));
                }
            }
            else
            {
                int? cachedStock;
                lock (MaxClockGate) cachedStock = _cachedStockMaximumMhz;

                if (cachedStock is > 0)
                {
                    var ceiling = CeilingFor(cachedStock.Value, coreOffset);
                    var wanted = Math.Clamp(mhz.Value, FloorMhz, Math.Max(ceiling, FloorMhz));
                    var desired = wanted >= ceiling ? 0 : wanted;
                    if (CurrentCapMhz() == desired)
                    {
                        Logger.Info(desired > 0
                            ? $"GPU clock limit: requested {desired} MHz, driver reports {desired} MHz."
                            : "GPU clock limit: requested no cap, driver reports no cap.");
                        return new Result(true, desired > 0
                            ? Loc.F("Capped at {0} MHz.", desired)
                            : Loc.T("No cap; the GPU boosts freely."));
                    }
                }
            }

            var reply = NvmlHost.ApplyClockLimit(mhz, coreOffset);
            if (reply is null)
                return new Result(false, Loc.T("The NVML helper did not answer."));

            if (reply.StockMax > 0)
            {
                lock (MaxClockGate) _cachedStockMaximumMhz = reply.StockMax;
            }

            if (!reply.Ok)
            {
                if (reply.Status != 0)
                {
                    Logger.Warn($"GPU clock limit: NVML returned {reply.Status} for {(reply.Target > 0 ? reply.Target.ToString() : "reset")}.");
                    return new Result(false, Loc.F("NVML refused the change ({0}).", reply.Status));
                }

                return new Result(false, reply.Error ?? Loc.T("NVML would not initialise."));
            }

            if (GpuPowerState.IsAsleep)
                return new Result(false, Loc.T("The GPU went to sleep before the cap could be verified."));

            var target = reply.Target;
            var actual = CurrentCapMhz();

            Logger.Info($"GPU clock limit: requested {(target > 0 ? $"{target} MHz" : "no cap")}, " +
                        $"driver reports {(actual is { } held ? (held > 0 ? $"{held} MHz" : "no cap") : "nothing")}.");

            if (actual is not { } current)
                return new Result(false, Loc.T("The cap was sent but the driver would not report it back."));

            if (current != target)
                return new Result(false, Loc.F("The driver kept {0} instead.", current > 0 ? Loc.F("{0} MHz", current) : Loc.T("no cap")));

            return new Result(true, target > 0
                ? Loc.F("Capped at {0} MHz.", target)
                : Loc.T("No cap; the GPU boosts freely."));
        }
        catch (Exception ex)
        {
            Logger.Warn($"GPU clock limit: the write failed: {ex.Message}");
            return new Result(false, Loc.T("The driver refused the change (administrator rights are required)."));
        }
    }

    /// <summary>Called inside the short-lived <see cref="NvmlHost"/> child process only.</summary>
    internal static NvmlHost.ApplyReply ApplyNvmlInProcess(int? mhz, int coreOffset)
    {
        if (GpuPowerState.IsAsleep)
            return new NvmlHost.ApplyReply(false, 0, 0, 0, Loc.T("The GPU is asleep."));

        var initialized = false;
        try
        {
            if (NvmlInit() != 0)
                return new NvmlHost.ApplyReply(false, 0, 0, 0, Loc.T("NVML would not initialise."));
            initialized = true;

            if (NvmlDevice(0, out _) is not { } handle)
                return new NvmlHost.ApplyReply(false, 0, 0, 0, Loc.T("NVML reports no device."));

            var stock = NvmlGetMaxClock(handle, ClockGraphics, out var max) == 0 ? (int)max : 0;
            var ceiling = stock > 0 ? CeilingFor(stock, coreOffset) : 0;
            if (mhz is > 0 && ceiling <= 0)
                return new NvmlHost.ApplyReply(false, 0, 0, 0, Loc.T("NVML does not report a maximum clock."));

            var target = mhz is { } wanted ? Math.Clamp(wanted, FloorMhz, Math.Max(ceiling, FloorMhz)) : 0;

            if (ceiling > 0 && target >= ceiling) target = 0;

            var status = target > 0
                ? NvmlLock(handle, 0, (uint)target)
                : NvmlReset(handle);

            return new NvmlHost.ApplyReply(status == 0, status, target, stock, null);
        }
        catch (Exception ex)
        {
            return new NvmlHost.ApplyReply(false, 0, 0, 0, ex.Message);
        }
        finally
        {
            if (initialized && !GpuPowerState.IsAsleep)
                try { NvmlShutdown(); } catch { }
        }
    }

    /// <summary>
    /// Applies the profile's cap on a mode change, at start-up or after a resume. A profile with no cap
    /// clears the driver's lock: the cap is one global setting, so "this profile has none" can only mean
    /// no lock, or the previous profile's cap would follow the user into every mode.
    /// </summary>
    public static void Reassert(PowerProfile profile)
    {
        if (!Managing || GpuPowerState.IsAsleep) return;

        var saved = SavedFor(profile);
        if (CurrentCapMhz() is not { } current) return;

        // The ceiling follows this profile's own offset, so a saved cap above the stock maximum stays
        // where it was set. Compare against what Apply will actually hold, not the raw setting: a cap at
        // or above the ceiling is written as "no cap", and comparing the raw value would re-apply it on
        // every tick forever.
        var core = NvidiaGpuManager.SavedCoreOffset(profile);
        var effective = saved;

        if (saved > 0)
        {
            var ceiling = MaximumMhz() is { } stock ? CeilingFor(stock, core) : 0;
            if (ceiling > 0)
            {
                effective = Math.Clamp(saved, FloorMhz, ceiling);
                if (effective >= ceiling) effective = 0;
            }
        }

        if (current == effective) return;
        if (GpuPowerState.IsAsleep) return;

        // Apply(null) is what clears the lock; zero would be clamped up to the floor.
        Apply(effective == 0 ? null : effective, core);
    }

    private static PhysicalGPU? LaptopGpu() =>
        PhysicalGPU.GetPhysicalGPUs()
            .OrderByDescending(candidate => candidate.SystemType == SystemType.Laptop)
            .FirstOrDefault();

    private static IntPtr? NvmlDevice(uint index, out IntPtr device)
    {
        device = IntPtr.Zero;
        return NvmlGetHandle(index, out device) == 0 && device != IntPtr.Zero ? device : null;
    }

    [DllImport(NvmlDll, EntryPoint = "nvmlInit_v2")]
    private static extern int NvmlInit();

    [DllImport(NvmlDll, EntryPoint = "nvmlShutdown")]
    private static extern int NvmlShutdown();

    [DllImport(NvmlDll, EntryPoint = "nvmlDeviceGetHandleByIndex_v2")]
    private static extern int NvmlGetHandle(uint index, out IntPtr device);

    [DllImport(NvmlDll, EntryPoint = "nvmlDeviceGetMaxClockInfo")]
    private static extern int NvmlGetMaxClock(IntPtr device, uint clockType, out uint mhz);

    [DllImport(NvmlDll, EntryPoint = "nvmlDeviceSetGpuLockedClocks")]
    private static extern int NvmlLock(IntPtr device, uint minMhz, uint maxMhz);

    [DllImport(NvmlDll, EntryPoint = "nvmlDeviceResetGpuLockedClocks")]
    private static extern int NvmlReset(IntPtr device);
}
