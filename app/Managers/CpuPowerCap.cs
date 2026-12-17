using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Forms;
using Nitrous.Diagnostics;
using Nitrous.Enums;
using Nitrous.Localization;

namespace Nitrous.Managers;

/// <summary>
/// Sustained (PL1) and burst (PL2) power caps written to MSR 0x610, held <b>per power profile</b>.
///
/// Lower-only by construction: each field is clamped to the highest request the firmware has made for this
/// profile on this power source, read from MCHBAR 0x59A0, so nothing here can ask the package for more power
/// than the firmware has itself asked for. PL1 is also held at or below PL2.
///
/// Per profile because the firmware's own numbers are neither fixed nor shared: on one ANV15-51 the same
/// Balanced mode asked 24, 29, 37, 41, 45 and 55 W over a single day (§23.193), and later 20 W idle against
/// 36-45 W under demand (§23.202). Values are stored per profile and power source, and a profile with no
/// value is left alone.
///
/// The live request is not the ceiling: it moves with load, so clamping to it made a 25 or 30 W cap
/// impossible the moment the request dipped. The ceiling is the highest value the firmware has been seen to
/// ask for, per profile and per power source, which is a bound the firmware chose.
///
/// Bit 63 (the lock) is never written: that would make the register refuse changes until the next boot.
/// </summary>
internal static class CpuPowerCap
{
    /// <summary>Below this a laptop is not usable for anything. A usability floor, not a vendor limit.</summary>
    public const int FloorWatts = 10;

    /// <summary>Usability floor for AMD VRM current caps (EDC / TDC), in amps.</summary>
    public const int FloorAmps = 10;

    private const string LegacyPl1Key = "CpuPowerCapWatts";
    private const string LegacyPl2Key = "CpuPowerCapBurstWatts";
    private const string AmdOriginalKey = "AmdPowerCapOriginal";

    private const ulong Pl1Mask = 0x7FFF;
    private const ulong Pl2Mask = 0x7FFFUL << 32;
    private const ulong Fields = Pl1Mask | Pl2Mask;
    private const ulong LockBit = 1UL << 63;

    private static readonly object Gate = new();

    private static readonly Dictionary<(PowerProfile Profile, bool Online), Limits> Learned = new();
    private static readonly Dictionary<(PowerProfile Profile, bool Online), AmdCeiling> LearnedAmd = new();
    private static (Limits Now, Limits Ask)? _dipNoted;

    public readonly record struct Limits(int Pl1, int Pl2);

    public readonly record struct AmdLimits(int PptWatts, int EdcAmps, int TdcAmps);

    public readonly record struct AmdCeiling(int FastWatts, int SlowWatts, int StapmWatts, int EdcAmps, int TdcAmps);

    public readonly record struct AmdSnapshot(AmdCeiling Ceiling, AmdLimits Live, AmdSmuPowerLimit.TableLimits Table);

    public readonly record struct Result(bool Ok, string Message);

    public static bool IsSupported => PawnIo.HasSupportedCpu;
    public static bool IsAmd => PawnIo.HasAmdCpu;

    /// <summary>The caps chosen for a profile; both zero when that profile follows the mode's own limits.</summary>
    public static Limits SavedFor(PowerProfile profile) =>
        Parse(SettingsManager.Get(KeyFor(profile), "")) ?? new Limits(0, 0);

    /// <summary>The profile whose cap keys are in force. A scene overlays its own values on the mode
    /// while it is active; otherwise the mode itself owns them, so a mode change follows the mode.</summary>
    public static PowerProfile TuningProfile() =>
        SceneTuningOverlay.CpuActive
            ? SceneTuningOverlay.CpuProfile
            : (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);

    public static void SaveFor(PowerProfile profile, int pl1, int pl2)
    {
        SettingsManager.Save(KeyFor(profile), $"{Math.Max(0, pl1)},{Math.Max(0, pl2)}");

        if (pl1 > 0 || pl2 > 0)
            SettingsManager.Save("CpuPowerCapConfigured", 1);
    }

