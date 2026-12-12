using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

using Brush = System.Windows.Media.Brush;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace Nitrous.Ui.Controls;

/// <summary>
/// A small unlabelled trend line - the blueprint's 18 px spark under a gauge. Points are absolute
/// (0 to <see cref="Maximum"/>); the line is drawn edge to edge so the newest sample is always at
/// the right-hand edge.
///
/// Assign a fresh list on every tick: the control redraws when the collection instance changes, not
/// when an existing list is mutated, which keeps the drawing path allocation-free per frame.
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

        var width = RenderSize.Width;
        var height = RenderSize.Height;
        var step = width / (points.Count - 1);
        var baseline = height;

        var line = new StreamGeometry();
        using (var context = line.Open())
        {
            context.BeginFigure(
                new Point(0, baseline - (Clamp(points[0], bottom, span) * height)),
                isFilled: false,
                isClosed: false);

            for (var index = 1; index < points.Count; index++)
            {
                context.LineTo(
                    new Point(index * step, baseline - (Clamp(points[index], bottom, span) * height)),
                    isStroked: true,
                    isSmoothJoin: false);
            }
        }

        line.Freeze();

        if (Fill is { } fill)
        {
            var area = new StreamGeometry();
            using (var context = area.Open())
            {
                context.BeginFigure(new Point(0, baseline), isFilled: true, isClosed: true);
                context.LineTo(new Point(0, baseline - (Clamp(points[0], bottom, span) * height)), true, false);

                for (var index = 1; index < points.Count; index++)
                    context.LineTo(new Point(index * step, baseline - (Clamp(points[index], bottom, span) * height)), true, false);

                context.LineTo(new Point(width, baseline), true, false);
            }

            area.Freeze();
            dc.DrawGeometry(fill, null, area);
        }

        if (Stroke is { } stroke)
        {
            var thickness = Math.Max(0.5, StrokeThickness);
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

    private static double Clamp(double value, double bottom, double span) =>
        Math.Clamp((value - bottom) / span, 0, 1);

    private static double Max(IList<double> points)
    {
        var max = 0.0;
        foreach (var point in points)
        {
            if (point > max)
                max = point;
        }

        return max;
    }
}
