using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Nitrous.Managers;

/// <summary>
/// The processor's effective clock as Windows reports it: the package's APERF/MPERF performance
/// ratio (PDH) times the nominal MHz from the CPU's registry key.
///
/// Verified on the dev Ryzen AI 7 350, where CallNtPowerInformation reports a flat 2000 MHz and the
/// PDH counter moves with load (135-188 % across idle and all-core). Intel reports the same counter.
/// This is a speed, not a power reading: package power would need a vendor driver and is not read.
/// Each owner holds its own instance so one consumer closing its query cannot break another's.
/// </summary>
internal sealed class CpuClock : IDisposable
{
    private const string CounterPath = @"\Processor Information(_Total)\% Processor Performance";
    private const uint PdhFmtDouble = 0x00000200;
    private const uint PdhFmtNoCap100 = 0x00008000;

    private readonly object _gate = new();
    private IntPtr _query;
    private IntPtr _counter;
    private int _nominalMhz;
    private bool _unavailable;
    private bool _disposed;

    /// <summary>False once Windows has shown no counter or no nominal clock; unchanged until then.</summary>
    public bool Supported
    {
        get { lock (_gate) return !_disposed && !_unavailable && NominalMhz() > 0; }
    }

    /// <summary>
    /// One collect, then the formatted ratio. The first call after the query opens only records the
    /// baseline and returns false; the caller polls again on its next tick.
    /// </summary>
    public bool TryRead(out double megahertz)
    {
        megahertz = 0;

        lock (_gate)
        {
            if (_disposed || _unavailable) return false;

            var nominal = NominalMhz();
            if (nominal <= 0)
            {
                _unavailable = true;
                return false;
            }

            if (_query == IntPtr.Zero)
            {
                if (PdhOpenQueryW(null, IntPtr.Zero, out var query) != 0)
                {
                    _unavailable = true;
                    return false;
                }

                if (PdhAddEnglishCounterW(query, CounterPath, IntPtr.Zero, out var counter) != 0)
                {
                    PdhCloseQuery(query);
                    _unavailable = true;
                    return false;
                }

                _query = query;
                _counter = counter;
            }

            if (PdhCollectQueryData(_query) != 0) return false;
            if (PdhGetFormattedCounterValue(_counter, PdhFmtDouble | PdhFmtNoCap100, out _, out var value) != 0)
                return false;
            if (value.Status != 0 || !double.IsFinite(value.Value) || value.Value <= 0) return false;

            var mhz = nominal * value.Value / 100.0;
            if (mhz is < 1 or > 20000) return false;

            megahertz = mhz;
            return true;
        }
    }

    public void Close()
    {
        lock (_gate)
        {
            if (_query == IntPtr.Zero) return;
            PdhCloseQuery(_query);
            _query = IntPtr.Zero;
            _counter = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            if (_query == IntPtr.Zero) return;
            PdhCloseQuery(_query);
            _query = IntPtr.Zero;
            _counter = IntPtr.Zero;
        }
    }

    private int NominalMhz()
    {
        if (_nominalMhz != 0) return _nominalMhz;

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            if (key?.GetValue("~MHz") is int mhz) _nominalMhz = mhz;
        }
        catch
        {
            // The clock is optional; the page says so rather than inventing a number.
        }

        return _nominalMhz;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhValue
    {
        public uint Status;
        public double Value;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(
        IntPtr query, string counterPath, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(
        IntPtr counter, uint format, out uint type, out PdhValue value);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);
}
