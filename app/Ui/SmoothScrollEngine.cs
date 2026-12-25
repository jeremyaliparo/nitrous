using System;

namespace Nitrous.Ui;

/// <summary>
/// User-selectable smooth scrolling feel preset persisted in settings.
/// </summary>
internal enum SmoothScrollMode
{
    /// <summary>Argus default (~170 ms critically damped spring, ω = 55).</summary>
    Smooth,

    /// <summary>Crisper, faster settle (~116 ms, ω = 80).</summary>
    Snappy,

    /// <summary>Softer, longer coast (~244 ms, ω = 38).</summary>
    Gentle,

    /// <summary>Instant scrolling with no glide animation.</summary>
    Off
}

/// <summary>
/// Curve selection for a scroll glide segment (mirrors Argus's <c>WheelCurve</c>).
/// </summary>
internal enum ScrollCurveMode
{
    /// <summary>
    /// Third-order critically damped spring (three identical first-order lags at
    /// <see cref="SmoothScrollMath.SpringOmega"/>): starts at once with zero initial velocity and
    /// acceleration (no jolt), peaks at 2/ω (~36 ms), settles within half a pixel in ~170 ms,
    /// never overshoots, and composes linearly during continuous wheel turning.
    /// </summary>
    Spring,

    /// <summary>
    /// Reduced-motion mode: lands on the target on the very next frame with exact edge snapping.
    /// </summary>
    Immediate
}

/// <summary>
/// Normalized motion carried into or out of a glide segment: velocity over remaining distance
/// (1/s) and acceleration over remaining distance (1/s²).
/// </summary>
internal readonly record struct ScrollMotion(double Rate, double Accel)
{
    public static readonly ScrollMotion Rest = new(0.0, 0.0);
}

/// <summary>
/// Result of advancing a <see cref="SmoothScrollGlide"/> for one composition frame.
/// </summary>
internal readonly record struct GlideStep(bool HasUpdate, double Offset, bool Ended);

/// <summary>
/// Classification of incoming <c>WM_MOUSEWHEEL</c> / WPF <c>MouseWheelEventArgs</c> deltas.
/// </summary>
internal enum WheelInputKind
{
    /// <summary>Discrete mouse wheel notch (including high-res detents divisible by 15).</summary>
    Notch,

    /// <summary>Windows Precision Touchpad or free-spin fractional pixel delta.</summary>
    Precision
}

/// <summary>
/// Pure, allocation-free port of Argus's smooth scrolling math
/// (<c>vendor/gpui/src/elements/div/smooth_scroll.rs</c>,
/// <c>vendor/gpui_platform_windows/src/wheel_pages.rs</c>, and
/// <c>src-gpui/src/frontend/scrollbar.rs</c>).
/// </summary>
internal static class SmoothScrollMath
{
    /// <summary>Chromium's pixels per wheel line on Windows (100 px per 3-line notch).</summary>
    public const double PixelsPerLine = 100.0 / 3.0;

    /// <summary>Chromium's page step fraction (<c>kFractionToStepWhenPaging</c>).</summary>
    public const double PageStepFraction = 0.875;

    /// <summary>Default Argus rate for each of the spring's three cascaded first-order lags (1/s).</summary>
    public const double SmoothOmega = 55.0;

    /// <summary>Crisper preset rate (1/s): settles a 100 px notch in ~116 ms.</summary>
    public const double SnappyOmega = 80.0;

    /// <summary>Softer preset rate (1/s): settles a 100 px notch in ~244 ms.</summary>
    public const double GentleOmega = 38.0;

    /// <summary>Rate of each of the spring's three cascaded first-order lags (1/s).</summary>
    public const double SpringOmega = SmoothOmega;

    /// <summary>Distance (in screen DIPs) below which a spring segment snaps to rest.</summary>
    public const double SpringSettleThreshold = 0.5;

    /// <summary>Hard upper bound on Smooth/Snappy spring segment duration (seconds).</summary>
    public const double SpringLongestSeconds = 0.4;

    /// <summary>Hard upper bound on Gentle spring segment duration (seconds).</summary>
    public const double GentleLongestSeconds = 0.6;

    /// <summary>Returns the spring angular frequency (1/s) for a <see cref="SmoothScrollMode"/> preset.</summary>
    public static double OmegaFor(SmoothScrollMode mode) => mode switch
    {
        SmoothScrollMode.Snappy => SnappyOmega,
        SmoothScrollMode.Gentle => GentleOmega,
        _ => SmoothOmega
    };

