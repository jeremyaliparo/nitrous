using System;
using System.Diagnostics;

namespace Nitrous.Ui.Charts;

/// <summary>
/// Port of Argus's four chart animation cadences (<c>motion.rs:Mode</c>).
/// </summary>
public enum ChartMotionMode
{
    /// <summary>Follows display refresh rate while visible and active.</summary>
    Smooth,

    /// <summary>Caps to ~60 Hz while active; skips intermediate vblanks on high-Hz panels.</summary>
    Balanced,

    /// <summary>Wakes only when the curve advances by one whole physical device pixel.</summary>
    PowerSaving,

    /// <summary>Updates only when a new sample arrives (also used under Reduce Motion / capture).</summary>
    Off
}

/// <summary>
/// Port of Argus's lag-buffered wall-clock scroll controller (<c>motion.rs:Clock</c> +
/// <c>resources/motion.json</c>).
///
/// The displayed right edge trails real time by <c>2 * interval + 250 ms</c> in steady state so
/// that the newest visible segment's right cubic tangent is finalized before it enters the plot
/// edge, and a late poll never detaches the tip from the right border. On a fresh cold history with
/// fewer than ~2 intervals recorded yet, the lag ramps up monotonically at 0.5x wall speed so the
/// curve appears immediately and never steps backward.
/// </summary>
public sealed class ChartMotionClock
{
    /// <summary>Argus <c>resources/motion.json</c> defaults.</summary>
    public const double DefaultLagIntervals = 2.0;
    public const double DefaultLagSlackMs = 250.0;
    public const double BalancedTargetHz = 60.0;

    private double _sourceWallMs;
    private long _anchorTicks;
    private double _latestSampleMs;
    private double _streamOriginMs;
    private double _intervalMs = 2000.0;
    private double? _pausedEndMs;
    private double _lastReturnedEndMs = double.NaN;

    public ChartMotionMode Mode { get; set; } = ChartMotionMode.Balanced;
    public double LagIntervals { get; set; } = DefaultLagIntervals;
    public double LagSlackMs { get; set; } = DefaultLagSlackMs;

    public double LatestSampleMs => _latestSampleMs;
    public double IntervalMs => _intervalMs;
    public bool IsPaused => _pausedEndMs.HasValue;

    public ChartMotionClock(ChartMotionMode mode = ChartMotionMode.Balanced)
    {
        Mode = mode;
        _anchorTicks = Stopwatch.GetTimestamp();
    }

    public double FullLagMs => (_intervalMs * LagIntervals) + LagSlackMs;

    /// <summary>
    /// Anchors the scroll clock to a newly received sample batch. Rebase cleanly if wall time moved
    /// backwards (clock jump) or history was cleared.
    /// </summary>
    public void Accept(
        double latestSampleMs,
        double intervalMs,
        double oldestSampleMs,
        long nowTicks,
        double wallNowMs)
    {
        if (!double.IsFinite(latestSampleMs) || latestSampleMs <= 0.0)
            return;

        // Rebase on backwards clock jumps or cleared history.
        var hasOldest = double.IsFinite(oldestSampleMs) && oldestSampleMs >= 0.0 && oldestSampleMs <= latestSampleMs;
        if (_latestSampleMs <= 0.0 || latestSampleMs < _latestSampleMs - 5000.0)
        {
            _streamOriginMs = hasOldest ? oldestSampleMs : latestSampleMs;
            _lastReturnedEndMs = double.NaN;
        }
        else if (hasOldest && oldestSampleMs < _streamOriginMs)
        {
            _streamOriginMs = oldestSampleMs;
        }

        _sourceWallMs = wallNowMs;
        _anchorTicks = nowTicks;
        _latestSampleMs = latestSampleMs;
        _intervalMs = Math.Clamp(intervalMs, 250.0, 10_000.0);
    }

    /// <summary>Resets all state (e.g. after switching series or clearing history).</summary>
    public void Reset()
    {
        _sourceWallMs = 0.0;
        _anchorTicks = Stopwatch.GetTimestamp();
        _latestSampleMs = 0.0;
        _streamOriginMs = 0.0;
        _pausedEndMs = null;
        _lastReturnedEndMs = double.NaN;
    }

    public void SetPaused(bool paused, long nowTicks)
    {
        if (paused && !_pausedEndMs.HasValue)
            _pausedEndMs = EndMs(nowTicks);
        else if (!paused)
            _pausedEndMs = null;
    }

