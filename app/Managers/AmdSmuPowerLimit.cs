using System;
using System.Collections.Generic;
using System.Threading;
using Nitrous.Diagnostics;
using Nitrous.Localization;
namespace Nitrous.Managers;

/// <summary>
/// AMD package power and VRM current limits via PawnIO's RyzenSMU module, using Universal x86 Tuning
/// Utility's MP1/RSMU mailbox triples and RyzenAdj's power-table layout.
///
/// Intel keeps PL1/PL2 in MSR 0x610. AMD exposes three independent limits in the SMU power table:
/// - **PPT** (watts): package power limit, written to the fast (PPT), STAPM, and slow (average)
///   messages. STT overwrites STAPM with the fast limit on modern APUs, so the fast field is what
///   both displays and read-back verification check.
/// - **EDC** (amps): peak VRM current limit for short bursts.
/// - **TDC** (amps): sustained VRM current limit.
///
/// Zero-polling and strictly lower-only: this class only performs register reads/writes when called
/// by <see cref="CpuPowerCap"/> on user Apply/Reset, event-driven re-assert, or UI refresh.
/// </summary>
internal static class AmdSmuPowerLimit
{
    private const string ReadRegister = "ioctl_read_smu_register";
    private const string WriteRegister = "ioctl_write_smu_register";
    private const string ResolvePmTable = "ioctl_resolve_pm_table";
    private const string UpdatePmTable = "ioctl_update_pm_table";
    private const string ReadPmTable = "ioctl_read_pm_table";

    private const string PciMutexName = @"Global\Access_PCI";

    private const int MailboxArguments = 6;
    private const int PollLimit = 8192;
    private const uint SmuOk = 0x01;

    // The power table's first six floats are the same across every table version:
    // 0x00 STAPM limit, 0x04 STAPM value, 0x08 fast limit, 0x0C fast value, 0x10 slow limit, 0x14 slow value.
    private const int PowerLimitFloat = 0;
    private const int TableCells = 128;

    private static readonly object Gate = new();

    internal readonly record struct Mailbox(uint Message, uint Response, uint Argument);

    /// <summary>A limit's message number on the primary MP1 mailbox, plus its RSMU fallback.</summary>
    internal readonly record struct Command(uint Primary, uint Fallback);

    internal sealed record Chip(
        string Name,
        Mailbox Mp1,
        Mailbox Rsmu,
        Command Power,
        Command Fast,
        Command Slow,
        Command Edc,
        Command Tdc);

    internal readonly record struct TableLimits(
        int FastWatts,
        int SlowWatts,
        int StapmWatts,
        int? EdcAmps,
        int? TdcAmps,
        uint Version,
        CurrentLayoutSource Layout = CurrentLayoutSource.Unknown);

    /// <summary>How the EDC/TDC offsets of a power table were established.</summary>
    internal enum CurrentLayoutSource { Verified, Probed, Unknown }

    // Sockets, as Universal x86 Tuning Utility addresses them.
    private static readonly Mailbox Mp1Apu = new(0x3B10528, 0x3B10564, 0x3B10998);
    private static readonly Mailbox Mp1Ft6 = new(0x3B10528, 0x3B10578, 0x3B10998);
    private static readonly Mailbox Mp1Strix = new(0x3B10928, 0x3B10978, 0x3B10998);
    private static readonly Mailbox Mp1Desktop = new(0x3B10530, 0x3B1057C, 0x3B109C4);
    private static readonly Mailbox RsmuApu = new(0x3B10A20, 0x3B10A80, 0x3B10A88);
    private static readonly Mailbox RsmuDesktop = new(0x3B10524, 0x3B10570, 0x3B10A40);

    public static bool IsChipSupported =>
        CpuVendor.Kind == CpuVendorKind.Amd && Resolve(CpuVendor.Family, CpuVendor.Model) is not null;

    public static string ChipName => Resolve(CpuVendor.Family, CpuVendor.Model)?.Name ?? "";