    /// <summary>Returns the upper-bound segment duration (seconds) for a spring frequency.</summary>
    public static double LongestSecondsFor(double omega) =>
        omega < SpringOmega ? GentleLongestSeconds : SpringLongestSeconds;

    private static double SafeOmega(double omega) =>
        double.IsFinite(omega) && omega > 0.01 ? omega : SpringOmega;

    /// <summary>Minimum meaningful travel distance before starting a glide.</summary>
    public const double MinDistanceThreshold = 0.01;

    /// <summary>Standard Win32 <c>WHEEL_DELTA</c> per discrete notch.</summary>
    public const double WheelDeltaPerNotch = 120.0;

    /// <summary>
    /// High-resolution notched mice report sub-detents dividing 120 evenly (15, 30, 60, 120);
    /// precision touchpads report arbitrary pixel-derived integers.
    /// </summary>
    public const int HighResDetentDivisor = 15;

    /// <summary>How long a precision gesture stays latched so mid-swipe multiples of 15 stay direct.</summary>
    public const double PrecisionGestureHoldSeconds = 0.25;

    /// <summary>
    /// Evaluates three cascaded first-order lags from 0 toward 1 starting with <paramref name="motion"/>.
    /// Returns the remaining fraction (<c>left</c>) and the normalized motion at <paramref name="t"/> seconds.
    /// </summary>
    public static (double Left, ScrollMotion Motion) EvaluateSpring(
        ScrollMotion motion,
        double t,
        double omega = SpringOmega)
    {
        var w = SafeOmega(omega);
        const double a = 1.0;
        var b = w * a - motion.Rate;
        var c = (w * w * a - 2.0 * w * motion.Rate - motion.Accel) * 0.5;
        var decay = Math.Exp(-w * t);
        var p = a + (b + c * t) * t;
        var dp = b + 2.0 * c * t;
        var left = p * decay;
        var leftRate = (dp - w * p) * decay;
        var leftAccel = (2.0 * c - 2.0 * w * dp + w * w * p) * decay;
        return (left, new ScrollMotion(-leftRate, -leftAccel));
    }

    /// <summary>
    /// Returns the settling duration (seconds) of a segment covering <paramref name="distance"/> local
    /// units at <paramref name="layoutScale"/> starting with <paramref name="motion"/>.
    /// </summary>
    public static double ComputeDuration(
        ScrollCurveMode curve,
        double distance,
        ScrollMotion motion,
        double layoutScale = 1.0,
        double omega = SpringOmega)
    {
        if (curve != ScrollCurveMode.Spring)
            return 0.0;

        var safeOmega = SafeOmega(omega);
        var longest = LongestSecondsFor(safeOmega);
        var safeScale = layoutScale > 0.01 && double.IsFinite(layoutScale) ? layoutScale : 1.0;
        var scaledDistance = Math.Abs(distance) * safeScale;

        bool IsClose(double t) => EvaluateSpring(motion, t, safeOmega).Left * scaledDistance <= SpringSettleThreshold;

        if (IsClose(0.0))
            return 0.0;

        if (!IsClose(longest))
            return longest;

        var low = 0.0;
        var high = longest;
        for (var i = 0; i < 24; i++)
        {
            var mid = (low + high) * 0.5;
            if (IsClose(mid))
                high = mid;
            else
                low = mid;
        }

        return high;
    }

    /// <summary>
    /// Returns normalized progress in [0, 1] and normalized motion at <paramref name="t"/> seconds
    /// into a segment of length <paramref name="duration"/>.
    /// </summary>
    public static (double Progress, ScrollMotion Motion) EvaluateProgress(
        ScrollCurveMode curve,
        ScrollMotion motion,
        double duration,
        double t,
        double omega = SpringOmega)
    {
        if (t >= duration || curve == ScrollCurveMode.Immediate)
            return (1.0, ScrollMotion.Rest);

        var clampedT = t > 0.0 ? t : 0.0;
        var (left, outMotion) = EvaluateSpring(motion, clampedT, omega);
        return (Math.Min(1.0, 1.0 - left), outMotion);
    }

    /// <summary>
    /// Snaps a local scroll offset to the nearest whole physical device pixel.
    /// </summary>
    public static double SnapToDevicePixel(double offset, double deviceScale)
    {
        if (deviceScale <= 0.01 || !double.IsFinite(deviceScale))
            return offset;

        return Math.Round(offset * deviceScale, MidpointRounding.AwayFromZero) / deviceScale;
    }

