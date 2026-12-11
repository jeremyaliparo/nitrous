using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using System.Xml;
using Nitrous.Diagnostics;

namespace Nitrous.Managers;

public static class SystemInfoManager
{
    private static string? _cachedModel;

    private static readonly object BatteryPowerGate = new();
    private static bool _batteryPowerFailureLogged;
    private static string? _cachedBatteryPath;

    public sealed record BatteryPowerTelemetry(
        bool PowerOnline,
        bool Charging,
        bool Discharging,
        int ChargeRateMw,
        int DischargeRateMw,
        int VoltageMv);

    /// <summary>Wear of the pack: what it holds now against what it was built to hold.</summary>
    public sealed record BatteryHealthInfo(int DesignCapacityMwh, int FullChargeCapacityMwh, int? CycleCount)
    {
        public int Percent => DesignCapacityMwh <= 0
            ? 0
            : (int)Math.Round(100.0 * FullChargeCapacityMwh / DesignCapacityMwh);
    }

    /// <summary>
    /// Design capacity, current full-charge capacity and cycle count. Read-only, no Acer interface
    /// involved, so it works on every laptop. Null when the pack reports no design capacity, which
    /// would make a percentage meaningless.
    /// </summary>
    public static BatteryHealthInfo? GetBatteryHealth() =>
        ReadBatteryClassDriver() ?? ReadBatteryClasses() ?? ReadBatteryReport();

    /// <summary>
    /// Windows' battery class driver: <c>IOCTL_BATTERY_QUERY_INFORMATION</c> on the battery device
    /// returns the design and full-charge capacities and the cycle count, without spawning
    /// <c>powercfg</c> and without the WMI classes some battery drivers refuse to instantiate (the
    /// AN16S-61's <c>BatteryStaticData</c> answers "Invalid query"). Read-only, no administrator
    /// rights. OpenSense uses the same surface (§TGP notes).
    /// </summary>
    private static BatteryHealthInfo? ReadBatteryClassDriver()
    {
        var batteryClass = BatteryInterfaceGuid;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (CM_Get_Device_Interface_List_Size(out var length, ref batteryClass, null, 0) != 0 || length == 0)
                return null;

            var paths = new char[length];
            var result = CM_Get_Device_Interface_List(ref batteryClass, null, paths, length, 0);
            if (result == 0x1A) continue; // a battery arrived between the two calls: ask again
            if (result != 0) return null;

            foreach (var path in new string(paths).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                var handle = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
                if (handle == InvalidHandleValue) continue;

                try
                {
                    uint wait = 0, tag = 0;
                    if (!DeviceIoControl(handle, IoctlBatteryQueryTag, ref wait, sizeof(uint),
                            ref tag, sizeof(uint), out _, IntPtr.Zero) || tag == 0)
                        continue;

                    var query = new BatteryQueryInformation { BatteryTag = tag, InformationLevel = 0 };
                    var info = new BatteryInformation();
                    if (!DeviceIoControl(handle, IoctlBatteryQueryInformation, ref query,
                            (uint)Marshal.SizeOf<BatteryQueryInformation>(), ref info,
                            (uint)Marshal.SizeOf<BatteryInformation>(), out _, IntPtr.Zero))
                        continue;

                    // Relative units are not mWh: the report below is the reliable source for those.
                    if ((info.Capabilities & BatteryCapacityRelative) != 0) return null;
                    if (info.DesignedCapacity == 0 || info.FullChargedCapacity == 0) return null;

                    var cycles = info.CycleCount is > 0 and < uint.MaxValue ? (int)info.CycleCount : (int?)null;
                    Logger.Info($"System info: battery health from the battery class driver " +
                                $"({info.DesignedCapacity} / {info.FullChargedCapacity} mWh).");
                    return new BatteryHealthInfo(
                        (int)info.DesignedCapacity, (int)info.FullChargedCapacity, cycles);
                }
                finally
                {
                    CloseHandle(handle);
                }
            }

            return null;
        }

