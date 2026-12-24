using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Nitrous.Ui.Charts;

using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using LinearGradientBrush = System.Windows.Media.LinearGradientBrush;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace Nitrous.Ui.Controls;

/// <summary>
/// A small unlabelled trend line - the blueprint's 18 px spark under a gauge. Draws monotone cubic
/// Bézier segments (Fritsch–Carlson, matching Argus) with a top-to-bottom faded area fill so the
/// sparkline shares the same smooth curve aesthetics as the main plots with zero background timer.
/// </summary>
public sealed class SparklineControl : FrameworkElement
{
    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(
        nameof(Points), typeof(IList<double>), typeof(SparklineControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The top of the scale. Zero means "the largest sample in the list".</summary>
    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(SparklineControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The bottom of the scale. Zero means the bottom of the box.</summary>
    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
        nameof(Minimum), typeof(double), typeof(SparklineControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(SparklineControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(SparklineControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
        nameof(StrokeThickness), typeof(double), typeof(SparklineControl),
        new FrameworkPropertyMetadata(1.25, FrameworkPropertyMetadataOptions.AffectsRender));

    public IList<double>? Points
    {
        get => (IList<double>?)GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public double Minimum
    {
        get => (double)GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    public Brush? Stroke
    {
        get => (Brush?)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public Brush? Fill
    {
        get => (Brush?)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public double StrokeThickness
    {
        get => (double)GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    private Brush? _cachedStroke;
    private double _cachedThickness;
    private Pen? _cachedPen;
    private Brush? _cachedFillSource;
    private Brush? _cachedGradientFill;

    protected override Size MeasureOverride(Size availableSize) => new(0, 0);

    protected override void OnRender(DrawingContext dc)
    {
        var points = Points;
        if (points is null || points.Count < 2 || RenderSize.Width <= 1 || RenderSize.Height < 1)
            return;

        var top = Maximum > 0 ? Maximum : Max(points);
        var bottom = Math.Min(Minimum, top - 0.001);
        var span = top - bottom;

        if (span <= 0)
            return;

        var count = points.Count;
        var width = RenderSize.Width;
        var height = RenderSize.Height;
        var thickness = Math.Max(0.5, StrokeThickness);
        var usableHeight = Math.Max(1.0, height - (thickness * 0.5));
        var step = width / (count - 1);
        var baseline = height;

        Span<double> ys = count <= 128 ? stackalloc double[count] : new double[count];
        Span<double> tangents = count <= 128 ? stackalloc double[count] : new double[count];

        for (var i = 0; i < count; i++)
            ys[i] = baseline - (Clamp(points[i], bottom, span) * usableHeight);

        ChartCurveMath.ComputeUniformTangents(ys, tangents);

        var thirdStep = step / 3.0;
        var line = new StreamGeometry();
        using (var context = line.Open())
        {
            context.BeginFigure(new Point(0, ys[0]), isFilled: false, isClosed: false);
            for (var i = 0; i < count - 1; i++)
            {
                var x0 = i * step;
                var x3 = (i + 1) * step;
                var c1 = new Point(x0 + thirdStep, Math.Clamp(ys[i] + (tangents[i] / 3.0), 0.0, baseline));
                var c2 = new Point(x3 - thirdStep, Math.Clamp(ys[i + 1] - (tangents[i + 1] / 3.0), 0.0, baseline));
                context.BezierTo(c1, c2, new Point(x3, ys[i + 1]), isStroked: true, isSmoothJoin: true);
            }
        }
        line.Freeze();

        if (Fill is { } fill)
        {
            var area = new StreamGeometry();
            using (var context = area.Open())
            {
                context.BeginFigure(new Point(0, baseline), isFilled: true, isClosed: true);
                context.LineTo(new Point(0, ys[0]), isStroked: true, isSmoothJoin: false);

                for (var i = 0; i < count - 1; i++)
                {
                    var x0 = i * step;
                    var x3 = (i + 1) * step;
                    var c1 = new Point(x0 + thirdStep, Math.Clamp(ys[i] + (tangents[i] / 3.0), 0.0, baseline));
                    var c2 = new Point(x3 - thirdStep, Math.Clamp(ys[i + 1] - (tangents[i + 1] / 3.0), 0.0, baseline));
                    context.BezierTo(c1, c2, new Point(x3, ys[i + 1]), isStroked: true, isSmoothJoin: true);
                }

                context.LineTo(new Point(width, baseline), isStroked: true, isSmoothJoin: false);
            }
            area.Freeze();

            dc.DrawGeometry(ResolveFadeFill(fill), null, area);
        }

        if (Stroke is { } stroke)
        {
            if (!ReferenceEquals(_cachedStroke, stroke) || Math.Abs(_cachedThickness - thickness) > 0.001)
            {
                var pen = new Pen(stroke, thickness)
                {
                    LineJoin = PenLineJoin.Round,
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round
                };
                if (pen.CanFreeze) pen.Freeze();
                _cachedPen = pen;
                _cachedStroke = stroke;
                _cachedThickness = thickness;
            }

            dc.DrawGeometry(null, _cachedPen, line);
        }
    }

    private Brush ResolveFadeFill(Brush fill)
    {
        if (ReferenceEquals(_cachedFillSource, fill) && _cachedGradientFill is not null)
            return _cachedGradientFill;

        _cachedFillSource = fill;
        if (fill is SolidColorBrush solid)
        {
            var topColor = Color.FromArgb(
                (byte)Math.Clamp(Math.Round(solid.Color.A * solid.Opacity), 0, 255),
                solid.Color.R,
                solid.Color.G,
                solid.Color.B);
            var botColor = Color.FromArgb(0, solid.Color.R, solid.Color.G, solid.Color.B);
            var gradient = new LinearGradientBrush(topColor, botColor, new Point(0, 0), new Point(0, 1));
            gradient.Freeze();
            _cachedGradientFill = gradient;
            return gradient;
        }

        _cachedGradientFill = fill;
        return fill;
    }

    private static double Clamp(double value, double bottom, double span) =>
        Math.Clamp((value - bottom) / span, 0, 1);

    private static double Max(IList<double> points)
    {
        var max = 0.0;
        for (var i = 0; i < points.Count; i++)
        {
            if (points[i] > max)
                max = points[i];
        }

        return max;
    }
}