    /// <summary>
    /// Returns the displayed right-edge timestamp (ms) at <paramref name="nowTicks"/>.
    /// </summary>
    public double EndMs(long nowTicks)
    {
        if (_pausedEndMs is { } paused)
            return paused;

        if (_latestSampleMs <= 0.0)
            return 0.0;

        if (Mode == ChartMotionMode.Off)
            return _latestSampleMs;

        var elapsedMs = Math.Max(0.0, (nowTicks - _anchorTicks) * 1000.0 / Stopwatch.Frequency);
        var wallNowMs = _sourceWallMs + elapsedMs;
        var fullLag = FullLagMs;

        // Smooth cold-start buffer accrual: ramps lag from 0 to fullLag at 0.5x wall speed when
        // recording started recently (no tray backfill), so displayEnd advances monotonically at
        // 0.5x until the 2-interval cushion fills, then glides at 1.0x wall speed.
        var historyAgeMs = Math.Max(0.0, wallNowMs - _streamOriginMs);
        var effectiveLag = Math.Min(fullLag, historyAgeMs * 0.5);

        var candidate = Math.Min(wallNowMs, _latestSampleMs + effectiveLag) - effectiveLag;

        // Guard against tiny backward nudges from wall-clock jitter between samples.
        if (double.IsFinite(_lastReturnedEndMs) &&
            candidate < _lastReturnedEndMs &&
            _lastReturnedEndMs <= _latestSampleMs + 1.0)
        {
            candidate = _lastReturnedEndMs;
        }

        _lastReturnedEndMs = candidate;
        return candidate;
    }

    /// <summary>
    /// Pure (side-effect-free) preview of <see cref="EndMs"/> at <paramref name="nowTicks"/>,
    /// used by cadence calculations.
    /// </summary>
    public double PeekEndMs(long nowTicks)
    {
        if (_pausedEndMs is { } paused)
            return paused;

        if (_latestSampleMs <= 0.0)
            return 0.0;

        if (Mode == ChartMotionMode.Off)
            return _latestSampleMs;

        var elapsedMs = Math.Max(0.0, (nowTicks - _anchorTicks) * 1000.0 / Stopwatch.Frequency);
        var wallNowMs = _sourceWallMs + elapsedMs;
        var fullLag = FullLagMs;
        var historyAgeMs = Math.Max(0.0, wallNowMs - _streamOriginMs);
        var effectiveLag = Math.Min(fullLag, historyAgeMs * 0.5);
        var candidate = Math.Min(wallNowMs, _latestSampleMs + effectiveLag) - effectiveLag;

        if (double.IsFinite(_lastReturnedEndMs) &&
            candidate < _lastReturnedEndMs &&
            _lastReturnedEndMs <= _latestSampleMs + 1.0)
        {
            return _lastReturnedEndMs;
        }

        return candidate;
    }

    /// <summary>
    /// True while the clock still has buffered runway to glide toward <see cref="LatestSampleMs"/>.
    /// Automatically turns false when sampling stops, preventing idle CPU work.
    /// </summary>
    public bool IsMoving(long nowTicks) =>
        Mode != ChartMotionMode.Off
        && !_pausedEndMs.HasValue
        && _latestSampleMs > 0.0
        && PeekEndMs(nowTicks) < _latestSampleMs - 0.5;

    /// <summary>
    /// Quantizes <paramref name="endMs"/> to whole physical device pixels for
    /// <see cref="ChartMotionMode.PowerSaving"/> (Argus <c>plot_end</c>).
    /// </summary>
    public static double QuantizeToPixel(double endMs, double geometryStartMs, double spanMs, double physicalWidthPx)
    {
        var stepMs = spanMs / Math.Max(1.0, physicalWidthPx);
        if (!double.IsFinite(stepMs) || stepMs <= 0.0)
            return endMs;

        return geometryStartMs + (Math.Floor((endMs - geometryStartMs) / stepMs) * stepMs);
    }

    /// <summary>
    /// Computes milliseconds until the curve advances by one whole physical device pixel
    /// (Argus <c>ChartLayer::next_pixel_delay</c>). Returns <c>null</c> when stationary.
    /// </summary>
    public double? NextPixelDelayMs(
        long nowTicks,
        double geometryStartMs,
        double spanMs,
        double physicalWidthPx,
        double lastPaintedQuantizedEndMs)
    {
        if (!IsMoving(nowTicks))
            return null;

        var nowEnd = PeekEndMs(nowTicks);
        var quantized = QuantizeToPixel(nowEnd, geometryStartMs, spanMs, physicalWidthPx);
        if (double.IsNaN(lastPaintedQuantizedEndMs) || quantized != lastPaintedQuantizedEndMs)
            return 0.0;

        var stepMs = spanMs / Math.Max(1.0, physicalWidthPx);
        if (!double.IsFinite(stepMs) || stepMs <= 0.0)
            return 0.0;

        var nextStepEnd = quantized + stepMs;
        if (nextStepEnd <= _latestSampleMs)
            return Math.Max(1.0, nextStepEnd - nowEnd);

        return Math.Max(1.0, _latestSampleMs - nowEnd);
    }
}
