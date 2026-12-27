using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Nitrous.Diagnostics;

namespace Nitrous.Managers;

/// <summary>
/// Access to Intel registers and the AMD SMU through PawnIO's signed driver
/// (<see href="https://pawnio.eu"/> by namazso).
///
/// Nitrous talks to the driver only through its device IOCTL interface, which PawnIO's licence
/// exception explicitly allows for independent programs; it never links PawnIO code. The modules it
/// loads - IntelMSR, IntelMCHBAR, RyzenSMU, and AMDFamily17 from PawnIO.Modules - are LGPL-2.1 and shipped
/// unmodified, with their licence in <c>assets/pawnio/COPYING</c>.
///
/// One device handle holds one loaded module, so each module gets its own handle and they are opened
/// only when something actually reads or writes through them.
/// </summary>
internal static class PawnIo
{
    private const uint DeviceType = 41394;
    private const uint IoctlLoadBinary = (DeviceType << 16) | (0x821 << 2);
    private const uint IoctlExecute = (DeviceType << 16) | (0x841 << 2);

    /// <summary>PawnIO takes the function name as a zero-padded 32-byte field before the arguments.</summary>
    private const int FunctionNameLength = 32;

    private const string DevicePath = @"\Device\PawnIO";

    private static readonly object Gate = new();
    private static readonly Channel Msr = new("Nitrous.assets.pawnio.IntelMSR.bin", "IntelMSR");
    private static readonly Channel AmdMsr = new("Nitrous.assets.pawnio.AMDFamily17.bin", "AMDFamily17");
    private static readonly Channel Mchbar = new("Nitrous.assets.pawnio.IntelMCHBAR.bin", "IntelMCHBAR");
    private static readonly Channel RyzenSmu = new("Nitrous.assets.pawnio.RyzenSMU.bin", "RyzenSMU");

    private static bool? _installed;

    /// <summary>Whether this is an Intel package (MSR 0x610 / MCHBAR 0x59A0).</summary>
    public static bool HasIntelCpu => CpuVendor.Kind == CpuVendorKind.Intel;

    /// <summary>Whether this is an AMD package.</summary>
    public static bool HasAmdCpu => CpuVendor.Kind == CpuVendorKind.Amd;

    /// <summary>Whether this CPU has a supported power-limit route (Intel MSR or mapped AMD SMU).</summary>
#if SANDBOX
    public static bool HasSupportedCpu => HardwareSandbox.Active
        ? HardwareSandbox.Laptop.CpuSupported
        : HasIntelCpu || AmdSmuPowerLimit.IsChipSupported;
#else
    public static bool HasSupportedCpu => HasIntelCpu || AmdSmuPowerLimit.IsChipSupported;
#endif