    public static string UnsupportedReason()
    {
        if (CpuVendor.Kind != CpuVendorKind.Amd)
            return Loc.T("This is not an AMD CPU, so there are no SMU messages to send.");

        if (CpuVendor.Family == 0)
            return Loc.T("The CPU's family and model could not be read, so its SMU messages are unknown.");

        return Loc.F("Family 0x{0:X} model 0x{1:X} has no known package-power messages, so the card stays unavailable.", CpuVendor.Family, CpuVendor.Model);
    }

    public static bool TryReadTable(out TableLimits limits, out string reason)
    {
        lock (Gate)
        {
            if (ChipForThisMachine(out var chipReason) is null)
            {
                limits = default;
                reason = chipReason;
                return false;
            }

            if (!PawnIo.IsInstalled)
            {
                limits = default;
                reason = Loc.T("PawnIO is not installed.");
                return false;
            }

            return TryReadTableUnlocked(out limits, out reason);
        }
    }

    /// <summary>
    /// Writes validated lower-only limits to the SMU mailboxes, waits for PM table refresh, and reads
    /// back to verify the fast PPT limit took effect.
    /// </summary>
    public static bool TryWriteLimits(
        int fastWatts,
        int slowWatts,
        int stapmWatts,
        int? edcAmps,
        int? tdcAmps,
        out TableLimits verified,
        out string message)
    {
        lock (Gate)
        {
            verified = default;

            var chip = ChipForThisMachine(out var chipReason);
            if (chip is null)
            {
                message = chipReason;
                return false;
            }

            if (!PawnIo.IsInstalled)
            {
                message = Loc.T("PawnIO is not installed, so the AMD SMU cannot be reached.");
                return false;
            }

            if (!Send(chip, chip.Power, (uint)stapmWatts * 1000u, "PPT", out var reason) ||
                !Send(chip, chip.Fast, (uint)fastWatts * 1000u, "PPT fast", out reason) ||
                !Send(chip, chip.Slow, (uint)slowWatts * 1000u, "average", out reason))
            {
                message = reason;
                return false;
            }

            if (edcAmps is > 0 && !Send(chip, chip.Edc, (uint)edcAmps.Value * 1000u, "EDC", out reason))
            {
                message = reason;
                return false;
            }

            if (tdcAmps is > 0 && !Send(chip, chip.Tdc, (uint)tdcAmps.Value * 1000u, "TDC", out reason))
            {
                message = reason;
                return false;
            }

            // The SMU answers before the PM table refreshes, so wait briefly then verify against the
            // fast limit (which STT does not overwrite with another field).
            Thread.Sleep(150);
            if (!TryReadTableUnlocked(out verified, out var readReason))
            {
                message = Loc.F("The SMU accepted the write, but the power table could not be read back ({0}).", readReason);
                return false;
            }

            if (verified.FastWatts != fastWatts)
            {
                message = Loc.F("The SMU kept {0} W instead of the requested {1} W (slow {2} W, STAPM {3} W).", verified.FastWatts, fastWatts, verified.SlowWatts, verified.StapmWatts);
                return false;
            }

            message = Loc.F("Applied {0} W PPT{1}{2}.",
                verified.FastWatts,
                edcAmps is > 0 ? Loc.F(", {0} A EDC", verified.EdcAmps ?? edcAmps.Value) : "",
                tdcAmps is > 0 ? Loc.F(", {0} A TDC", verified.TdcAmps ?? tdcAmps.Value) : "");
            return true;
        }
    }

