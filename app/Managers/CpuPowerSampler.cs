using System.Diagnostics;

namespace Nitrous.Managers;

/// <summary>
/// Read-only CPU package power sampler over the RAPL energy MSRs.
///
/// Intel exposes the unit in MSR 0x606 (energy exponent in bits 8..12, unit = 2^-exp joules)
/// and a wrapping 32-bit energy counter in MSR 0x611. AMD family 0x17-0x1A exposes the same
/// layout in MSRs 0xC0010299 / 0xC001029B. Watts between two reads is
/// <c>deltaEnergy * unitJoules / dtSeconds</c>; only the low 32 bits of the energy MSR count.
///
/// The unit MSR is read once and cached. A failed unit read latches the sampler unavailable
/// (so a missing module does not retry and log every tick) unless PawnIO is installed, in which
/// case it retries with backoff after a transient driver/sleep failure; a failed energy read is
/// transient and leaves the baseline untouched. No MSR writes, no SMU mailboxes.
/// </summary>
internal sealed class CpuPowerSampler
{
    internal readonly record struct Registers(uint Unit, uint Energy);

    private readonly Func<uint, ulong?> _readMsr;
    private readonly Func<long> _timestamp;
    private readonly long _frequency;
    private readonly Registers? _registers;
    private readonly Func<bool> _pawnIoInstalled;

    private double? _energyUnitJoules;
    private bool _unavailable;
    private int _unitFailures;
    private long _nextUnitRetryTimestamp;
    private bool _hasBaseline;
    private uint _lastCounter;
    private long _lastTimestamp;

    public CpuPowerSampler()
        : this(PawnIo.ReadMsr, Stopwatch.GetTimestamp, Stopwatch.Frequency,
            RegistersFor(CpuVendor.Kind, CpuVendor.Family))
    {
    }

    internal CpuPowerSampler(
        Func<uint, ulong?> readMsr,
        Func<long> timestamp,
        long frequency,
        Registers? registers,
        Func<bool>? pawnIoInstalled = null)
    {
        ArgumentNullException.ThrowIfNull(readMsr);
        ArgumentNullException.ThrowIfNull(timestamp);
        if (frequency <= 0)
            throw new ArgumentOutOfRangeException(nameof(frequency), "Frequency must be positive.");

        _readMsr = readMsr;
        _timestamp = timestamp;
        _frequency = frequency;
        _registers = registers;
        _pawnIoInstalled = pawnIoInstalled ?? (() => PawnIo.IsInstalled);
    }

    internal static Registers? RegistersFor(CpuVendorKind vendor, int family) => vendor switch
    {
        CpuVendorKind.Intel => new Registers(0x606, 0x611),
        CpuVendorKind.Amd when family is >= 23 and <= 26 => new Registers(0xC0010299, 0xC001029B),
        _ => null
    };

    /// <summary>Energy unit in joules: 2^-exp where exp is bits 8..12 of the unit MSR.</summary>
    internal static double EnergyUnitJoules(ulong unitMsr)
    {
        var exponent = (int)((unitMsr >> 8) & 0x1F);
        return 1.0 / (1L << exponent);
    }

    public bool TrySample(out double watts)
    {
        watts = 0;
        if (_registers is not { } registers || _unavailable) return false;

        if (_energyUnitJoules is null)
        {
            var probeTimestamp = _timestamp();
            if (probeTimestamp < _nextUnitRetryTimestamp) return false;

            var unit = _readMsr(registers.Unit);
            if (unit is null)
            {
                if (_pawnIoInstalled())
                {
                    // Driver may be stopped across sleep; retry with capped backoff, not every tick.
                    _unitFailures++;
                    var backoffSeconds = Math.Min(60.0, 5.0 * (1 << Math.Min(_unitFailures - 1, 3)));
                    _nextUnitRetryTimestamp = probeTimestamp + (long)(backoffSeconds * _frequency);
                }
                else
                {
                    _unavailable = true;
                }
                return false;
            }

            _energyUnitJoules = EnergyUnitJoules(unit.Value);
            _unitFailures = 0;
            _nextUnitRetryTimestamp = 0;
        }

        var energy = _readMsr(registers.Energy);
        if (energy is null) return false; // transient: keep the existing baseline

        var counter = (uint)(energy.Value & 0xFFFFFFFF);
        var timestamp = _timestamp();

        if (!_hasBaseline)
        {
            _lastCounter = counter;
            _lastTimestamp = timestamp;
            _hasBaseline = true;
            return false;
        }

        var dtSeconds = (timestamp - _lastTimestamp) / (double)_frequency;
        var delta = unchecked(counter - _lastCounter);

        // Re-prime before the checks so a rejected sample starts from this read, not the old one.
        _lastCounter = counter;
        _lastTimestamp = timestamp;

        if (dtSeconds <= 0 || dtSeconds > 10.0) return false;

        var sampled = delta * _energyUnitJoules.Value / dtSeconds;
        if (!double.IsFinite(sampled) || sampled < 0 || sampled > 2000) return false;

        watts = sampled;
        return true;
    }

    /// <summary>Clears baseline, cached unit and the unavailable latch so the next call re-primes/re-reads.</summary>
    public void Reset()
    {
        _hasBaseline = false;
        _lastCounter = 0;
        _lastTimestamp = 0;
        _energyUnitJoules = null;
        _unavailable = false;
        _unitFailures = 0;
        _nextUnitRetryTimestamp = 0;
    }
}
