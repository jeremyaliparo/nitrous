using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

using Brush = System.Windows.Media.Brush;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace Nitrous.Ui.Controls;

/// <summary>
/// The blueprint's 270-degree gauge: a track arc, a tick ring, the value arc and a dashed inner
/// circle. Geometry only - the temperature and its caption stay ordinary TextBlocks on top, so the
/// number is still real text.
///
/// The arc starts at 135 degrees (bottom-left) and sweeps clockwise, which leaves the gap at the
/// bottom like the design. Every dimension is expressed in the design's 140-unit square and scaled
/// to whatever size the control is given, so the same element is correct at 118 px on DASH and
/// 132 px on SILICON.
/// </summary>
public sealed class RadialArcGauge : FrameworkElement
{
    /// <summary>How far the arc has animated, 0-100. <see cref="Value"/> drives it.</summary>
    private static readonly DependencyProperty AnimatedValueProperty = DependencyProperty.Register(
        nameof(AnimatedValue), typeof(double), typeof(RadialArcGauge),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(RadialArcGauge),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, OnValueChanged));

    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush), typeof(Brush), typeof(RadialArcGauge),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TickBrushProperty = DependencyProperty.Register(
        nameof(TickBrush), typeof(Brush), typeof(RadialArcGauge),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ValueBrushProperty = DependencyProperty.Register(
        nameof(ValueBrush), typeof(Brush), typeof(RadialArcGauge),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty InnerBrushProperty = DependencyProperty.Register(
        nameof(InnerBrush), typeof(Brush), typeof(RadialArcGauge),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StartAngleProperty = DependencyProperty.Register(
        nameof(StartAngle), typeof(double), typeof(RadialArcGauge),
        new FrameworkPropertyMetadata(135.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SweepAngleProperty = DependencyProperty.Register(
        nameof(SweepAngle), typeof(double), typeof(RadialArcGauge),
        new FrameworkPropertyMetadata(270.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RoundedCapsProperty = DependencyProperty.Register(
        nameof(RoundedCaps), typeof(bool), typeof(RadialArcGauge),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowTicksProperty = DependencyProperty.Register(
        nameof(ShowTicks), typeof(bool), typeof(RadialArcGauge),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowInnerCircleProperty = DependencyProperty.Register(
        nameof(ShowInnerCircle), typeof(bool), typeof(RadialArcGauge),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeScaleProperty = DependencyProperty.Register(
        nameof(StrokeScale), typeof(double), typeof(RadialArcGauge),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    private double AnimatedValue
    {
        get => (double)GetValue(AnimatedValueProperty);
        set => SetValue(AnimatedValueProperty, value);
    }

    public Brush? TrackBrush
    {
        get => (Brush?)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public Brush? TickBrush
    {
        get => (Brush?)GetValue(TickBrushProperty);
        set => SetValue(TickBrushProperty, value);
    }

    public Brush? ValueBrush
    {
        get => (Brush?)GetValue(ValueBrushProperty);
        set => SetValue(ValueBrushProperty, value);
    }

    public Brush? InnerBrush
    {
        get => (Brush?)GetValue(InnerBrushProperty);
        set => SetValue(InnerBrushProperty, value);
    }

    public double StartAngle
    {
        get => (double)GetValue(StartAngleProperty);
        set => SetValue(StartAngleProperty, value);
    }

    public double SweepAngle
    {
        get => (double)GetValue(SweepAngleProperty);
        set => SetValue(SweepAngleProperty, value);
    }

    public bool RoundedCaps
    {
        get => (bool)GetValue(RoundedCapsProperty);
        set => SetValue(RoundedCapsProperty, value);
    }

    public bool ShowTicks
    {
        get => (bool)GetValue(ShowTicksProperty);
        set => SetValue(ShowTicksProperty, value);
    }

    public bool ShowInnerCircle
    {
        get => (bool)GetValue(ShowInnerCircleProperty);
        set => SetValue(ShowInnerCircleProperty, value);
    }

    public double StrokeScale
    {
        get => (double)GetValue(StrokeScaleProperty);
        set => SetValue(StrokeScaleProperty, value);
    }

    private Point _center;
    private double _radius;
    private Geometry? _track;
    private Geometry? _tickCircle;
    private Geometry? _innerCircle;
    private Size _cachedSize;
    private double _cachedStartAngle = double.NaN;
    private double _cachedSweepAngle = double.NaN;
    private Brush? _cachedTrackBrush;
    private Brush? _cachedTickBrush;
    private Brush? _cachedInnerBrush;
    private Brush? _cachedValueBrush;
    private double _cachedValueStroke;
    private bool _cachedRoundedCaps;
    private bool _cachedShowTicks;
    private double _cachedStrokeScale;
    private Pen? _cachedTrackPen;
    private Pen? _cachedTickPen;
    private Pen? _cachedInnerPen;
    private Pen? _cachedValuePen;

    protected override Size MeasureOverride(Size availableSize)
    {
        var w = double.IsInfinity(availableSize.Width) ? 118 : availableSize.Width;
        var h = double.IsInfinity(availableSize.Height) ? 118 : availableSize.Height;
        var side = Math.Max(0, Math.Min(w, h));
        return new(side, side);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var side = Math.Min(RenderSize.Width, RenderSize.Height);
        if (side <= 1)
            return;

        var scale = side / 140.0;
        var stroke = 7 * scale * Math.Max(0.4, StrokeScale);
        var roundedCaps = RoundedCaps;
        var showTicks = ShowTicks;
        var showInner = ShowInnerCircle;
        var startAngle = StartAngle;
        var sweepAngle = SweepAngle;
        var trackBrush = TrackBrush;
        var tickBrush = TickBrush;
        var innerBrush = InnerBrush;

        if (_cachedSize != RenderSize ||
            !Equals(_cachedStartAngle, startAngle) ||
            !Equals(_cachedSweepAngle, sweepAngle) ||
            _cachedRoundedCaps != roundedCaps ||
            _cachedShowTicks != showTicks ||
            Math.Abs(_cachedStrokeScale - StrokeScale) > 0.001 ||
            !ReferenceEquals(_cachedTrackBrush, trackBrush) ||
            !ReferenceEquals(_cachedTickBrush, tickBrush) ||
            !ReferenceEquals(_cachedInnerBrush, innerBrush))
        {
            _center = new Point(RenderSize.Width / 2, RenderSize.Height / 2);
            _radius = Math.Max(2, (side - stroke) / 2 - (showTicks ? 2 * scale : 0));
            if (showTicks) _radius = 58 * scale;

            _track = Arc(_center, _radius, startAngle, sweepAngle);
            _tickCircle = Circle(_center, _radius);
            _innerCircle = Circle(_center, 50 * scale);

            _cachedTrackPen = trackBrush is null ? null : FrozenPen(trackBrush, stroke, roundedCaps);
            _cachedTickPen = tickBrush is null ? null : Dashed(tickBrush, 1 * scale, 1, 11.4, 0.8);
            _cachedInnerPen = innerBrush is null ? null : Dashed(innerBrush, 1 * scale, 2, 5, 0.55);

            _cachedSize = RenderSize;
            _cachedStartAngle = startAngle;
            _cachedSweepAngle = sweepAngle;
            _cachedRoundedCaps = roundedCaps;
            _cachedShowTicks = showTicks;
            _cachedStrokeScale = StrokeScale;
            _cachedTrackBrush = trackBrush;
            _cachedTickBrush = tickBrush;
            _cachedInnerBrush = innerBrush;
        }

        if (_cachedTrackPen is not null && _track is not null)
            dc.DrawGeometry(null, _cachedTrackPen, _track);

        if (showTicks && _cachedTickPen is not null && _tickCircle is not null)
            dc.DrawGeometry(null, _cachedTickPen, _tickCircle);

        if (showInner && _cachedInnerPen is not null && _innerCircle is not null)
            dc.DrawGeometry(null, _cachedInnerPen, _innerCircle);

        if (ValueBrush is { } value)
        {
            if (!ReferenceEquals(_cachedValueBrush, value) ||
                Math.Abs(_cachedValueStroke - stroke) > 0.001 ||
                _cachedValuePen?.StartLineCap != (roundedCaps ? PenLineCap.Round : PenLineCap.Flat))
            {
                _cachedValuePen = FrozenPen(value, stroke, roundedCaps);
                _cachedValueBrush = value;
                _cachedValueStroke = stroke;
            }

            var fraction = Math.Clamp(AnimatedValue, 0, 100) / 100.0;
            var arc = Arc(_center, _radius, startAngle, sweepAngle * fraction);
            if (arc is not null)
                dc.DrawGeometry(null, _cachedValuePen, arc);
        }
    }

    private static Pen FrozenPen(Brush brush, double thickness, bool rounded = false)
    {
        var cap = rounded ? PenLineCap.Round : PenLineCap.Flat;
        var pen = new Pen(brush, thickness)
        {
            StartLineCap = cap,
            EndLineCap = cap
        };
        if (pen.CanFreeze) pen.Freeze();
        return pen;
    }

    private static void OnValueChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        var gauge = (RadialArcGauge)element;

        // The blueprint transitions the sweep over 550 ms, so a jump in temperature reads as a
        // movement rather than a redraw. Before the control is on screen there is nothing to
        // animate, so the value is applied immediately.
        if (!gauge.IsLoaded ||
            Nitrous.Ui.Charts.ChartMotionSettings.EffectiveMode == Nitrous.Ui.Charts.ChartMotionMode.Off)
        {
            gauge.BeginAnimation(AnimatedValueProperty, null);
            gauge.SetValue(AnimatedValueProperty, e.NewValue);
            return;
        }

        var from = gauge.AnimatedValue;
        var to = (double)e.NewValue;

        // The transition costs a geometry rebuild per frame, and the dashboard nudges these values
        // every two seconds. A degree of drift does not need half a second of that: short moves get
        // short transitions, and only a real jump gets the full 550 ms the blueprint asks for.
        var distance = Math.Abs(to - from);
        var duration = Math.Min(550, 120 + (distance * 12));

        var animation = new DoubleAnimation(
            from,
            to,
            TimeSpan.FromMilliseconds(duration))
        {
            EasingFunction = ArgusEase.Out
        };

        gauge.BeginAnimation(AnimatedValueProperty, animation);
    }

    private static Pen Dashed(Brush brush, double thickness, double dash, double gap, double opacity)
    {
        // A Pen has no opacity of its own, and the caller's brush belongs to the theme, so the
        // alpha is applied to a copy.
        var faded = brush.Clone();
        faded.Opacity = opacity;
        faded.Freeze();

        var dashStyle = new DashStyle([dash, gap], 0);
        dashStyle.Freeze();

        var pen = new Pen(faded, thickness)
        {
            DashStyle = dashStyle
        };
        if (pen.CanFreeze) pen.Freeze();
        return pen;
    }

    private static Geometry Circle(Point center, double radius)
    {
        var circle = new EllipseGeometry(center, radius, radius);
        circle.Freeze();
        return circle;
    }

    /// <summary>An arc in screen coordinates: angles run clockwise from three o'clock.</summary>
    private static Geometry? Arc(Point center, double radius, double startDegrees, double sweepDegrees)
    {
        if (sweepDegrees <= 0.01)
            return null;

        // A full circle cannot be drawn with a single ArcSegment.
        if (sweepDegrees >= 359.99)
            return Circle(center, radius);

        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(OnCircle(center, radius, startDegrees), isFilled: false, isClosed: false);
            context.ArcTo(
                OnCircle(center, radius, startDegrees + sweepDegrees),
                new Size(radius, radius),
                0,
                isLargeArc: sweepDegrees > 180,
                SweepDirection.Clockwise,
                isStroked: true,
                isSmoothJoin: false);
        }

        geometry.Freeze();
        return geometry;
    }

    private static Point OnCircle(Point center, double radius, double degrees)
    {
        var radians = degrees * Math.PI / 180.0;
        return new Point(
            center.X + (radius * Math.Cos(radians)),
            center.Y + (radius * Math.Sin(radians)));
    }
}