    private static bool TryReadTableUnlocked(out TableLimits limits, out string reason)
    {
        limits = default;

        var resolved = PawnIo.ExecuteRyzenSmu(ResolvePmTable, 2);
        if (resolved is null)
        {
            // A sleep/resume cycle can leave the open handle stale; reopen once before failing.
            PawnIo.CloseRyzenSmu();
            resolved = PawnIo.ExecuteRyzenSmu(ResolvePmTable, 2);
        }

        if (resolved is not { Length: 2 })
        {
            reason = Loc.T("The SMU's power table could not be located.");
            return false;
        }

        // The first transfer after boot or resume can be accepted while the table is still empty, so
        // ask twice before reading, and retry once (re-resolving if needed) if it still fails.
        TransferTable();
        var floats = ReadTable();

        if (floats is null || floats.Length <= PowerLimitFloat + 4 || floats[PowerLimitFloat + 2] <= 0)
        {
            PawnIo.ExecuteRyzenSmu(ResolvePmTable, 2);
            TransferTable();
            floats = ReadTable();
        }

        if (floats is null || floats.Length <= PowerLimitFloat + 4)
        {
            reason = Loc.T("The SMU's power table could not be read.");
            return false;
        }

        var fast = (int)Math.Round(floats[PowerLimitFloat + 2]);
        var stapm = (int)Math.Round(floats[PowerLimitFloat]);
        var slow = (int)Math.Round(floats[PowerLimitFloat + 4]);

        if (fast <= 0) fast = stapm;
        if (fast <= 0)
        {
            reason = Loc.T("The SMU's power table did not hold a power limit to read.");
            return false;
        }

        if (slow <= 0) slow = fast;
        if (stapm <= 0) stapm = fast;

        var version = (uint)resolved[0];
        var layout = ResolveCurrentLayout(version, floats);

        int? edc = null;
        int? tdc = null;

        if (layout.Edc >= 0)
        {
            var amps = (int)MathF.Round(floats[layout.Edc / 4]);
            if (amps > 0) edc = amps;
        }

        if (layout.Tdc >= 0)
        {
            var amps = (int)MathF.Round(floats[layout.Tdc / 4]);
            if (amps > 0) tdc = amps;
        }

        limits = new TableLimits(fast, slow, stapm, edc, tdc, version, layout.Source);
        reason = "";
        return true;
    }

    private static Chip? ChipForThisMachine(out string reason)
    {
        if (CpuVendor.Kind != CpuVendorKind.Amd)
        {
            reason = UnsupportedReason();
            return null;
        }

        var chip = Resolve(CpuVendor.Family, CpuVendor.Model);
        if (chip is not null)
        {
            reason = "";
            return chip;
        }

        reason = UnsupportedReason();
        return null;
    }

    /// <summary>Maps CPUID Family/Model to UXTU's MP1/RSMU mailbox triples and power commands.</summary>
    internal static Chip? Resolve(int family, int model)
    {
        // Zen and Zen+ (17h).
        if (family == 23)
        {
            if (model is 1 or 8) return null;                          // Summit / Pinnacle Ridge
            if (model is 17 or 18 or 24 or 32 or 80) return Raven();
            if (model is 96 or 104) return Renoir();                   // Renoir, Lucienne
            if (model == 113) return null;                             // Matisse
            if (model is 144 or 145) return VanGogh();
            if (model == 160) return Mendocino();
        }
        // Zen 3 and Zen 4 (19h).
        else if (family == 25)
        {
            if (model == 33) return null;                              // Vermeer
            if (model is 63 or 68) return Mobile("Zen 3+ APU (Rembrandt)", Mp1Ft6);
            if (model == 80) return Renoir();                          // Cezanne / Barcelo
            if (model == 97) return Desktop("Zen 4 (Raphael, Dragon Range)");
            if (model is 116 or 120) return Mobile("Zen 4 APU (Phoenix)", Mp1Ft6);
            if (model is 117 or 124) return Mobile("Zen 4 APU (Hawk Point)", Mp1Ft6);
        }
        // Zen 5 (1Ah).
        else if (family == 26)
        {
            if (model == 68) return Desktop("Zen 5 (Granite Ridge, Fire Range)");
            if (model is 96 or 104) return Mobile("Zen 5 APU (Krackan Point)", Mp1Strix);
            if (model is 32 or 36) return Mobile("Zen 5 APU (Strix Point)", Mp1Strix);
            if (model == 112) return Mobile("Zen 5 APU (Strix Halo)", Mp1Strix);
        }

        return null;
    }

