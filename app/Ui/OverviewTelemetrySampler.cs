using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;

namespace Nitrous.Ui;

internal readonly record struct OverviewTelemetrySnapshot(
    int? MemoryPercent,
    string MemoryText,
    int? BatteryPercent,
    string BatteryPercentText,
    string BatteryStateText,
    int? DiskPercent,
    string? DiskText,
    string? NetworkText,
    string? ProcessesText,
    double SampleMilliseconds,
    long AllocatedBytes,
    IPAddress? GatewayAddress);

/// <summary>
/// Synchronous Overview sampling that is called from the dashboard's existing telemetry loop.
/// This class creates no polling loop or worker. The optional gateway ping is a single asynchronous
/// operation started by that same loop and never blocks its hardware refresh tick.
/// </summary>
internal sealed class OverviewTelemetrySampler
{
    private NetworkCounters? _previousNetwork;
    private long _previousNetworkAt;
    private Task<int?>? _pingTask;
    private IPAddress? _gatewayAddress;
    public double LastPingStartMilliseconds { get; private set; }
    public long LastPingStartAllocatedBytes { get; private set; }

    internal static bool TraceEnabled { get; } =
        string.Equals(Environment.GetEnvironmentVariable("NITROUS_TRACE"), "1", StringComparison.Ordinal);

    public OverviewTelemetrySnapshot Sample(bool sampleDisk, bool sampleNetwork, bool sampleProcesses, bool readGateway)
    {
        var trace = TraceEnabled;
        var start = trace ? Stopwatch.GetTimestamp() : 0;
        var allocatedAtStart = trace ? GC.GetAllocatedBytesForCurrentThread() : 0;

        var memory = ReadMemory();
        var battery = ReadBattery();
        int? diskPercent = null;
        string? diskText = null;
        string? networkText = null;
        string? processesText = null;

        if (sampleDisk)
            (diskPercent, diskText) = ReadSystemDisk();

        if (sampleNetwork)
            networkText = ReadNetwork();
        else if (readGateway)
            _gatewayAddress = ReadGatewayAddress();

        if (sampleProcesses)
            processesText = ReadTopProcesses();

        var elapsedMs = trace ? Stopwatch.GetElapsedTime(start).TotalMilliseconds : 0;
        var allocatedBytes = trace ? GC.GetAllocatedBytesForCurrentThread() - allocatedAtStart : 0;

        return new OverviewTelemetrySnapshot(
            memory.Percent,
            memory.Text,
            battery.Percent,
            battery.Percent is { } percent ? $"{percent}%" : "--%",
            battery.State,
            diskPercent,
            diskText,
            networkText,
            processesText,
            elapsedMs,
            allocatedBytes,
            _gatewayAddress);
    }

    public void StartGatewayPing(CancellationToken token)
    {
        LastPingStartMilliseconds = 0;
        LastPingStartAllocatedBytes = 0;
        if (_pingTask is { IsCompleted: false } || _gatewayAddress is null) return;

        var trace = TraceEnabled;
        var start = trace ? Stopwatch.GetTimestamp() : 0;
        var allocatedAtStart = trace ? GC.GetAllocatedBytesForCurrentThread() : 0;
        _pingTask = PingGatewayAsync(_gatewayAddress, token);
        if (!trace) return;

        LastPingStartMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        LastPingStartAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedAtStart;
    }

    public bool TryTakePingResult(out string result)
    {
        if (_pingTask is not { IsCompleted: true } completed)
        {
            result = string.Empty;
            return false;
        }

        _pingTask = null;
        try
        {
            result = completed.GetAwaiter().GetResult() is { } milliseconds
                ? $"{milliseconds} ms"
                : "No reply";
        }
        catch
        {
            result = "No reply";
        }

        return true;
    }

    public void ResetNetworkBaseline()
    {
        _previousNetwork = null;
        _previousNetworkAt = 0;
    }

    private string? ReadNetwork()
    {
        try
        {
            long received = 0;
            long sent = 0;
            IPAddress? gateway = null;

            foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (network.OperationalStatus != OperationalStatus.Up ||
                    network.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;

                try
                {
                    var stats = network.GetIPStatistics();
                    received += stats.BytesReceived;
                    sent += stats.BytesSent;
                    gateway ??= network.GetIPProperties().GatewayAddresses
                        .Select(address => address.Address)
                        .FirstOrDefault(address => address is not null && !IPAddress.IsLoopback(address));
                }
                catch
                {
                    // One disconnected or virtual interface must not suppress the other adapters.
                }
            }

            _gatewayAddress = gateway;
            var now = Stopwatch.GetTimestamp();
            string? text = null;
            if (_previousNetwork is { } previous && _previousNetworkAt != 0)
            {
                var seconds = Stopwatch.GetElapsedTime(_previousNetworkAt, now).TotalSeconds;
                if (seconds > 0)
                {
                    var down = Math.Max(0, received - previous.Received) / seconds;
                    var up = Math.Max(0, sent - previous.Sent) / seconds;
                    text = $"↓ {FormatRate(down)}   ↑ {FormatRate(up)}";
                }
            }

            _previousNetwork = new NetworkCounters(received, sent);
            _previousNetworkAt = now;
            return text;
        }
        catch
        {
            return "Network unavailable";
        }
    }

