using System.Collections.Generic;
using Nitrous.Enums;
using Nitrous.Localization;

namespace Nitrous.Managers;

internal static class SceneTuningText
{
    public static string CpuFollows(PowerProfile profile)
    {
        if (!PawnIo.HasSupportedCpu) return Loc.T("not managed on this machine");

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
        if (saved.Pl1 > 0 || saved.Pl2 > 0) return Loc.F("{0} W / {1} W", saved.Pl1, saved.Pl2);
        if (mode is { } m) return Loc.F("{0} W / {1} W", m.Pl1, m.Pl2);
        return Loc.T("the mode's own request");
    }

    internal static string FormatAmdBase(CpuPowerCap.AmdLimits saved, CpuPowerCap.AmdCeiling? mode)
    {
        var text = FormatAmd(saved.PptWatts, saved.EdcAmps, saved.TdcAmps);
        if (text.Length > 0) return text;
        if (mode is { } m) return FormatAmd(m.FastWatts, m.EdcAmps, m.TdcAmps);
        return Loc.T("the mode's own request");
    }

    private static string FormatAmd(int ppt, int edc, int tdc)
    {
        var parts = new List<string>(3);
        if (ppt > 0) parts.Add(Loc.F("{0} W PPT", ppt));
        if (edc > 0) parts.Add(Loc.F("{0} A EDC", edc));
        if (tdc > 0) parts.Add(Loc.F("{0} A TDC", tdc));
        return string.Join(" · ", parts);
    }

    public static string GpuFollows(PowerProfile profile)
    {
        if (!NvidiaGpuManager.IsClockManagementEnabled()) return Loc.T("GPU tuning is off");
        return FormatGpuBase(
            NvidiaGpuManager.SavedCoreOffset(profile),
            SettingsManager.Get($"GpuMemory_{profile}", 0),
            GpuThermalTarget.SavedFor(profile),
            GpuClockLimit.SavedFor(profile));
    }

    internal static string FormatGpuBase(int core, int memory, int thermal, int clock)
    {
        if (core == 0 && memory == 0 && thermal == 0 && clock == 0) return Loc.T("stock, driver default");
        var text = Loc.F("{0} / {1} MHz", NvidiaGpuManager.FormatOffset(core), NvidiaGpuManager.FormatOffset(memory));
        if (thermal > 0) text += Loc.F(", {0} °C", thermal);
        if (clock > 0) text += Loc.F(", {0} MHz cap", clock);
        return text;
    }

    public static string CpuNote(PowerProfile profile, bool overrides) =>
        overrides
            ? Loc.F("Overrides this scene's power mode ({0}) while active; the active power mode's own values return when the scene closes.", profile)
            : Loc.F("Follows this scene's power mode ({0}): {1}.", profile, CpuFollows(profile));

    public static string GpuNote(PowerProfile profile, bool overrides) =>
        overrides
            ? Loc.F("Overrides this scene's power mode ({0}) while active; the active power mode's own values return when the scene closes.", profile)
            : Loc.F("Follows this scene's power mode ({0}): {1}.", profile, GpuFollows(profile));
}