    private static Chip Raven() => new("Zen APU (Raven Ridge, Picasso, Dali)", Mp1Apu, RsmuApu,
        new Command(0x1A, 0x2E), new Command(0x1B, 0), new Command(0x1C, 0), new Command(0x22, 0), new Command(0x20, 0));

    private static Chip Renoir() => new("Zen 2/3 APU (Renoir, Lucienne, Cezanne)", Mp1Apu, RsmuApu,
        new Command(0x14, 0x31), new Command(0x15, 0), new Command(0x16, 0), new Command(0x1C, 0), new Command(0x1A, 0));

    private static Chip VanGogh() => new("Zen 2 APU (Van Gogh)", Mp1Ft6, RsmuApu,
        new Command(0x14, 0x31), new Command(0x15, 0), new Command(0x16, 0), new Command(0x1E, 0), new Command(0x1A, 0));

    private static Chip Mendocino() => new("Zen 2 APU (Mendocino)", Mp1Ft6, RsmuApu,
        new Command(0x14, 0x31), new Command(0x15, 0x32), new Command(0x16, 0x33), new Command(0x1C, 0x3A), new Command(0x1A, 0x38));

    private static Chip Mobile(string name, Mailbox mp1) => new(name, mp1, RsmuApu,
        new Command(0x14, 0x31), new Command(0x15, 0x32), new Command(0x16, 0x33), new Command(0x1C, 0x3A), new Command(0x1A, 0x38));

    private static Chip Desktop(string name) => new(name, Mp1Desktop, RsmuDesktop,
        new Command(0x4F, 0), new Command(0x3E, 0), new Command(0x5F, 0), new Command(0x3D, 0x58), new Command(0x3C, 0x57));

    /// <summary>
    /// Byte offsets for EDC and TDC in the SMU power table for known table versions (from RyzenAdj).
    /// -1 means no known offset for that current limit, so that row stays hidden rather than guessed.
    /// </summary>
    internal static (int Edc, int Tdc) CurrentOffsets(uint version) => version switch
    {
        // Picasso and its table revisions.
        0x001E0001 or 0x001E0002 or 0x001E0003 or 0x001E0004 or 0x001E0005 or 0x001E000A
            or 0x001E0101 => (0x28, 0x18),

        // Renoir, Lucienne, Cezanne, Rembrandt, Phoenix and Hawk Point.
        0x00370000 or 0x00370001 or 0x00370002 or 0x00370003 or 0x00370004 or 0x00370005
            or 0x00400001 or 0x00400002 or 0x00400003 or 0x00400004 or 0x00400005
            or 0x00450004 or 0x00450005
            or 0x004C0006 or 0x004C0007 or 0x004C0008 or 0x004C0009 => (0x30, 0x20),

        // Dragon Range / Raphael (RyzenAdj): only TDC.
        0x00540208 => (-1, 0x20),

        // Strix Point and Krackan Point: only the sustained current (TDC) is a known field.
        // 0x00650007 confirmed on the Nitro AN16S-61 (Ryzen AI 7 350) by the --probe-smu head dump:
        // TDC limit 90 A at 0x30, live value at 0x34. No EDC field was found in the head.
        0x005D0008 or 0x005D0009 or 0x005D000B or 0x00650005
            or 0x00650007 => (-1, 0x30),

        _ => (-1, -1)
    };

    /// <summary>
    /// Offsets by table family (the high 16 bits of the version), from RyzenAdj's layouts. Used only for
    /// versions not in <see cref="CurrentOffsets"/>, and always validated against the live table.
    /// </summary>
    internal static (int Edc, int Tdc) FamilyOffsets(uint version) => (version >> 16) switch
    {
        0x001E => (0x28, 0x18),
        0x0037 or 0x0040 or 0x0045 or 0x004C => (0x30, 0x20),
        0x0054 => (-1, 0x20),
        0x005D or 0x0065 => (-1, 0x30),
        _ => (-1, -1)
    };