    /// <summary>Whether the PawnIO service is registered. Says nothing about whether it answers.</summary>
    public static bool IsInstalled
    {
        get
        {
            #if SANDBOX
            if (HardwareSandbox.Active) return false;
            #endif
            if (_installed is { } known) return known;

            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Services\PawnIO");
                _installed = key is not null;
            }
            catch
            {
                _installed = false;
            }

            return _installed.Value;
        }
    }

    /// <summary>
    /// Whether the driver answers, not merely whether it is registered. An uninstalled or stopped
    /// PawnIO leaves its service key behind, so an open is the only honest check.
    /// </summary>
    public static bool Answers
    {
        get
        {
            #if SANDBOX
            if (HardwareSandbox.Active) return false;
            #endif
            lock (Gate)
            {
                if (!IsInstalled) return false;
                if (HasIntelCpu) return Msr.EnsureOpen();
                if (AmdSmuPowerLimit.IsChipSupported) return RyzenSmu.EnsureOpen();
                return false;
            }
        }
    }

    /// <summary>
    /// Reads an MSR through the vendor's module (IntelMSR on Intel, AMDFamily17 on AMD);
    /// both expose the same <c>ioctl_read_msr</c> function. Null when PawnIO is not installed
    /// or the vendor is unknown.
    /// </summary>
    public static ulong? ReadMsr(uint register)
    {
        var channel = CpuVendor.Kind switch
        {
            CpuVendorKind.Intel => Msr,
            CpuVendorKind.Amd => AmdMsr,
            _ => null
        };
        return channel is null ? null : Execute(channel, "ioctl_read_msr", 1, register);
    }

    /// <summary>Writes an MSR. Only <see cref="CpuPowerCap"/> calls this.</summary>
    public static bool WriteMsr(uint register, ulong value) =>
        HasIntelCpu && Execute(Msr, "ioctl_write_msr", 0, register, value) is not null;

    /// <summary>A 64-bit MCHBAR word, such as the firmware's copy of the power limit at 0x59A0.</summary>
    public static ulong? ReadMchbar(ulong offset) =>
        HasIntelCpu ? Execute(Mchbar, "ioctl_read_qword", 1, offset) : null;

    /// <summary>Executes a RyzenSMU IOCTL that returns one or more 64-bit cells.</summary>
    public static ulong[]? ExecuteRyzenSmu(string function, int outputCells, params ulong[] arguments)
    {
        lock (Gate)
        {
            if (!IsInstalled || !HasAmdCpu) return null;
            // RyzenSMU stores the resolved PM table address per open handle. An SMU-level error
            // (e.g. error 1359 on the first ioctl_update_pm_table after boot) must not close the
            // handle and discard that state; only transport/handle failures close it.
            return ExecuteCells(RyzenSmu, function, outputCells, closeOnAllErrors: false, arguments);
        }
    }

    /// <summary>Executes a RyzenSMU IOCTL that takes no output buffer (outputCells == 0).</summary>
    public static bool ExecuteRyzenSmuVoid(string function, params ulong[] arguments) =>
        ExecuteRyzenSmu(function, 0, arguments) is not null;

    /// <summary>Drops the RyzenSMU handle so the next call opens a fresh one (e.g. after resume).</summary>
    public static void CloseRyzenSmu()
    {
        lock (Gate)
            RyzenSmu.Close();
    }

    /// <summary>Closes all open PawnIO module handles cleanly.</summary>
    public static void CloseAll()
    {
        lock (Gate)
        {
            Msr.Close();
            AmdMsr.Close();
            Mchbar.Close();
            RyzenSmu.Close();
        }
    }

    private static ulong? Execute(Channel channel, string function, int outputCells, params ulong[] arguments)
    {
        #if SANDBOX
        if (HardwareSandbox.Active) return null;
        #endif
        lock (Gate)
        {
            // Vendor gating lives in the callers (ReadMsr picks the channel; WriteMsr/ReadMchbar are Intel-only).
            if (!IsInstalled) return null;
            var cells = ExecuteCells(channel, function, outputCells, closeOnAllErrors: true, arguments);
            if (cells is null) return null;
            return outputCells == 0 ? 0 : cells.Length > 0 ? cells[0] : null;
        }
    }

    private static ulong[]? ExecuteCells(
        Channel channel,
        string function,
        int outputCells,
        bool closeOnAllErrors,
        params ulong[] arguments)
    {
        #if SANDBOX
        if (HardwareSandbox.Active) return null;
        #endif
        if (!channel.EnsureOpen()) return null;

        var input = new byte[FunctionNameLength + sizeof(ulong) * arguments.Length];
        Encoding.ASCII.GetBytes(function).CopyTo(input, 0);
        for (var i = 0; i < arguments.Length; i++)
            BitConverter.GetBytes(arguments[i]).CopyTo(input, FunctionNameLength + sizeof(ulong) * i);

        // PawnIO checks both buffer sizes exactly, so a 0-out handler must receive null/0.
        var output = outputCells > 0 ? new byte[sizeof(ulong) * outputCells] : null;
        if (!DeviceIoControl(channel.Device!, IoctlExecute, input, input.Length,
                output, output?.Length ?? 0, out var written, IntPtr.Zero))
        {
            // A stopped or restarted driver leaves this handle stale. Drop it on transport errors
            // (or all errors for stateless Intel modules) so the next call opens a fresh handle.
            var error = Marshal.GetLastWin32Error();
            if (closeOnAllErrors || IsTransportError(error))
                channel.Close();
            Logger.Warn($"PawnIO: {function} failed (error {error}).");
            return null;
        }

        if (outputCells == 0) return [];
        if (output is null || written < sizeof(ulong)) return [];

        var cellCount = Math.Min(outputCells, written / sizeof(ulong));
        var result = new ulong[cellCount];
        Buffer.BlockCopy(output, 0, result, 0, cellCount * sizeof(ulong));
        return result;
    }

    private static bool IsTransportError(int win32Error) => win32Error is
        2 or    // ERROR_FILE_NOT_FOUND
        6 or    // ERROR_INVALID_HANDLE
        31 or   // ERROR_GEN_FAILURE
        1167;   // ERROR_DEVICE_NOT_CONNECTED

    /// <summary>
    /// Opens <c>\Device\PawnIO</c> the way PawnIOLib does, through NtOpenFile. The Win32
    /// <c>\\?\GLOBALROOT</c> form also works against a healthy install; NtOpenFile is used because it
    /// does not depend on the driver registering a DOS name.
    /// </summary>
    private static SafeFileHandle? OpenDevice()
    {
        var name = Native.InitUnicode(DevicePath);
        try
        {
            var attributes = new Native.OBJECT_ATTRIBUTES
            {
                Length = Marshal.SizeOf<Native.OBJECT_ATTRIBUTES>(),
                ObjectName = name
            };

            // GENERIC_READ | GENERIC_WRITE, share read/write/delete - PawnIOLib's own call.
            const uint access = 0xC0000000;
            const uint share = 0x7;
            var status = Native.NtOpenFile(out var rawHandle, access, ref attributes, out _, share, 0);
            if (status < 0 || rawHandle == IntPtr.Zero)
            {
                Logger.Info($"PawnIO: NtOpenFile returned 0x{status:X8}.");
                return null;
            }

            return new SafeFileHandle(rawHandle, ownsHandle: true);
        }
        finally
        {
            Native.FreeUnicode(name);
        }
    }

    private static bool LoadModule(SafeFileHandle device, string resource, string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource);
        if (stream is null)
        {
            Logger.Warn($"PawnIO: the {resource} resource is missing from the build.");
            return false;
        }

        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var blob = buffer.ToArray();

        if (!DeviceIoControl(device, IoctlLoadBinary, blob, blob.Length, null, 0, out _, IntPtr.Zero))
        {
            Logger.Warn($"PawnIO: the {name} module would not load (error {Marshal.GetLastWin32Error()}). " +
                        "The driver must be running and the module must support this CPU.");
            return false;
        }

        return true;
    }

    /// <summary>One module on one device handle, opened the first time something reads through it.</summary>
    private sealed class Channel(string resource, string name)
    {
        public SafeFileHandle? Device { get; private set; }

        public bool EnsureOpen()
        {
            if (Device is not null) return true;

            var handle = OpenDevice();
            if (handle is null) return false;

            if (!LoadModule(handle, resource, name))
            {
                handle.Dispose();
                return false;
            }

            Device = handle;
            Logger.Info($"PawnIO: {name} module loaded.");
            return true;
        }

        public void Close()
        {
            Device?.Dispose();
            Device = null;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code,
        byte[]? input, int inputSize, byte[]? output, int outputSize, out int written, IntPtr overlapped);

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct UNICODE_STRING
        {
            public ushort Length;
            public ushort MaximumLength;
            public IntPtr Buffer;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct OBJECT_ATTRIBUTES
        {
            public int Length;
            public IntPtr RootDirectory;
            public IntPtr ObjectName;
            public uint Attributes;
            public IntPtr SecurityDescriptor;
            public IntPtr SecurityQualityOfService;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct IO_STATUS_BLOCK
        {
            public IntPtr Status;
            public IntPtr Information;
        }

        [DllImport("ntdll.dll")]
        public static extern int NtOpenFile(out IntPtr handle, uint access, ref OBJECT_ATTRIBUTES attributes,
            out IO_STATUS_BLOCK status, uint share, uint options);

        public static IntPtr InitUnicode(string text)
        {
            var bytes = Encoding.Unicode.GetBytes(text);
            var buffer = Marshal.AllocHGlobal(bytes.Length + sizeof(char));
            Marshal.Copy(bytes, 0, buffer, bytes.Length);
            Marshal.WriteInt16(buffer, bytes.Length, 0);

            var header = Marshal.AllocHGlobal(Marshal.SizeOf<UNICODE_STRING>());
            Marshal.StructureToPtr(new UNICODE_STRING
            {
                Length = (ushort)bytes.Length,
                MaximumLength = (ushort)(bytes.Length + sizeof(char)),
                Buffer = buffer
            }, header, false);

            return header;
        }

        public static void FreeUnicode(IntPtr header)
        {
            if (header == IntPtr.Zero) return;

            var value = Marshal.PtrToStructure<UNICODE_STRING>(header);
            Marshal.FreeHGlobal(value.Buffer);
            Marshal.FreeHGlobal(header);
        }
    }
}