    /// <summary>
    /// Whether any profile has ever been capped. Until then, mode changes write nothing at all; afterwards an
    /// uncapped profile means "follow this mode", which has to be enforced like a cap does.
    /// </summary>
    private static bool Configured => SettingsManager.Get("CpuPowerCapConfigured", 0) == 1;

    private static string KeyFor(PowerProfile profile) => $"CpuPowerCap_{profile}";

    /// <summary>
    /// Moves a cap saved by the single-value model (0.14.x) onto the profile that is active now, then clears
    /// it, so an upgrade does not silently drop a limit someone set.
    /// </summary>
    public static void MigrateLegacyCap(PowerProfile profile)
    {
        // 0.15.0-test.17 learns a ceiling per profile and power source; the one global pair an earlier
        // build remembered is not read any more and would only mislead a settings dump.
        SettingsManager.Delete("CpuPowerCapCeiling");
        SettingsManager.Delete("CpuPowerCapBurstCeiling");

        var pl1 = Math.Max(0, SettingsManager.Get(LegacyPl1Key, 0));
        var pl2 = Math.Max(0, SettingsManager.Get(LegacyPl2Key, 0));
        if (pl1 == 0 && pl2 == 0) return;

        if (SavedFor(profile) == new Limits(0, 0))
        {
            SaveFor(profile, pl1, pl2);
            Logger.Info($"CPU power cap: moved the saved cap {pl1}/{pl2} W onto {profile}.");
        }

        SettingsManager.Save(LegacyPl1Key, 0);
        SettingsManager.Save(LegacyPl2Key, 0);
    }

    /// <summary>
    /// The highest request the firmware has made for this profile on this power source: what a cap is clamped
    /// to. Battery and AC have separate tables, so they are remembered separately, and the value is kept
    /// across restarts so a dip at start-up does not hide a mode's real maximum.
    /// </summary>
    public static Limits? Ceilings(PowerProfile profile)
    {
        lock (Gate)
        {
            var key = (profile, IsOnline());
            var live = LiveAsk();

            if (!Learned.TryGetValue(key, out var known))
                known = Parse(SettingsManager.Get(MaxKey(key), "")) ?? new Limits(0, 0);

            if (live is { } seen && (seen.Pl1 > known.Pl1 || seen.Pl2 > known.Pl2))
            {
                known = new Limits(Math.Max(known.Pl1, seen.Pl1), Math.Max(known.Pl2, seen.Pl2));
                SettingsManager.Save(MaxKey(key), $"{known.Pl1},{known.Pl2}");
            }

            if (known.Pl1 <= 0 || known.Pl2 <= 0) return live;

            Learned[key] = known;
            return known;
        }
    }

    private static bool IsOnline() =>
        SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;

    private static string MaxKey((PowerProfile Profile, bool Online) key) =>
        $"CpuPowerCapMax_{key.Profile}_{(key.Online ? "AC" : "DC")}";

    /// <summary>The firmware's own request right now, or null when it cannot be read.</summary>
    private static Limits? LiveAsk()
    {
        var firmware = CpuPowerLimits.ReadFirmware();
        return firmware is { Pl1Watts: > 0, Pl2Watts: > 0 } mode
            ? new Limits((int)Math.Round(mode.Pl1Watts), (int)Math.Round(mode.Pl2Watts))
            : null;
    }