        return null;
    }

    /// <summary>
    /// The direct WMI classes, the fallback where the battery class driver does not answer. Some
    /// battery drivers fail to instantiate BatteryStaticData even though the class is listed (the
    /// AN16S-61 does), hence the report fallback below.
    /// </summary>
    private static BatteryHealthInfo? ReadBatteryClasses()
    {
        try
        {
            int design = 0;
            int? cycles = null;

            using (var searcher = new ManagementObjectSearcher(
                       @"root\wmi", "SELECT DesignedCapacity, CycleCount FROM BatteryStaticData"))
            {
                using var results = searcher.Get();
                foreach (ManagementBaseObject item in results)
                {
                    using (item)
                    {
                        design = Convert.ToInt32(item["DesignedCapacity"] ?? 0);
                        if (item["CycleCount"] is { } reported && Convert.ToInt32(reported) > 0)
                            cycles = Convert.ToInt32(reported);
                        break;
                    }
                }
            }

            var full = 0;
            using (var searcher = new ManagementObjectSearcher(
                       @"root\wmi", "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity"))
            {
                using var results = searcher.Get();
                foreach (ManagementBaseObject item in results)
                {
                    using (item)
                    {
                        full = Convert.ToInt32(item["FullChargedCapacity"] ?? 0);
                        break;
                    }
                }
            }

            return design > 0 && full > 0 ? new BatteryHealthInfo(design, full, cycles) : null;
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or FormatException
                                       or InvalidCastException)
        {
            Logger.Info($"System info: BatteryStaticData unavailable ({ex.Message}); using the battery report.");
            return null;
        }
    }

    /// <summary>
    /// <c>powercfg /batteryreport /xml</c> carries the same figures Windows shows, including the
    /// design capacity the class above cannot always provide. Written to a temp file, parsed, deleted.
    /// </summary>
    private static BatteryHealthInfo? ReadBatteryReport()
    {
        var path = Path.Combine(Path.GetTempPath(), $"nitrous-battery-{Guid.NewGuid():N}.xml");
        try
        {
            var start = new ProcessStartInfo("powercfg.exe", $"/batteryreport /xml /output \"{path}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var process = Process.Start(start);
            if (process is null) return null;

            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(5000))
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return null;
            }

            _ = stdout.GetAwaiter().GetResult();
            _ = stderr.GetAwaiter().GetResult();

            if (!File.Exists(path)) return null;

            var document = XDocument.Load(path);
            XNamespace ns = "http://schemas.microsoft.com/battery/2012";
            var battery = document.Descendants(ns + "Battery")
                .FirstOrDefault(b => (int?)b.Element(ns + "DesignCapacity") > 0);
            if (battery is null) return null;

            var design = (int?)battery.Element(ns + "DesignCapacity") ?? 0;
            var full = (int?)battery.Element(ns + "FullChargeCapacity") ?? 0;
            var cycles = (int?)battery.Element(ns + "CycleCount");
            if (design <= 0 || full <= 0) return null;

            return new BatteryHealthInfo(design, full, cycles is > 0 ? cycles : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            Logger.Warn("System info: the battery report could not be read.", ex);
            return null;
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public static string GetSystemModel()
    {
        if (_cachedModel != null) return _cachedModel;
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Model FROM Win32_ComputerSystem");
            using var collection = searcher.Get();
            foreach (ManagementBaseObject item in collection)
            {
                using (item)
                {
                    _cachedModel = item["Model"]?.ToString() ?? "Unknown System";
                    return _cachedModel;
                }
            }
        }
        catch { }
        return "Unknown System";
    }

    /// <summary>
    /// Reads the battery's measured charge/discharge rate. Uses the battery class driver IOCTL
    /// directly when available to avoid creating a WMI <c>ManagementObjectSearcher</c> every two
    /// seconds, falling back to <c>root\wmi</c> <c>BatteryStatus</c> otherwise.
    /// </summary>
    public static BatteryPowerTelemetry GetBatteryPowerTelemetry()
    {
        lock (BatteryPowerGate)
        {
            if (ReadBatteryPowerClassDriver() is { } ioctl)
            {
                _batteryPowerFailureLogged = false;
                return ioctl;
            }

            return ReadBatteryPowerWmi();
        }
    }

    internal static BatteryPowerTelemetry? ReadBatteryPowerClassDriver()
    {
        try
        {
            if (_cachedBatteryPath is { } cached && TryQueryBatteryStatus(cached, out var cachedTelemetry))
                return cachedTelemetry;

            _cachedBatteryPath = null;
            foreach (var path in EnumerateBatteryDevicePaths())
            {
                if (TryQueryBatteryStatus(path, out var telemetry))
                {
                    _cachedBatteryPath = path;
                    return telemetry;
                }
            }
        }
        catch
        {
            _cachedBatteryPath = null;
        }

        return null;
    }

    private static bool TryQueryBatteryStatus(string path, out BatteryPowerTelemetry telemetry)
    {
        telemetry = default!;
        var handle = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
        if (handle == InvalidHandleValue) return false;

        try
        {
            uint wait = 0, tag = 0;
            if (!DeviceIoControl(handle, IoctlBatteryQueryTag, ref wait, sizeof(uint),
                    ref tag, sizeof(uint), out _, IntPtr.Zero) || tag == 0)
            {
                return false;
            }

            var waitStatus = new BatteryWaitStatus { BatteryTag = tag };
            var status = new BatteryStatus();
            if (!DeviceIoControl(handle, IoctlBatteryQueryStatus, ref waitStatus,
                    (uint)Marshal.SizeOf<BatteryWaitStatus>(), ref status,
                    (uint)Marshal.SizeOf<BatteryStatus>(), out _, IntPtr.Zero))
            {
                return false;
            }

            var powerOnline = (status.PowerState & BatteryPowerOnline) != 0;
            var discharging = (status.PowerState & BatteryDischarging) != 0;
            var charging = (status.PowerState & BatteryCharging) != 0;
            var chargeRate = status.Rate > 0 && status.Rate != int.MinValue ? status.Rate : 0;
            var dischargeRate = status.Rate < 0 && status.Rate != int.MinValue ? -status.Rate : 0;
            var voltage = status.Voltage != uint.MaxValue ? (int)status.Voltage : 0;

            telemetry = new BatteryPowerTelemetry(
                powerOnline, charging, discharging, chargeRate, dischargeRate, voltage);
            return true;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static string[] EnumerateBatteryDevicePaths()
    {
        var batteryClass = BatteryInterfaceGuid;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (CM_Get_Device_Interface_List_Size(out var length, ref batteryClass, null, 0) != 0 || length == 0)
                return Array.Empty<string>();

            var paths = new char[length];
            var result = CM_Get_Device_Interface_List(ref batteryClass, null, paths, length, 0);
            if (result == 0x1A) continue;
            if (result != 0) return Array.Empty<string>();

            return new string(paths).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }

        return Array.Empty<string>();
    }

    internal static BatteryPowerTelemetry ReadBatteryPowerWmi()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\wmi",
                "SELECT PowerOnline, Charging, Discharging, ChargeRate, DischargeRate, Voltage " +
                "FROM BatteryStatus");
            using var collection = searcher.Get();

            foreach (ManagementBaseObject item in collection)
            {
                using (item)
                {
                    if (item is not ManagementObject instance) continue;

                    _batteryPowerFailureLogged = false;
                    return new BatteryPowerTelemetry(
                        ReadBool(instance, "PowerOnline"),
                        ReadBool(instance, "Charging"),
                        ReadBool(instance, "Discharging"),
                        ReadInt(instance, "ChargeRate"),
                        ReadInt(instance, "DischargeRate"),
                        ReadInt(instance, "Voltage"));
                }
            }

            return new BatteryPowerTelemetry(false, false, false, 0, 0, 0);
        }
        catch (Exception ex)
        {
            if (!_batteryPowerFailureLogged)
            {
                Logger.Warn("System info: battery power telemetry failed; will retry.", ex);
                _batteryPowerFailureLogged = true;
            }

            return new BatteryPowerTelemetry(false, false, false, 0, 0, 0);
        }
    }

    /// <summary>
    /// Read-only hardware snapshot for diagnostics. Serial numbers, UUIDs, and other unique
    /// identifiers are deliberately excluded so the bundle is safe to attach to an issue.
    /// </summary>
    public static Dictionary<string, object?> GetDiagnosticsSnapshot()
    {
        var result = GetHardwareSnapshot();
        var batteryPower = GetBatteryPowerTelemetry();
        result["batteryPower"] = new Dictionary<string, object?>
        {
            ["powerOnline"] = batteryPower.PowerOnline,
            ["charging"] = batteryPower.Charging,
            ["discharging"] = batteryPower.Discharging,
            ["chargeRateMw"] = batteryPower.ChargeRateMw,
            ["dischargeRateMw"] = batteryPower.DischargeRateMw,
            ["voltageMv"] = batteryPower.VoltageMv
        };
        result["os"] = GetOsSnapshot();
        return result;
    }

    private static bool ReadBool(ManagementBaseObject instance, string property) =>
        instance[property] is bool value && value;

    private static int ReadInt(ManagementBaseObject instance, string property)
    {
        try
        {
            return Convert.ToInt32(instance[property] ?? 0);
        }
        catch
        {
            return 0;
        }
    }

    private static Dictionary<string, object?> GetHardwareSnapshot()
    {
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

        result["computer"] = QueryOne(
            "SELECT Manufacturer, Model, SystemType, TotalPhysicalMemory, NumberOfLogicalProcessors, PCSystemType " +
            "FROM Win32_ComputerSystem",
            "Manufacturer", "Model", "SystemType", "TotalPhysicalMemory",
            "NumberOfLogicalProcessors", "PCSystemType");

        result["bios"] = QueryOne(
            "SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS",
            "Manufacturer", "SMBIOSBIOSVersion", "ReleaseDate");

        result["baseboard"] = QueryOne(
            "SELECT Manufacturer, Product, Version FROM Win32_BaseBoard",
            "Manufacturer", "Product", "Version");

        result["cpus"] = QueryMany(
            "SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, CurrentClockSpeed, " +
            "LoadPercentage, Status FROM Win32_Processor",
            8,
            "Name", "NumberOfCores", "NumberOfLogicalProcessors", "MaxClockSpeed",
            "CurrentClockSpeed", "LoadPercentage", "Status");

        result["memoryModules"] = QueryMany(
            "SELECT BankLabel, DeviceLocator, Capacity, Speed, Manufacturer, PartNumber, SMBIOSMemoryType " +
            "FROM Win32_PhysicalMemory",
            16,
            "BankLabel", "DeviceLocator", "Capacity", "Speed", "Manufacturer", "PartNumber", "SMBIOSMemoryType");

        result["gpus"] = QueryMany(
            "SELECT Name, DriverVersion, DriverDate, VideoProcessor, AdapterRAM, Status, " +
            "CurrentHorizontalResolution, CurrentVerticalResolution, CurrentRefreshRate " +
            "FROM Win32_VideoController",
            8,
            "Name", "DriverVersion", "DriverDate", "VideoProcessor", "AdapterRAM", "Status",
            "CurrentHorizontalResolution", "CurrentVerticalResolution", "CurrentRefreshRate");

        result["battery"] = QueryOne(
            "SELECT Name, EstimatedChargeRemaining, BatteryStatus, Chemistry, DesignVoltage " +
            "FROM Win32_Battery",
            "Name", "EstimatedChargeRemaining", "BatteryStatus", "Chemistry", "DesignVoltage");

        result["chassis"] = QueryOne(
            "SELECT ChassisTypes, Manufacturer, Version FROM Win32_SystemEnclosure",
            "ChassisTypes", "Manufacturer", "Version");

        result["storage"] = QueryMany(
            "SELECT Model, InterfaceType, MediaType, Size, Status FROM Win32_DiskDrive",
            8,
            "Model", "InterfaceType", "MediaType", "Size", "Status");

        result["devices"] = QueryMany(
            "SELECT Name, Status, ClassGuid FROM Win32_PnPEntity " +
            "WHERE Name LIKE '%Acer%' OR Name LIKE '%NVIDIA%'",
            50,
            "Name", "Status", "ClassGuid");

        return result;
    }

    private static Dictionary<string, object?> GetOsSnapshot()
    {
        return QueryOne(
            "SELECT Caption, Version, BuildNumber, OSArchitecture, LastBootUpTime, " +
            "TotalVisibleMemorySize, FreePhysicalMemory, Locale FROM Win32_OperatingSystem",
            "Caption", "Version", "BuildNumber", "OSArchitecture", "LastBootUpTime",
            "TotalVisibleMemorySize", "FreePhysicalMemory", "Locale");
    }

    private static Dictionary<string, object?> QueryOne(string wql, params string[] properties)
    {
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new ManagementObjectSearcher(wql);
            using var collection = searcher.Get();
            foreach (ManagementBaseObject item in collection)
            {
                using (item)
                {
                    foreach (var property in properties)
                    {
                        try { result[property] = Normalize(item[property]); }
                        catch { /* property missing on this WMI provider */ }
                    }
                }

                break;
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"System info: query failed ({wql}).", ex);
            result["Error"] = ex.Message;
        }

        return result;
    }

    private static List<Dictionary<string, object?>> QueryMany(
        string wql,
        int maxRows,
        params string[] properties)
    {
        var result = new List<Dictionary<string, object?>>();
        try
        {
            using var searcher = new ManagementObjectSearcher(wql);
            using var collection = searcher.Get();
            foreach (ManagementBaseObject item in collection)
            {
                if (result.Count >= maxRows) break;

                using (item)
                {
                    var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    foreach (var property in properties)
                    {
                        try { row[property] = Normalize(item[property]); }
                        catch { /* property missing on this WMI provider */ }
                    }

                    result.Add(row);
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"System info: query failed ({wql}).", ex);
            result.Add(new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["Error"] = ex.Message
            });
        }

        return result;
    }

    private static object? Normalize(object? value)
    {
        return value switch
        {
            null => null,
            DateTime dateTime => dateTime.ToString("O"),
            Array array => array.Cast<object?>().Select(Normalize).ToArray(),
            string or bool or byte or sbyte or short or ushort or int or uint or long or ulong
                or float or double or decimal => value,
            _ => value.ToString()
        };
    }

    // --- battery class driver -------------------------------------------------------------

    private const uint IoctlBatteryQueryTag = 0x294040;
    private const uint IoctlBatteryQueryInformation = 0x294044;
    private const uint IoctlBatteryQueryStatus = 0x29404C;
    private const uint BatteryCapacityRelative = 0x40000000;
    private const uint BatteryPowerOnline = 0x1;
    private const uint BatteryDischarging = 0x2;
    private const uint BatteryCharging = 0x4;

    private static readonly Guid BatteryInterfaceGuid = new("72631E54-78A4-11D0-BCF7-00AA00B7B32A");
    private static readonly IntPtr InvalidHandleValue = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct BatteryQueryInformation
    {
        public uint BatteryTag;
        public uint InformationLevel;
        public int AtRate;
    }

    [StructLayout(LayoutKind.Explicit, Size = 36)]
    private struct BatteryInformation
    {
        [FieldOffset(0)] public uint Capabilities;
        [FieldOffset(12)] public uint DesignedCapacity;
        [FieldOffset(16)] public uint FullChargedCapacity;
        [FieldOffset(32)] public uint CycleCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BatteryWaitStatus
    {
        public uint BatteryTag;
        public uint Timeout;
        public uint PowerState;
        public uint LowCapacity;
        public uint HighCapacity;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BatteryStatus
    {
        public uint PowerState;
        public uint Capacity;
        public uint Voltage;
        public int Rate;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_List_Size(
        out uint length, ref Guid interfaceClass, string? deviceId, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_List(
        ref Guid interfaceClass, string? deviceId, [Out] char[] buffer, uint bufferLength, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFile(
        string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
        uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        IntPtr device, uint ioControlCode, ref uint input, uint inputSize,
        ref uint output, uint outputSize, out uint returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        IntPtr device, uint ioControlCode, ref BatteryQueryInformation input, uint inputSize,
        ref BatteryInformation output, uint outputSize, out uint returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        IntPtr device, uint ioControlCode, ref BatteryWaitStatus input, uint inputSize,
        ref BatteryStatus output, uint outputSize, out uint returned, IntPtr overlapped);
}
