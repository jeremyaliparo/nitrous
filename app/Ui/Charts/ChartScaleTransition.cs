using System;
using System.Diagnostics;

namespace Nitrous.Ui.Charts;

/// <summary>
/// Port of Argus's 420 ms Cubic Ease-Out Y-axis scale transition (<c>charts.rs:Rescale</c>,
/// <c>sprites.rs:ImageSurface::bounds_at</c> &amp; <c>curve_y</c>).
///
/// Animates scale changes purely via an affine vertical transform on the pre-rasterized texture
/// (zero per-frame re-rasterization). Uses geometric interpolation for zero-based scales
/// (<c>[0, max]</c>, identical to Argus) and eased linear endpoints for floating ranges
/// (<c>[min, max]</c>, such as Nitrous's dynamic temperature axis).
/// </summary>
public sealed class ChartScaleTransition
{
    public const double DurationMs = 420.0;

    private double _fromMin;
    private double _fromMax;
    private double _toMin;
    private double _toMax;
    private long _startTicks;
    private bool _active;
    private bool _initialized;

    public double TargetMin => _toMin;
    public double TargetMax => _toMax;

    /// <summary>Immediately snaps the scale to <c>[min, max]</c> with no transition.</summary>
    public void Snap(double min, double max)
    {
        _fromMin = _toMin = min;
        _fromMax = _toMax = max;
        _active = false;
        _initialized = true;
    }

    public void Reset()
    {
        _active = false;
        _initialized = false;
    }

    /// <summary>
    /// Updates the target scale. When already initialized and <paramref name="animate"/> is true,
    /// starts (or seamlessly retargets) a 420 ms Cubic Ease-Out transition from the current visual
    /// range to the new target.
    /// </summary>
    public void SetTarget(double min, double max, bool animate, long nowTicks)
    {
        if (!double.IsFinite(min) || !double.IsFinite(max) || max <= min)
            return;

        if (!_initialized || !animate)
        {
            Snap(min, max);
            return;
        }

        if (Math.Abs(min - _toMin) < 1e-6 && Math.Abs(max - _toMax) < 1e-6)
            return;

        var (curMin, curMax) = CurrentRange(nowTicks);
        _fromMin = curMin;
        _fromMax = curMax;
        _toMin = min;
        _toMax = max;
        _startTicks = nowTicks;
        _active = true;
    }

    public bool IsActive(long nowTicks)
    {
        if (!_active)
            return false;

        var elapsedMs = (nowTicks - _startTicks) * 1000.0 / Stopwatch.Frequency;
        if (elapsedMs >= DurationMs)
        {
            _active = false;
            return false;
        }

        return true;
    }

    /// <summary>Current visual <c>(Min, Max)</c> at <paramref name="nowTicks"/>.</summary>
    public (double Min, double Max) CurrentRange(long nowTicks)
    {
        if (!_initialized)
            return (0.0, 1.0);

        if (!_active)
            return (_toMin, _toMax);

        var elapsedMs = Math.Max(0.0, (nowTicks - _startTicks) * 1000.0 / Stopwatch.Frequency);
        var progress = elapsedMs / DurationMs;
        if (progress >= 1.0)
        {
            _active = false;
            return (_toMin, _toMax);
        }

        // Cubic Ease-Out: 1 - (1 - t)^3 (exact Argus Rescale::at easing).
        var inv = 1.0 - progress;
        var eased = 1.0 - (inv * inv * inv);

        // Zero-based range: exact geometric interpolation matching Argus `from * (to / from)^eased`.
        if (_fromMin == 0.0 && _toMin == 0.0 && _fromMax > 0.0 && _toMax > 0.0)
            return (0.0, _fromMax * Math.Pow(_toMax / _fromMax, eased));

        var shownMin = _fromMin + ((_toMin - _fromMin) * eased);
        var shownMax = _fromMax + ((_toMax - _fromMax) * eased);
        if (shownMax <= shownMin + 1e-6)
            return (_toMin, _toMax);

        return (shownMin, shownMax);
    }

    /// <summary>
    /// Computes the exact affine vertical transform <c>y' = y * ScaleY + TranslateY</c> mapping a
    /// bitmap rasterized for <c>[drawnMin, drawnMax]</c> over <paramref name="plotHeight"/> onto
    /// the current eased visual range. Reduces to Argus's <c>k = drawnMax / shownMax</c>,
    /// <c>translateY = plotHeight * (1 - k)</c> when <c>min == 0</c>.
    /// </summary>
    public (double ScaleY, double TranslateY) ComputeTransform(
        double drawnMin,
        double drawnMax,
        double plotHeight,
        double strokeWidth,
        long nowTicks)
    {
        var drawnSpan = drawnMax - drawnMin;
        if (drawnSpan <= 1e-9 || plotHeight <= 0.0)
            return (1.0, 0.0);

        var (shownMin, shownMax) = CurrentRange(nowTicks);
        var shownSpan = shownMax - shownMin;
        if (shownSpan <= 1e-9)
            return (1.0, 0.0);

        var scaleY = drawnSpan / shownSpan;
        if (!double.IsFinite(scaleY) || scaleY <= 0.0)
            return (1.0, 0.0);

        // Account for the half-stroke top inset used during rasterization:
        // y_drawn(v) = H - ((v - drawnMin) / drawnSpan) * U, where U = H - stroke/2.
        // y_shown(v) = H - ((v - shownMin) / shownSpan) * U
        //            = scaleY * y_drawn(v) + H * (1 - scaleY) + U * ((shownMin - drawnMin) / shownSpan).
        var usable = Math.Max(1.0, plotHeight - (strokeWidth * 0.5));
        var translateY = (plotHeight * (1.0 - scaleY)) + (usable * ((shownMin - drawnMin) / shownSpan));

        if (!double.IsFinite(translateY))
            return (1.0, 0.0);

        return (scaleY, translateY);
    }

    /// <summary>
    /// Maps a data value directly to its current on-screen pixel Y coordinate, matching the
    /// transformed texture pixel-for-pixel (Argus <c>ImageSurface::curve_y</c>).
    /// </summary>
    public double ValueToScreenY(double value, double plotHeight, double strokeWidth, long nowTicks)
    {
        var (shownMin, shownMax) = CurrentRange(nowTicks);
        var span = Math.Max(shownMax - shownMin, 1e-9);
        var usable = Math.Max(1.0, plotHeight - (strokeWidth * 0.5));
        return plotHeight - (((value - shownMin) / span) * usable);
    }
}