    /// <summary>A stored "pl1,pl2" pair, or null when it is missing or damaged.</summary>
    private static Limits? Parse(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return null;

        var parts = stored.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 ||
            !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pl1) ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pl2))
        {
            return null;
        }

        return new Limits(Math.Max(0, pl1), Math.Max(0, pl2));
    }

    /// <summary>What the register holds right now, or null when it cannot be read.</summary>
    public static Limits? Applied() =>
        CpuPowerLimits.ReadRegister() is { Pl1Watts: > 0 } held
            ? new Limits((int)Math.Round(held.Pl1Watts), (int)Math.Round(held.Pl2Watts))
            : null;

    /// <summary>Whether the register may be written right now.</summary>
    public static bool IsWritable() =>
        CpuPowerLimits.ReadRegisterRaw() is { } raw && (raw & LockBit) == 0;

    /// <summary>
    /// Writes both caps, clamped to <see cref="FloorWatts"/> and to this profile's ceiling, then reads them
    /// back. A null field means "leave this one at the mode's value".
    /// </summary>
    public static Result Apply(PowerProfile profile, int? pl1Watts, int? pl2Watts)
    {
        lock (Gate)
        {
            if (Ceilings(profile) is not { } mode)
                return Fail(Loc.T("this mode does not report its limits."));

            if (CpuPowerLimits.ReadRegisterRaw() is not { } raw)
                return Fail(Loc.T("MSR 0x610 could not be read."));

            if ((raw & LockBit) != 0)
                return Fail(Loc.T("the firmware has locked this until the next reboot."));

            var pl1 = Math.Clamp(pl1Watts ?? mode.Pl1, FloorWatts, mode.Pl1);
            var pl2 = Math.Clamp(pl2Watts ?? mode.Pl2, Math.Max(FloorWatts, pl1), mode.Pl2);

            if (pl1 > pl2)
                return Fail(Loc.T("the sustained limit cannot sit above the burst limit."));

            var value = (raw & ~Fields)
                        | ((ulong)pl1 * 8 & Pl1Mask)
                        | (((ulong)pl2 * 8) << 32 & Pl2Mask);

            if ((value & ~Fields) != (raw & ~Fields))
                return Fail(Loc.T("the new value would have changed another field; nothing written."));

            if (!PawnIo.WriteMsr(CpuPowerLimits.PackagePowerLimit, value))
                return Fail(Loc.T("the register refused the value."));

            if (CpuPowerLimits.ReadRegisterRaw() is not { } check || (check & Fields) != (value & Fields))
            {
                PawnIo.WriteMsr(CpuPowerLimits.PackagePowerLimit, raw);
                return Fail(Loc.T("the register did not keep the value; the old one is back."));
            }


            Logger.Info($"CPU power cap: {pl1} W sustained / {pl2} W burst " +
                        $"(this mode asks {mode.Pl1}/{mode.Pl2}).");

            return new Result(true, pl1 == mode.Pl1 && pl2 == mode.Pl2
                ? Loc.T("Following this mode's own limits.")
                : Loc.F("Capped to {0} W sustained / {1} W burst.", pl1, pl2));
        }
    }

    /// <summary>
    /// Puts both fields back to the mode's own request. That is the definition of "no cap", and because the
    /// ceilings are the firmware's own numbers it can never raise a limit above what the mode asked for.
    /// </summary>
    public static Result Reset(PowerProfile profile)
    {
        lock (Gate)
        {
            if (Ceilings(profile) is not { } mode)
                return Fail(Loc.T("this mode does not report its limits."));

            if (CpuPowerLimits.ReadRegisterRaw() is not { } raw)
                return Fail(Loc.T("MSR 0x610 could not be read."));

            if ((raw & LockBit) != 0)
                return Fail(Loc.T("the firmware has locked this until the next reboot."));

            Logger.Info($"CPU power cap: clearing, this mode asks {mode.Pl1}/{mode.Pl2} W, register holds " +
                        $"{Applied()?.Pl1 ?? 0}/{Applied()?.Pl2 ?? 0} W.");

            var value = (raw & ~Fields)
                        | ((ulong)mode.Pl1 * 8 & Pl1Mask)
                        | (((ulong)mode.Pl2 * 8) << 32 & Pl2Mask);

            if (!PawnIo.WriteMsr(CpuPowerLimits.PackagePowerLimit, value))
                return Fail(Loc.T("the register refused the value."));

            if (CpuPowerLimits.ReadRegisterRaw() is not { } check || (check & Fields) != (value & Fields))
                return Fail(Loc.T("the value did not stick; the register may be locked."));

            Logger.Info($"CPU power cap: cleared, back to the mode's {mode.Pl1}/{mode.Pl2} W.");
            return new Result(true, Loc.F("Back to {0} W sustained / {1} W burst.", mode.Pl1, mode.Pl2));
        }
    }

    internal static bool ShouldRestoreAcCeiling(
        bool isOnline,
        bool tuningEnabled,
        bool hasSavedCap,
        bool weakAdapter,
        int livePptWatts,
        int? ceilingPptWatts) =>
        isOnline && !weakAdapter && !(tuningEnabled && hasSavedCap) &&
        ceilingPptWatts is > 0 && livePptWatts < ceilingPptWatts.Value;

    /// <summary>
    /// On AC return, restores the active mode's recorded AC SMU table when no cap is in force and the
    /// live PPT is still the battery value (the firmware does not restore it on replug).
    /// </summary>
    public static Result? RestoreAcCeilingIfStale(PowerProfile activeMode, bool tuningEnabled)
    {
        if (!IsAmd || !AmdSmuPowerLimit.IsChipSupported || !PawnIo.IsInstalled) return null;

        var online = IsOnline();
        if (!online) return null;

        var weakAdapter = AcerCapabilitiesProvider.CachedAdapterStatus is { } adapter && (adapter & 1) == 0;

        // TuningProfile locks SceneTuningOverlay; read it before taking Gate to avoid nesting the locks.
        var hasSavedCap = tuningEnabled && SavedAmdFor(TuningProfile()) != default;

        lock (Gate)
        {
            if (ReadAmdSnapshot(activeMode) is not { } snap) return null;
            if (!ShouldRestoreAcCeiling(online, tuningEnabled, hasSavedCap, weakAdapter,
                    snap.Live.PptWatts, snap.Ceiling.FastWatts))
                return null;

            Logger.Info($"CPU power cap (AMD SMU): {activeMode} on AC is {snap.Live.PptWatts} W, below the " +
                        $"mode's {snap.Ceiling.FastWatts} W AC limit; restoring the mode's own table.");
            return ResetAmd(activeMode);
        }
    }

    /// <summary>
    /// Re-applies the saved cap at start-up, after a resume or on a periodic refresh. The ceilings come from
    /// the active mode (the firmware's own request) and the values from the tuning profile, so a mode change
    /// never moves the cap. A tuning profile with no saved cap is left entirely alone.
    /// </summary>
    /// <param name="activeMode">The power mode in force; its request is the ceiling the write is clamped to.</param>
    /// <param name="savedFrom">The profile whose saved cap is in force (see <see cref="TuningProfile"/>).</param>
    /// <param name="modeChanged">
    /// True when the power mode itself just changed. A periodic refresh passes false: the firmware's own
    /// request dips on its own, and following a dip down wrote 20 W over a 25 W cap minutes after it was set.
    /// </param>
    public static void Reassert(PowerProfile activeMode, PowerProfile savedFrom, bool modeChanged = false)
    {
        if (PawnIo.HasAmdCpu)
        {
            ReassertAmd(activeMode, savedFrom);
            return;
        }

        if (!Configured) return;

        if (Ceilings(activeMode) is not { } mode) return;
        if (Applied() is not { } now) return;

        var saved = SavedFor(savedFrom);

        // No cap in this profile: write nothing. Clearing here reverted the register on every mode change
        // into an uncapped profile, and modes change on their own - on AC/DC, from the tray, from hotkeys -
        // so a cap the user had just set disappeared without them touching anything. "Follow this mode"
        // is now an explicit action (RESET), not a side effect of where the machine happens to be.
        if (saved.Pl1 == 0 && saved.Pl2 == 0) return;

        var pl1 = Math.Min(saved.Pl1 == 0 ? mode.Pl1 : saved.Pl1, mode.Pl1);
        var pl2 = Math.Min(saved.Pl2 == 0 ? mode.Pl2 : saved.Pl2, mode.Pl2);
        var desired = new Limits(pl1, pl2);

        if (pl1 == now.Pl1 && pl2 == now.Pl2) return;

        var ask = LiveAsk();
        if (!ShouldWrite(now, ask, desired, modeChanged))
        {
            NoteDip(now, ask);
            return;
        }

        Apply(activeMode, pl1, pl2);
    }

    /// <summary>
    /// Whether a re-assert should touch the register.
    ///
    /// Raising, a mode change, and a register the firmware has taken back to its own numbers all write.
    /// A cap that merely sits above a request that dipped does not: the firmware lowers its own request
    /// on its own (DTT, or the charger sharing power with a charging battery), and writing that dip down
    /// turns the user's cap into a smaller number they never chose. The card still shows both numbers, so
    /// a register above the current request stays visible.
    /// </summary>
    internal static bool ShouldWrite(Limits now, Limits? ask, Limits desired, bool modeChanged)
    {
        if (desired == now) return false;
        if (modeChanged) return true;
        if (desired.Pl1 > now.Pl1 || desired.Pl2 > now.Pl2) return true;

        // Lowering only where the register still holds the firmware's own pair: then no cap is applied
        // yet, which is a fresh start or a firmware rewrite rather than a dip.
        return ask is { } live && now == live;
    }

    /// <summary>Logs a dip once per distinct pair, instead of once per refresh.</summary>
    private static void NoteDip(Limits now, Limits? ask)
    {
        if (ask is not { } live) return;
        if (_dipNoted == (now, live)) return;

        _dipNoted = (now, live);
        Logger.Info($"CPU power cap: leaving {now.Pl1}/{now.Pl2} W in place; this mode now asks " +
                    $"{live.Pl1}/{live.Pl2} W. A dip in the mode's own request is not written over the cap.");
    }


    // --- AMD SMU lower-only cap model -----------------------------------------------------------

    public static AmdLimits SavedAmdFor(PowerProfile profile) =>
        ParseAmdLimits(SettingsManager.Get(AmdKeyFor(profile), "")) ?? default;

    public static void SaveAmdFor(PowerProfile profile, int pptWatts, int edcAmps, int tdcAmps)
    {
        var ppt = Math.Max(0, pptWatts);
        var edc = Math.Max(0, edcAmps);
        var tdc = Math.Max(0, tdcAmps);
        SettingsManager.Save(AmdKeyFor(profile), $"{ppt},{edc},{tdc}");

        if (ppt > 0 || edc > 0 || tdc > 0)
            SettingsManager.Save("CpuPowerCapConfigured", 1);
    }

    private static string AmdKeyFor(PowerProfile profile) => $"AmdPowerCap_{profile}";

    private static string AmdMaxKey((PowerProfile Profile, bool Online) key) =>
        $"AmdPowerCapMax_{key.Profile}_{(key.Online ? "AC" : "DC")}";

    /// <summary>
    /// Cached or persisted AMD ceiling for this profile on the current power source, without touching
    /// PawnIO. Safe to read on the UI thread when opening the Scene editor.
    /// </summary>
    public static AmdCeiling? AmdCeilingsCached(PowerProfile profile)
    {
        lock (Gate)
        {
            var key = (profile, IsOnline());
            if (LearnedAmd.TryGetValue(key, out var cached) && cached.FastWatts > 0)
                return cached;

            var stored = ParseAmdCeiling(SettingsManager.Get(AmdMaxKey(key), ""));
            if (stored is { FastWatts: > 0 } loaded)
            {
                LearnedAmd[key] = loaded;
                return loaded;
            }

            // No learned max yet: the recorded stock table is still a safe ceiling for the card.
            var original = ParseAmdCeiling(SettingsManager.Get(AmdOriginalKey, ""));
            if (original is { FastWatts: > 0 } stock)
            {
                LearnedAmd[key] = stock;
                return stock;
            }

            return null;
        }
    }

    /// <summary>
    /// Reads the live AMD PM table, learns any higher per-profile/power-source ceiling, records the
    /// initial stock snapshot if none exists, and returns both the ceiling and live limits.
    /// </summary>
    public static AmdSnapshot? ReadAmdSnapshot(PowerProfile profile)
    {
        if (!AmdSmuPowerLimit.IsChipSupported || !PawnIo.IsInstalled)
            return null;

        if (!AmdSmuPowerLimit.TryReadTable(out var live, out _))
            return null;

        lock (Gate)
        {
            RememberAmdOriginal(profile, live);

            var key = (profile, IsOnline());
            if (!LearnedAmd.TryGetValue(key, out var known))
            {
                known = SeedCeiling(
                    known,
                    ParseAmdCeiling(SettingsManager.Get(AmdMaxKey(key), "")),
                    ParseAmdCeiling(SettingsManager.Get(AmdOriginalKey, "")));
            }

            var updated = new AmdCeiling(
                Math.Max(known.FastWatts, live.FastWatts),
                Math.Max(known.SlowWatts, live.SlowWatts),
                Math.Max(known.StapmWatts, live.StapmWatts),
                Math.Max(known.EdcAmps, live.EdcAmps ?? 0),
                Math.Max(known.TdcAmps, live.TdcAmps ?? 0));

            if (updated != known)
            {
                SettingsManager.Save(AmdMaxKey(key),
                    $"{updated.FastWatts},{updated.SlowWatts},{updated.StapmWatts},{updated.EdcAmps},{updated.TdcAmps}");
            }

            LearnedAmd[key] = updated;

            return new AmdSnapshot(
                updated,
                new AmdLimits(live.FastWatts, live.EdcAmps ?? 0, live.TdcAmps ?? 0),
                live);
        }
    }

    public static AmdCeiling? AmdCeilings(PowerProfile profile) =>
        ReadAmdSnapshot(profile)?.Ceiling ?? AmdCeilingsCached(profile);

    /// <summary>
    /// Computes strictly lower-only targets for every SMU field against the learned firmware ceiling.
    /// A null or non-positive request keeps that field at the mode's own ceiling.
    /// </summary>
    internal static (int Fast, int Slow, int Stapm, int? Edc, int? Tdc) ClampAmdTargets(
        AmdCeiling ceiling,
        int? pptWatts,
        int? edcAmps,
        int? tdcAmps)
    {
        var fast = Math.Clamp(
            pptWatts is > 0 ? pptWatts.Value : ceiling.FastWatts,
            Math.Min(FloorWatts, ceiling.FastWatts),
            ceiling.FastWatts);
        var slow = Math.Clamp(fast, Math.Min(FloorWatts, ceiling.SlowWatts), ceiling.SlowWatts);
        var stapm = Math.Clamp(fast, Math.Min(FloorWatts, ceiling.StapmWatts), ceiling.StapmWatts);

        int? edc = ceiling.EdcAmps > 0
            ? Math.Clamp(
                edcAmps is > 0 ? edcAmps.Value : ceiling.EdcAmps,
                Math.Min(FloorAmps, ceiling.EdcAmps),
                ceiling.EdcAmps)
            : null;

        int? tdc = ceiling.TdcAmps > 0
            ? Math.Clamp(
                tdcAmps is > 0 ? tdcAmps.Value : ceiling.TdcAmps,
                Math.Min(FloorAmps, ceiling.TdcAmps),
                ceiling.TdcAmps)
            : null;

        return (fast, slow, stapm, edc, tdc);
    }

    public static Result ApplyAmd(PowerProfile profile, int? pptWatts, int? edcAmps, int? tdcAmps)
    {
        if (!AmdSmuPowerLimit.IsChipSupported)
            return Fail(AmdSmuPowerLimit.UnsupportedReason());

        if (!PawnIo.IsInstalled)
            return Fail(Loc.T("PawnIO is not installed."));

        var ceiling = AmdCeilings(profile);
        if (ceiling is not { FastWatts: > 0 } mode)
            return Fail(Loc.T("this mode's SMU power table could not be read, so no restore point exists."));

        var (fast, slow, stapm, edc, tdc) = ClampAmdTargets(mode, pptWatts, edcAmps, tdcAmps);

        lock (Gate)
        {
            if (!AmdSmuPowerLimit.TryWriteLimits(fast, slow, stapm, edc, tdc, out var verified, out var message))
                return Fail(message);

            Logger.Info($"CPU power cap (AMD SMU): applied {verified.FastWatts} W PPT" +
                        (edc is > 0 ? $", {verified.EdcAmps ?? edc.Value} A EDC" : "") +
                        (tdc is > 0 ? $", {verified.TdcAmps ?? tdc.Value} A TDC" : "") +
                        $" (mode ceiling {mode.FastWatts} W" +
                        (mode.EdcAmps > 0 ? $" / {mode.EdcAmps} A EDC" : "") +
                        (mode.TdcAmps > 0 ? $" / {mode.TdcAmps} A TDC" : "") + ").");

            var atCeiling = fast == mode.FastWatts &&
                            (edc is null || edc.Value == mode.EdcAmps) &&
                            (tdc is null || tdc.Value == mode.TdcAmps);

            if (atCeiling)
                return new Result(true, Loc.T("Following this mode's own limits."));

            var summary = Loc.F("Capped to {0} W PPT", verified.FastWatts);
            if (edc is > 0) summary += Loc.F(" · {0} A EDC", verified.EdcAmps ?? edc.Value);
            if (tdc is > 0) summary += Loc.F(" · {0} A TDC", verified.TdcAmps ?? tdc.Value);
            return new Result(true, summary + ".");
        }
    }

    public static Result ResetAmd(PowerProfile profile) => ApplyAmd(profile, null, null, null);

    /// <summary>Writes the recorded stock AMD table back. Used when CPU tuning is turned off.</summary>
    public static Result RestoreAmdOriginal()
    {
        var original = ParseAmdCeiling(SettingsManager.Get(AmdOriginalKey, ""));
        if (original is not { FastWatts: > 0 } o)
            return Fail(Loc.T("no stock AMD power table has been recorded."));

        lock (Gate)
        {
            if (!AmdSmuPowerLimit.TryWriteLimits(
                    o.FastWatts, o.SlowWatts, o.StapmWatts,
                    o.EdcAmps > 0 ? o.EdcAmps : null,
                    o.TdcAmps > 0 ? o.TdcAmps : null,
                    out var verified, out var message))
                return Fail(message);

            Logger.Info($"CPU power cap (AMD SMU): restored the stock table {verified.FastWatts} W PPT" +
                        (verified.EdcAmps is { } e ? $", {e} A EDC" : "") +
                        (verified.TdcAmps is { } t ? $", {t} A TDC" : "") + ".");
            return new Result(true, Loc.T("Restored the stock AMD power table."));
        }
    }

    /// <summary>
    /// True when restoring the recorded AMD stock table on battery must be skipped: no learned DC ceiling
    /// exists to seed <see cref="ResetAmd"/>, and the recorded table may be the AC one.
    /// </summary>
    internal static bool SkipAmdRestoreOnBattery(bool online, bool hasStoredDcCeiling) =>
        !online && !hasStoredDcCeiling;

    /// <summary>The "no cap" restore for this machine: the stock table on AMD, the mode's request on Intel.</summary>
    public static Result RestoreFor(PowerProfile profile)
    {
        if (!IsAmd) return Reset(profile);

        var online = IsOnline();
        var hasStoredDcCeiling = !online &&
            ParseAmdCeiling(SettingsManager.Get(AmdMaxKey((profile, false)), "")) is not null;
        if (SkipAmdRestoreOnBattery(online, hasStoredDcCeiling))
        {
            Logger.Info($"CPU power cap (AMD SMU): on battery with no stored DC ceiling for {profile}; " +
                        "leaving the SMU untouched.");
            return new Result(true, "");
        }

        return online ? RestoreAmdOriginal() : ResetAmd(profile);
    }

    private static void ReassertAmd(PowerProfile activeMode, PowerProfile savedFrom)
    {
        if (!Configured || !AmdSmuPowerLimit.IsChipSupported || !PawnIo.IsInstalled) return;

        var saved = SavedAmdFor(savedFrom);
        if (saved == default) return;

        if (ReadAmdSnapshot(activeMode) is not { } snap || snap.Ceiling.FastWatts <= 0) return;

        var (fast, slow, stapm, edc, tdc) = ClampAmdTargets(
            snap.Ceiling,
            saved.PptWatts > 0 ? saved.PptWatts : null,
            saved.EdcAmps > 0 ? saved.EdcAmps : null,
            saved.TdcAmps > 0 ? saved.TdcAmps : null);

        if (snap.Live.PptWatts == fast &&
            (edc is null || snap.Live.EdcAmps == edc.Value) &&
            (tdc is null || snap.Live.TdcAmps == tdc.Value))
            return;

        lock (Gate)
        {
            if (AmdSmuPowerLimit.TryWriteLimits(fast, slow, stapm, edc, tdc, out var verified, out var message))
            {
                Logger.Info($"CPU power cap (AMD SMU): re-asserted {verified.FastWatts} W PPT" +
                            (edc is > 0 ? $", {verified.EdcAmps ?? edc.Value} A EDC" : "") +
                            (tdc is > 0 ? $", {verified.TdcAmps ?? tdc.Value} A TDC" : "") +
                            $" for {activeMode}.");
            }
            else
            {
                Logger.Warn($"CPU power cap (AMD SMU): re-assert skipped ({message}).");
            }
        }
    }

    /// <summary>One-line summary for Desktop DASH, safe to run off the UI thread.</summary>
    public static string ReadSummaryText()
    {
        if (PawnIo.HasAmdCpu)
        {
            if (!AmdSmuPowerLimit.IsChipSupported || !PawnIo.IsInstalled)
                return Loc.T("Not managed");

            if (!AmdSmuPowerLimit.TryReadTable(out var table, out _))
                return Loc.T("Not managed");

            var text = Loc.F("{0} W", table.FastWatts);
            if (table.EdcAmps is { } edc && table.TdcAmps is { } tdc)
                text += Loc.F(" · {0}/{1} A", edc, tdc);
            else if (table.EdcAmps is { } edcOnly)
                text += Loc.F(" · {0} A EDC", edcOnly);
            else if (table.TdcAmps is { } tdcOnly)
                text += Loc.F(" · {0} A TDC", tdcOnly);
            return text;
        }

        if (!PawnIo.HasIntelCpu) return Loc.T("Not managed");
        return Applied() is { } applied ? Loc.F("{0} / {1} W", applied.Pl1, applied.Pl2) : Loc.T("Not managed");
    }

    internal static AmdLimits? ParseAmdLimits(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return null;

        var parts = stored.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3 ||
            !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ppt) ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var edc) ||
            !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var tdc))
        {
            return null;
        }

        return new AmdLimits(Math.Max(0, ppt), Math.Max(0, edc), Math.Max(0, tdc));
    }

    /// <summary>
    /// The AMD ceiling to start from: the in-memory value, else the persisted per-profile max, else the
    /// recorded stock table. Reading firmware while already capped would learn the cap as the ceiling.
    /// </summary>
    internal static AmdCeiling SeedCeiling(AmdCeiling known, AmdCeiling? stored, AmdCeiling? original) =>
        known.FastWatts > 0 ? known
        : stored is { FastWatts: > 0 } storedCeiling ? storedCeiling
        : original is { FastWatts: > 0 } originalCeiling ? originalCeiling
        : default;

    internal static AmdCeiling? ParseAmdCeiling(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return null;

        var parts = stored.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 5 ||
            !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var fast) ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var slow) ||
            !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var stapm) ||
            !int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var edc) ||
            !int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var tdc) ||
            fast <= 0)
        {
            return null;
        }

        return new AmdCeiling(
            fast,
            slow > 0 ? slow : fast,
            stapm > 0 ? stapm : fast,
            Math.Max(0, edc),
            Math.Max(0, tdc));
    }

    private static void RememberAmdOriginal(PowerProfile profile, AmdSmuPowerLimit.TableLimits stock)
    {
        if (!string.IsNullOrWhiteSpace(SettingsManager.Get(AmdOriginalKey, "")))
            return;

        // The first read can happen while our own cap is live. Recording that as "stock" would
        // write the cap back on restore and seed it as the ceiling.
        var saved = SavedAmdFor(profile);
        if (saved.PptWatts == stock.FastWatts &&
            saved.EdcAmps == (stock.EdcAmps ?? 0) &&
            saved.TdcAmps == (stock.TdcAmps ?? 0))
            return;

        SettingsManager.Save(AmdOriginalKey,
            $"{stock.FastWatts},{stock.SlowWatts},{stock.StapmWatts},{stock.EdcAmps ?? 0},{stock.TdcAmps ?? 0}");
    }

    private static Result Fail(string message)
    {
        Logger.Warn($"CPU power cap: {message}");
        return new Result(false, message);
    }
}