    private IPAddress? ReadGatewayAddress()
    {
        try
        {
            foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (network.OperationalStatus != OperationalStatus.Up ||
                    network.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;

                try
                {
                    var gateway = network.GetIPProperties().GatewayAddresses
                        .Select(address => address.Address)
                        .FirstOrDefault(address => address is not null && !IPAddress.IsLoopback(address));
                    if (gateway != null) return gateway;
                }
                catch
                {
                    // Continue through available adapters.
                }
            }
        }
        catch { }

        return null;
    }

    private static async Task<int?> PingGatewayAsync(IPAddress gateway, CancellationToken token)
    {
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(gateway, 750).WaitAsync(token).ConfigureAwait(false);
            return reply.Status == IPStatus.Success ? (int)Math.Clamp(reply.RoundtripTime, 0, int.MaxValue) : null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch
        {
            return null;
        }
    }

    private static (int? Percent, string Text) ReadMemory()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status) || status.TotalPhysical == 0)
            return (null, "Memory unavailable");

        var used = status.TotalPhysical - Math.Min(status.TotalPhysical, status.AvailablePhysical);
        var percent = (int)Math.Clamp(Math.Round(100.0 * used / status.TotalPhysical), 0, 100);
        return (percent, $"{FormatBytes(used)} / {FormatBytes(status.TotalPhysical)}");
    }

    private static (int? Percent, string PercentText, string State) ReadBattery()
    {
        if (!GetSystemPowerStatus(out var status)) return (null, "--%", "Battery status unavailable");

        var state = status.AcLineStatus switch
        {
            1 => "Plugged in",
            0 => "On battery",
            _ => "Power source unknown"
        };

        if (status.BatteryFlag == 128)
            return (null, "--%", "No battery detected");

        var percent = status.BatteryLifePercent <= 100 ? status.BatteryLifePercent : (byte?)null;
        return (percent, percent is { } value ? $"{value}%" : "--%", state);
    }

    private static (int? Percent, string? Text) ReadSystemDisk()
    {
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory);
            if (string.IsNullOrEmpty(root)) return (null, null);

            var drive = new DriveInfo(root);
            if (!drive.IsReady || drive.TotalSize <= 0) return (null, null);

            var used = Math.Max(0, drive.TotalSize - drive.AvailableFreeSpace);
            var percent = (int)Math.Clamp(Math.Round(100.0 * used / drive.TotalSize), 0, 100);
            return (percent, $"{FormatBytes(used)} / {FormatBytes(drive.TotalSize)} · {root.TrimEnd('\\')}");
        }
        catch
        {
            return (null, "System drive unavailable");
        }
    }

    private static string? ReadTopProcesses()
    {
        try
        {
            var top = new List<(string Name, long Bytes)>(5);
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    if (process.Id == Environment.ProcessId) continue;
                    try
                    {
                        var bytes = process.WorkingSet64;
                        var name = process.ProcessName;
                        var index = top.FindIndex(item => bytes > item.Bytes);
                        if (index < 0)
                        {
                            if (top.Count < 5) top.Add((name, bytes));
                        }
                        else
                        {
                            top.Insert(index, (name, bytes));
                            if (top.Count > 5) top.RemoveAt(5);
                        }
                    }
                    catch
                    {
                        // Processes can exit or deny access while the list is read.
                    }
                }
            }

            if (top.Count == 0) return "No process data";
            var result = new StringBuilder();
            foreach (var item in top)
            {
                if (result.Length > 0) result.AppendLine();
                result.Append(item.Name).Append("  ").Append(FormatBytes(item.Bytes));
            }
            return result.ToString();
        }
        catch
        {
            return "Process data unavailable";
        }
    }

    private static string FormatRate(double bytesPerSecond) => bytesPerSecond >= 1_000_000
        ? $"{bytesPerSecond / 1_000_000:0.0} MB/s"
        : $"{bytesPerSecond / 1_000:0} KB/s";

    private static string FormatBytes(long bytes) =>
        $"{bytes / 1_073_741_824.0:0.0} GB";

    private static string FormatBytes(ulong bytes) =>
        $"{bytes / 1_073_741_824.0:0.0} GB";

    private readonly record struct NetworkCounters(long Received, long Sent);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
}