    /// <summary>
    /// Computes the page step (<c>0.875 * viewportHeight</c>) floored to whole device pixels so
    /// paging down and back up at fractional DPI returns cleanly to 0.
    /// </summary>
    public static double ComputePageStep(double viewportHeight, double deviceScale)
    {
        if (viewportHeight <= 0.0 || !double.IsFinite(viewportHeight))
            return 0.0;

        var raw = viewportHeight * PageStepFraction;
        if (deviceScale <= 0.01 || !double.IsFinite(deviceScale))
            return raw;

        var floored = Math.Floor(raw * deviceScale) / deviceScale;
        return floored > 0.0 ? floored : raw;
    }

    /// <summary>
    /// Computes the target offset delta in local <see cref="System.Windows.Controls.ScrollViewer"/>
    /// units for a wheel event. Positive <paramref name="wheelDelta"/> (scroll up) yields a negative
    /// offset delta; negative <paramref name="wheelDelta"/> (scroll down) yields a positive delta.
    /// </summary>
    public static double ComputeWheelStep(
        int wheelDelta,
        int wheelScrollLines,
        double viewportHeight,
        double layoutScale,
        double deviceScale)
    {
        if (wheelDelta == 0 || wheelScrollLines == 0)
            return 0.0;

        var notches = wheelDelta / WheelDeltaPerNotch;
        if (wheelScrollLines < 0)
            return -notches * ComputePageStep(viewportHeight, deviceScale);

        var safeLayout = layoutScale > 0.01 && double.IsFinite(layoutScale) ? layoutScale : 1.0;
        var stepPerNotch = wheelScrollLines * PixelsPerLine / safeLayout;
        if (viewportHeight > 0.0 && double.IsFinite(viewportHeight))
            stepPerNotch = Math.Min(stepPerNotch, ComputePageStep(viewportHeight, deviceScale));

        return -notches * stepPerNotch;
    }
}

/// <summary>
/// Distinguishes discrete mouse wheel notches (including high-res detents divisible by 15) from
/// Windows Precision Touchpad / free-spin pixel deltas, latching precision mode briefly so a
/// mid-swipe tick that happens to equal ±15 or ±120 is not misclassified as a notch.
/// </summary>
internal struct WheelInputClassifier
{
    private bool _precisionActive;
    private double _lastPrecisionSeconds;

    public WheelInputKind Classify(int wheelDelta, double nowSeconds)
    {
        if (_precisionActive && (nowSeconds - _lastPrecisionSeconds) < SmoothScrollMath.PrecisionGestureHoldSeconds)
        {
            _lastPrecisionSeconds = nowSeconds;
            return WheelInputKind.Precision;
        }

        _precisionActive = false;

        if (Math.Abs(wheelDelta) % SmoothScrollMath.HighResDetentDivisor != 0)
        {
            _precisionActive = true;
            _lastPrecisionSeconds = nowSeconds;
            return WheelInputKind.Precision;
        }

        return WheelInputKind.Notch;
    }

    public void Reset()
    {
        _precisionActive = false;
        _lastPrecisionSeconds = 0.0;
    }
}

/// <summary>
/// Stateful 1D vertical glide controller ported from Argus's <c>smooth_scroll::Glide</c>.
/// Preserves velocity and acceleration across same-direction retargets, drops unconsumed wind-up
/// on reversal, re-anchors cleanly if <c>maxOffset</c> shrinks mid-glide, and lands exactly on
/// edges even at fractional display scales.
/// </summary>
internal struct SmoothScrollGlide
{
    public bool IsActive { get; private set; }
    public ScrollCurveMode Curve { get; private set; }
    public double Omega { get; private set; }
    public double From { get; private set; }
    public double To { get; private set; }
    public double StartSeconds { get; private set; }
    public double? DurationSeconds { get; private set; }
    public ScrollMotion Motion { get; private set; }
    public double Velocity { get; private set; }
    public double Accel { get; private set; }
    public double Written { get; private set; }

    private readonly double EffectiveOmega =>
        double.IsFinite(Omega) && Omega > 0.01 ? Omega : SmoothScrollMath.SpringOmega;

    public readonly double GetTarget(double current) =>
        IsActive && Math.Abs(Written - current) <= 1e-6 ? To : current;

    public readonly double StepFrom(double current, double delta)
    {
        if (!IsActive || Math.Abs(Written - current) > 1e-6)
            return current;

        return (To - From) * delta < 0.0 ? current : To;
    }

