using System;

namespace Nitrous.Ui;

/// <summary>
/// Hover micro-motion primitives ported from Argus (<c>src-gpui/src/frontend/icon_motion.rs</c>).
/// </summary>
internal enum IconMotionKind
{
    Pop,
    Spin,
    Swing,
    Nudge,
    Blink,
    Enter
}

/// <summary>
/// Instantaneous transform &amp; opacity pose of an icon at one moment of its motion.
/// </summary>
internal readonly record struct IconPose(
    double ScaleX,
    double ScaleY,
    double AngleDegrees,
    double OffsetX,
    double OffsetY,
    double Opacity)
{
    public static readonly IconPose Rest = new(1.0, 1.0, 0.0, 0.0, 0.0, 1.0);
}

/// <summary>
/// Describes a single finite hover or entrance motion for a UI icon. Every motion ends cleanly at
/// <see cref="IconPose.Rest"/> and never repeats.
/// </summary>
internal readonly record struct IconMotionSpec(IconMotionKind Kind, double AmountA = 0.0, double AmountB = 0.0)
{
    public static IconMotionSpec Spin(double degrees) => new(IconMotionKind.Spin, degrees);
    public static IconMotionSpec Swing(double degrees) => new(IconMotionKind.Swing, degrees);
    public static IconMotionSpec Nudge(double x, double y) => new(IconMotionKind.Nudge, x, y);
    public static readonly IconMotionSpec Pop = new(IconMotionKind.Pop);
    public static readonly IconMotionSpec Blink = new(IconMotionKind.Blink);
    public static readonly IconMotionSpec Enter = new(IconMotionKind.Enter);

    public int DurationMs => Kind switch
    {
        IconMotionKind.Spin when Math.Abs(AmountA) >= 180.0 => 620,
        IconMotionKind.Spin => 420,
        IconMotionKind.Swing => 460,
        IconMotionKind.Nudge => 420,
        IconMotionKind.Pop => 320,
        IconMotionKind.Blink => 240,
        IconMotionKind.Enter => 260,
        _ => 320
    };

    public IconPose EvaluatePose(double t)
    {
        if (t >= 1.0 || !double.IsFinite(t))
            return IconPose.Rest;

        var u = t > 0.0 ? t : 0.0;
        switch (Kind)
        {
            case IconMotionKind.Spin:
                return IconPose.Rest with { AngleDegrees = AmountA * (1.0 - IconMotionMath.EaseMove(u)) };

            case IconMotionKind.Swing:
                return IconPose.Rest with { AngleDegrees = AmountA * IconMotionMath.ThereAndBack(u) };

            case IconMotionKind.Nudge:
            {
                var far = IconMotionMath.ThereAndBack(u);
                return IconPose.Rest with { OffsetX = AmountA * far, OffsetY = AmountB * far };
            }

            case IconMotionKind.Pop:
            {
                var scale = 1.0 + 0.14 * IconMotionMath.ThereAndBack(u);
                return IconPose.Rest with { ScaleX = scale, ScaleY = scale };
            }

            case IconMotionKind.Blink:
                return IconPose.Rest with { ScaleY = 1.0 - 0.82 * Math.Sin(Math.PI * u) };

            case IconMotionKind.Enter:
            {
                var scale = 0.6 + 0.4 * IconMotionMath.Bezier(0.34, 1.56, 0.64, 1.0, u);
                var alpha = IconMotionMath.EaseOut(Math.Min(1.0, u / 0.5));
                return IconPose.Rest with { ScaleX = scale, ScaleY = scale, Opacity = alpha };
            }

            default:
                return IconPose.Rest;
        }
    }
}

/// <summary>
/// Easing curves and icon-to-motion taxonomy ported from Argus's <c>theme.rs</c> and
/// <c>icon_motion.rs</c>.
/// </summary>
internal static class IconMotionMath
{
    public static double Bezier(double x1, double y1, double x2, double y2, double t)
    {
        var clamped = Math.Clamp(t, 0.0, 1.0);
        static double Sample(double a, double b, double s)
        {
            var u = 1.0 - s;
            return (3.0 * u * u * s * a) + (3.0 * u * s * s * b) + (s * s * s);
        }

        var low = 0.0;
        var high = 1.0;
        for (var i = 0; i < 24; i++)
        {
            var mid = (low + high) * 0.5;
            if (Sample(x1, x2, mid) < clamped)
                low = mid;
            else
                high = mid;
        }

        return Sample(y1, y2, (low + high) * 0.5);
    }

    public static double EaseOut(double t) => Bezier(0.1, 0.9, 0.2, 1.0, t);
    public static double EaseEnter(double t) => Bezier(0.33, 1.0, 0.68, 1.0, t);
    public static double EaseMove(double t) => Bezier(0.33, 0.0, 0.1, 1.0, t);

    /// <summary>Out quickly and back at leisure: 0 at both ends, 1 roughly a fifth of the way in.</summary>
    public static double ThereAndBack(double t) => Math.Sin(Math.PI * EaseEnter(t));

    public static IconMotionSpec SpecForKey(string? key) => key switch
    {
        "IconGear" or "NavSetIcon" => IconMotionSpec.Spin(-60.0),
        "IconFan" => IconMotionSpec.Spin(90.0),
        "IconRestart" => IconMotionSpec.Spin(360.0),
        "IconSync" => IconMotionSpec.Spin(-360.0),
        "IconPin" or "PinIcon" => IconMotionSpec.Swing(-18.0),
        "IconCoffee" or "CoffeeIcon" => IconMotionSpec.Swing(-14.0),
        "IconKey" => IconMotionSpec.Swing(-18.0),
        "IconBolt" => IconMotionSpec.Swing(14.0),
        "IconSound" => IconMotionSpec.Swing(12.0),
        "IconScene" or "NavScenesIcon" => IconMotionSpec.Swing(10.0),
        "IconKeyboard" or "NavKeyboardIcon" => IconMotionSpec.Nudge(0.0, 1.5),
        "IconDownload" or "IconTray" => IconMotionSpec.Nudge(0.0, 2.0),
        "IconPlay" => IconMotionSpec.Nudge(2.0, 0.0),
        "IconFolder" => IconMotionSpec.Nudge(0.0, -1.5),
        _ => IconMotionSpec.Pop
    };
}