    /// <summary>
    /// Picks EDC/TDC byte offsets: an exact verified version first, else the family layout, which is
    /// kept only where the live table's fields look like a current limit and its live value.
    /// </summary>
    internal static (int Edc, int Tdc, CurrentLayoutSource Source) ResolveCurrentLayout(uint version, float[] floats)
    {
        var source = CurrentLayoutSource.Verified;
        var (edc, tdc) = CurrentOffsets(version);

        if (edc < 0 && tdc < 0)
        {
            (edc, tdc) = FamilyOffsets(version);
            if (edc < 0 && tdc < 0) return (-1, -1, CurrentLayoutSource.Unknown);
            source = CurrentLayoutSource.Probed;
        }

        if (edc >= 0 && !IsPlausibleCurrentRow(floats, edc)) edc = -1;
        if (tdc >= 0 && !IsPlausibleCurrentRow(floats, tdc)) tdc = -1;

        if (source == CurrentLayoutSource.Probed)
        {
            var major = version >> 16;
            if (major is 0x005D or 0x0065)
            {
                // RyzenAdj: on Strix/Krackan the bytes 0x1C..0x2C are all zero.
                for (var offset = 0x1C; offset <= 0x2C; offset += 4)
                    if (offset / 4 >= floats.Length || floats[offset / 4] != 0f)
                        return (-1, -1, source);
            }

            if (edc >= 0 && tdc >= 0 && floats[edc / 4] < floats[tdc / 4])
                return (-1, -1, source);
        }

        return (edc, tdc, source);
    }

    private static bool IsPlausibleCurrentRow(float[] floats, int offset)
    {
        var index = offset / 4;
        if (index + 1 >= floats.Length) return false;

        var limit = floats[index];
        var live = floats[index + 1];
        if (!float.IsFinite(limit) || !float.IsFinite(live)) return false;
        if (limit < 10f || limit > 400f) return false;
        if (MathF.Abs(limit - MathF.Round(limit)) >= 0.05f) return false;
        return live >= 0f && live <= limit * 1.25f;
    }

    private static bool Send(Chip chip, Command command, uint millis, string what, out string reason)
    {
        if (TrySend(chip.Mp1, command.Primary, millis, out var error))
        {
            reason = "";
            return true;
        }

        if (command.Fallback != 0 && TrySend(chip.Rsmu, command.Fallback, millis, out error))
        {
            reason = "";
            return true;
        }

        reason = Loc.F("The SMU refused the {0} limit (message 0x{1:X}): {2}.", what, command.Primary, error);
        return false;
    }

    private static bool TrySend(Mailbox mailbox, uint message, uint value, out string error)
    {
        using var mutex = OpenPciMutex();
        var locked = mutex is not null && Wait(mutex);

        try
        {
            if (!locked)
            {
                error = Loc.T("Could not acquire the power settings lock.");
                return false;
            }

            if (!WaitForAnswer(mailbox.Response, out _, out error)) return false;
            if (!Write32(mailbox.Response, 0, out error)) return false;

            for (var i = 0; i < MailboxArguments; i++)
                if (!Write32(mailbox.Argument + (uint)(i * 4), i == 0 ? value : 0u, out error))
                    return false;

            if (!Write32(mailbox.Message, message, out error)) return false;
            if (!WaitForAnswer(mailbox.Response, out var status, out error)) return false;

            if (status == SmuOk) return true;

            error = Describe(status);
            return false;
        }
        finally
        {
            if (locked)
            {
                try { mutex!.ReleaseMutex(); }
                catch { /* abandoned mid-message; the next writer takes it over */ }
            }
        }
    }

    private static bool WaitForAnswer(uint register, out uint value, out string error)
    {
        for (var i = 0; i < PollLimit; i++)
        {
            if (Read32(register, out value, out _) && value != 0)
            {
                error = "";
                return true;
            }
        }

        value = 0;
        error = Loc.T("the SMU did not answer");
        return false;
    }