    public void GlideTo(
        double currentPainted,
        double to,
        double nowSeconds,
        ScrollCurveMode curve,
        double omega = SmoothScrollMath.SpringOmega)
    {
        var from = currentPainted;
        var vel = 0.0;
        var acc = 0.0;

        if (IsActive && Math.Abs(Written - currentPainted) <= 1e-6)
        {
            // Keep inter-frame progress only along the path from the last painted offset to the
            // new target; drop motion immediately on a reversal.
            var pos = EvaluatePosition(nowSeconds);
            var lo = Math.Min(currentPainted, to);
            var hi = Math.Max(currentPainted, to);
            from = Math.Clamp(pos, lo, hi);

            var (curVel, curAcc) = EvaluateVelocityAndAccel(nowSeconds);
            var distance = to - from;
            if (curVel * distance > 0.0)
            {
                vel = curVel;
                acc = curAcc;
            }
        }

        IsActive = true;
        Curve = curve;
        Omega = double.IsFinite(omega) && omega > 0.01 ? omega : SmoothScrollMath.SpringOmega;
        From = from;
        To = to;
        StartSeconds = nowSeconds;
        DurationSeconds = null;
        Motion = ScrollMotion.Rest;
        Velocity = vel;
        Accel = acc;
        Written = currentPainted;
    }

    public GlideStep Advance(double nowSeconds, double maxOffset, double layoutScale, double deviceScale)
    {
        if (!IsActive)
            return new GlideStep(false, Written, true);

        var safeMax = Math.Max(0.0, maxOffset);
        var clampedTo = Math.Clamp(To, 0.0, safeMax);

        if (DurationSeconds is null || Math.Abs(clampedTo - To) > 1e-9)
        {
            if (DurationSeconds is not null)
            {
                (Velocity, Accel) = EvaluateVelocityAndAccel(nowSeconds);
                From = Math.Clamp(EvaluatePosition(nowSeconds), 0.0, safeMax);
                StartSeconds = nowSeconds;
            }
            else
            {
                From = Math.Clamp(From, 0.0, safeMax);
            }

            To = clampedTo;
            var distance = To - From;
            if (Math.Abs(distance) < SmoothScrollMath.MinDistanceThreshold)
            {
                var prev = Written;
                Written = clampedTo;
                IsActive = false;
                return new GlideStep(Math.Abs(clampedTo - prev) > 1e-9, clampedTo, true);
            }

            Motion = Velocity * distance > 0.0
                ? new ScrollMotion(Velocity / distance, Accel / distance)
                : ScrollMotion.Rest;
            DurationSeconds = SmoothScrollMath.ComputeDuration(Curve, distance, Motion, layoutScale, EffectiveOmega);
        }

        var elapsed = Math.Max(0.0, nowSeconds - StartSeconds);
        if (elapsed >= DurationSeconds.Value)
        {
            // Land exactly on targeted edges so a fractional-DPI remainder never captures the
            // next notch meant for an outer scroller.
            var finalOffset = To <= 0.0
                ? 0.0
                : To >= safeMax
                    ? safeMax
                    : Math.Clamp(SmoothScrollMath.SnapToDevicePixel(To, deviceScale), 0.0, safeMax);
            Written = finalOffset;
            IsActive = false;
            return new GlideStep(true, finalOffset, true);
        }

        var raw = Math.Clamp(EvaluatePosition(nowSeconds), 0.0, safeMax);
        var snapped = Math.Clamp(SmoothScrollMath.SnapToDevicePixel(raw, deviceScale), 0.0, safeMax);
        var changed = Math.Abs(snapped - Written) > 1e-9;
        Written = snapped;
        return new GlideStep(changed, snapped, false);
    }

    public void Cancel()
    {
        IsActive = false;
        DurationSeconds = null;
        Motion = ScrollMotion.Rest;
        Velocity = 0.0;
        Accel = 0.0;
    }

    internal readonly double EvaluatePosition(double nowSeconds)
    {
        if (DurationSeconds is not { } duration)
            return From;

        var t = Math.Max(0.0, nowSeconds - StartSeconds);
        var (progress, _) = SmoothScrollMath.EvaluateProgress(Curve, Motion, duration, t, EffectiveOmega);
        return From + (To - From) * progress;
    }

    internal readonly (double Velocity, double Accel) EvaluateVelocityAndAccel(double nowSeconds)
    {
        if (DurationSeconds is not { } duration)
            return (Velocity, Accel);

        var t = Math.Max(0.0, nowSeconds - StartSeconds);
        var (_, motion) = SmoothScrollMath.EvaluateProgress(Curve, Motion, duration, t, EffectiveOmega);
        var distance = To - From;
        return (motion.Rate * distance, motion.Accel * distance);
    }
}
