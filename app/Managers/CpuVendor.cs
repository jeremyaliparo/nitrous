using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Nitrous.Managers;

/// <summary>Which CPU vendor this machine has, so the power-limit card can pick its route.</summary>
internal enum CpuVendorKind
{
    Other,
    Intel,
    Amd
}

/// <summary>
/// The CPU vendor, its marketing name and its family / model, read once from the key the kernel
/// fills in.
///
/// The two power-limit routes are not interchangeable. Intel keeps PL1 / PL2 in MSR 0x610, which
/// PawnIO's IntelMSR module writes; AMD keeps them in the SMU's power table, reached by posting
/// messages to the SMU mailbox, and which messages those are depends on the family and model - the
/// same pair Universal x86 Tuning Utility switches on.
/// </summary>
internal static class CpuVendor
{
    private const string ProcessorKey = @"HARDWARE\DESCRIPTION\System\CentralProcessor\0";

    private static string _name = "";
    private static CpuVendorKind _kind = CpuVendorKind.Other;
    private static int _family;
    private static int _model;

    static CpuVendor()
    {
        _name = "";
        _kind = CpuVendorKind.Other;

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(ProcessorKey);
            if (key == null) return;

            _name = (key.GetValue("ProcessorNameString") as string)?.Trim() ?? "";

            _kind = (key.GetValue("VendorIdentifier") as string)?.Trim() switch
            {
                "GenuineIntel" => CpuVendorKind.Intel,
                "AuthenticAMD" => CpuVendorKind.Amd,
                _ => CpuVendorKind.Other
            };

            (_family, _model) = ParseIdentifier(key.GetValue("Identifier") as string);
        }
        catch
        {
            // A key that cannot be read leaves the card unavailable, which is the truthful answer.
        }
    }

#if SANDBOX
    public static CpuVendorKind Kind =>
        HardwareSandbox.Active ? HardwareSandbox.Laptop.CpuVendor : _kind;
#else
    public static CpuVendorKind Kind => _kind;
#endif

    /// <summary>
    /// The CPU's own name, e.g. "13th Gen Intel(R) Core(TM) i9-13900H", or empty when the key did
    /// not answer.
    /// </summary>
#if SANDBOX
    public static string Name =>
        HardwareSandbox.Active ? HardwareSandbox.Profile.Cpu.Name : _name;
#else
    public static string Name => _name;
#endif

    /// <summary>CPUID family: 23 is Zen / Zen+, 25 Zen 3 and Zen 4, 26 Zen 5. 0 when unread.</summary>
#if SANDBOX
    public static int Family =>
        HardwareSandbox.Active ? HardwareSandbox.Profile.Cpu.Family : _family;
#else
    public static int Family => _family;
#endif

    /// <summary>CPUID model, the second half of the pair that names the chip.</summary>
#if SANDBOX
    public static int Model =>
        HardwareSandbox.Active ? HardwareSandbox.Profile.Cpu.Model : _model;
#else
    public static int Model => _model;
#endif

    /// <summary>Parses a kernel processor Identifier string into CPUID Family and Model.</summary>
    internal static (int Family, int Model) ParseIdentifier(string? identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier)) return (0, 0);

        var match = Regex.Match(identifier, @"Family\s+(\d+)\s+Model\s+(\d+)");
        if (!match.Success) return (0, 0);

        return (
            int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
            int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture));
    }
}