    private static bool Read32(uint register, out uint value, out string error)
    {
        value = 0;

        var cells = PawnIo.ExecuteRyzenSmu(ReadRegister, 1, register);
        if (cells is not { Length: > 0 })
        {
            error = Loc.F("register 0x{0:X} could not be read", register);
            return false;
        }

        value = (uint)cells[0];
        error = "";
        return true;
    }

    private static bool Write32(uint register, uint value, out string error)
    {
        if (PawnIo.ExecuteRyzenSmuVoid(WriteRegister, register, value))
        {
            error = "";
            return true;
        }

        error = Loc.F("register 0x{0:X} could not be written", register);
        return false;
    }

    private static Mutex? OpenPciMutex()
    {
        try
        {
            return new Mutex(false, PciMutexName);
        }
        catch (UnauthorizedAccessException)
        {
            try { return Mutex.OpenExisting(PciMutexName); }
            catch { return null; }
        }
        catch
        {
            return null;
        }
    }

    private static bool Wait(Mutex mutex)
    {
        try { return mutex.WaitOne(5000); }
        catch (AbandonedMutexException) { return true; }
        catch { return false; }
    }

    private static string Describe(uint status) => status switch
    {
        0xFE => Loc.T("this chip has no such message"),
        0xFD => Loc.T("a prerequisite is not met (overclocking is disabled, or a lower limit must be raised first)"),
        0xFC => Loc.T("the SMU is busy"),
        0xFF => Loc.T("the SMU reported a failure"),
        _ => Loc.F("status 0x{0:X2}", status)
    };

    private static void TransferTable()
    {
        PawnIo.ExecuteRyzenSmuVoid(UpdatePmTable);
        Thread.Sleep(80);
        PawnIo.ExecuteRyzenSmuVoid(UpdatePmTable);
        Thread.Sleep(150);
    }

    private static float[]? ReadTable()
    {
        var cells = PawnIo.ExecuteRyzenSmu(ReadPmTable, TableCells);
        if (cells is null || cells.Length < 6) return null;

        // Each cell is one 64-bit qword of the table, little-endian: two 32-bit floats per cell.
        var floats = new float[cells.Length * 2];
        for (var i = 0; i < cells.Length; i++)
        {
            floats[i * 2] = BitConverter.Int32BitsToSingle((int)(uint)(cells[i] & 0xFFFFFFFF));
            floats[i * 2 + 1] = BitConverter.Int32BitsToSingle((int)(uint)(cells[i] >> 32));
        }

        return floats;
    }

    private static string MailboxLine(Mailbox mailbox) =>
        Read32(mailbox.Response, out var status, out _) && status != 0
            ? $"answering (status 0x{status:X})"
            : "no answer (status 0)";

