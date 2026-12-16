using System.Collections.Generic;
using Nitrous.Enums;

namespace Nitrous.Managers;

internal static class SceneTuningText
{
    public static string CpuFollows(PowerProfile profile)
    {
        if (!PawnIo.HasSupportedCpu) return "not managed on this machine";

        if (PawnIo.HasAmdCpu)
        {
            var saved = CpuPowerCap.SavedAmdFor(profile);
            var ceiling = CpuPowerCap.AmdCeilingsCached(profile) ?? CpuPowerCap.AmdCeilings(profile);
            return FormatAmdBase(saved, ceiling);
        }

        return FormatIntelBase(CpuPowerCap.SavedFor(profile), CpuPowerCap.Ceilings(profile));
    }

    internal static string FormatIntelBase(CpuPowerCap.Limits saved, CpuPowerCap.Limits? mode)
    {
        if (saved.Pl1 > 0 || saved.Pl2 > 0) return $"{saved.Pl1} W / {saved.Pl2} W";
        if (mode is { } m) return $"{m.Pl1} W / {m.Pl2} W";
        return "the mode's own request";
    }

    internal static string FormatAmdBase(CpuPowerCap.AmdLimits saved, CpuPowerCap.AmdCeiling? mode)
    {
        var text = FormatAmd(saved.PptWatts, saved.EdcAmps, saved.TdcAmps);
        if (text.Length > 0) return text;
        if (mode is { } m) return FormatAmd(m.FastWatts, m.EdcAmps, m.TdcAmps);
        return "the mode's own request";
    }

    private static string FormatAmd(int ppt, int edc, int tdc)
    {
        var parts = new List<string>(3);
        if (ppt > 0) parts.Add($"{ppt} W PPT");
        if (edc > 0) parts.Add($"{edc} A EDC");
        if (tdc > 0) parts.Add($"{tdc} A TDC");
        return string.Join(" · ", parts);
    }

    public static string GpuFollows(PowerProfile profile)
    {
        if (!NvidiaGpuManager.IsClockManagementEnabled()) return "GPU tuning is off";
        return FormatGpuBase(
            NvidiaGpuManager.SavedCoreOffset(profile),
            SettingsManager.Get($"GpuMemory_{profile}", 0),
            GpuThermalTarget.SavedFor(profile),
            GpuClockLimit.SavedFor(profile));
    }

    internal static string FormatGpuBase(int core, int memory, int thermal, int clock)
    {
        if (core == 0 && memory == 0 && thermal == 0 && clock == 0) return "stock, driver default";
        var text = $"{NvidiaGpuManager.FormatOffset(core)} / {NvidiaGpuManager.FormatOffset(memory)} MHz";
        if (thermal > 0) text += $", {thermal} °C";
        if (clock > 0) text += $", {clock} MHz cap";
        return text;
    }

    public static string CpuNote(PowerProfile profile, bool overrides) =>
        overrides
            ? $"Overrides this scene's power mode ({profile}) while active; the active power mode's own values return when the scene closes."
            : $"Follows this scene's power mode ({profile}): {CpuFollows(profile)}.";

    public static string GpuNote(PowerProfile profile, bool overrides) =>
        overrides
            ? $"Overrides this scene's power mode ({profile}) while active; the active power mode's own values return when the scene closes."
            : $"Follows this scene's power mode ({profile}): {GpuFollows(profile)}.";
}