    /// <summary>
    /// A read-only report of what the SMU route sees on this machine. Writes no SMU message and saves
    /// no settings.
    /// </summary>
    public static string[] Probe()
    {
        var lines = new List<string>
        {
            $"CPU:       {(string.IsNullOrWhiteSpace(CpuVendor.Name) ? "unknown" : CpuVendor.Name)}",
            $"Vendor:    {CpuVendor.Kind}",
            $"Family:    {CpuVendor.Family} (0x{CpuVendor.Family:X})  Model: {CpuVendor.Model} (0x{CpuVendor.Model:X})"
        };

        if (CpuVendor.Kind != CpuVendorKind.Amd)
        {
            lines.Add("Route:     Intel MSR 0x610 - this is not an AMD CPU, so the SMU route is not used here.");
            return lines.ToArray();
        }

        lines.Add("Route:     AMD SMU mailbox");

        var chip = ChipForThisMachine(out var chipReason);
        if (chip is null)
        {
            lines.Add($"Chip:      not supported - {chipReason}");
            lines.Add("");
            lines.Add("Verdict:   the card stays unavailable on this chip.");
            return lines.ToArray();
        }

        lines.Add($"Chip:      {chip.Name}");
        lines.Add($"MP1:       msg 0x{chip.Mp1.Message:X}  rsp 0x{chip.Mp1.Response:X}  arg 0x{chip.Mp1.Argument:X}");
        lines.Add($"RSMU:      msg 0x{chip.Rsmu.Message:X}  rsp 0x{chip.Rsmu.Response:X}  arg 0x{chip.Rsmu.Argument:X}");
        lines.Add($"SMU msgs:  PPT 0x{chip.Power.Primary:X}/0x{chip.Power.Fallback:X}  " +
                  $"fast 0x{chip.Fast.Primary:X}/0x{chip.Fast.Fallback:X}  " +
                  $"slow 0x{chip.Slow.Primary:X}/0x{chip.Slow.Fallback:X}  " +
                  $"EDC 0x{chip.Edc.Primary:X}/0x{chip.Edc.Fallback:X}  " +
                  $"TDC 0x{chip.Tdc.Primary:X}/0x{chip.Tdc.Fallback:X}");

        if (!PawnIo.IsInstalled)
        {
            lines.Add("RyzenSMU:  not reachable - PawnIO is not installed.");
            lines.Add("");
            lines.Add("Verdict:   the card stays unavailable: install PawnIO and run this again.");
            return lines.ToArray();
        }

        if (!PawnIo.Answers)
        {
            lines.Add("RyzenSMU:  driver did not answer (elevation required or PawnIO stopped).");
            lines.Add("");
            lines.Add("Verdict:   the card stays unavailable until PawnIO answers.");
            return lines.ToArray();
        }

        lines.Add("RyzenSMU:  module loaded");

        lock (Gate)
        {
            lines.Add($"MP1 mailbox:  {MailboxLine(chip.Mp1)}");
            lines.Add($"RSMU mailbox: {MailboxLine(chip.Rsmu)}");
        }
        if (!TryReadTable(out var limits, out var reason))
        {
            lines.Add($"PM table:  {reason}");
            lines.Add("");
            lines.Add("Verdict:   the SMU power table could not be read.");
            return lines.ToArray();
        }

        var offsets = limits.Layout == CurrentLayoutSource.Probed
            ? FamilyOffsets(limits.Version)
            : CurrentOffsets(limits.Version);
        if (limits.EdcAmps is null) offsets.Edc = -1;
        if (limits.TdcAmps is null) offsets.Tdc = -1;
        var layoutName = limits.Layout.ToString().ToLowerInvariant();
        lines.Add($"PM table:  version 0x{limits.Version:X}  layout {layoutName}  offsets EDC {(offsets.Edc >= 0 ? $"0x{offsets.Edc:X}" : "none")}  TDC {(offsets.Tdc >= 0 ? $"0x{offsets.Tdc:X}" : "none")}");
        lines.Add($"Limits:    PPT (fast) {limits.FastWatts} W  slow {limits.SlowWatts} W  " +
                  $"STAPM {limits.StapmWatts} W  " +
                  $"EDC {(limits.EdcAmps is { } e ? $"{e} A" : "not exposed")}  " +
                  $"TDC {(limits.TdcAmps is { } t ? $"{t} A" : "not exposed")}");

        if (limits.Layout != CurrentLayoutSource.Verified || offsets.Edc < 0 || offsets.Tdc < 0)
        {
            float[]? dump;
            lock (Gate) dump = ReadTable();
            if (dump is not null)
            {
                lines.Add("Head floats (0x00..0x5C):");
                var count = Math.Min(24, dump.Length);
                for (var i = 0; i < count; i += 4)
                {
                    var row = $"  0x{i * 4:X2}:";
                    for (var j = i; j < Math.Min(i + 4, count); j++)
                        row += $"  [0x{j * 4:X2}]={dump[j]:0.##}";
                    lines.Add(row);
                }
            }
        }

        lines.Add("");
        lines.Add("Verdict:   the card is available on this chip (lower-only PPT/EDC/TDC, hiding any unexposed current row).");
        return lines.ToArray();
    }
}
