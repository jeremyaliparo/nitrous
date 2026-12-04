using System;
using System.Windows;
using System.Windows.Media;

using Brush = System.Windows.Media.Brush;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace Nitrous.Ui.Controls;

/// <summary>
/// The blueprint's airflow meter: a row of slanted blocks rather than a smooth bar. Each block is
/// a parallelogram with its bottom edge pulled 2 px to the left, exactly the CSS clip-path, and the
/// lit blocks are drawn in <see cref="ActiveBrush"/> while the rest stay in <see cref="TrackBrush"/>.
///
/// Everything is drawn in one pass, so fifty meters add no visual-tree elements and nothing to the
/// layout.
/// </summary>
public sealed class SegmentedMeter : FrameworkElement
{
    public static readonly DependencyProperty SegmentCountProperty = DependencyProperty.Register(
        nameof(SegmentCount), typeof(int), typeof(SegmentedMeter),
        new FrameworkPropertyMetadata(14, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(SegmentedMeter),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ActiveBrushProperty = DependencyProperty.Register(
        nameof(ActiveBrush), typeof(Brush), typeof(SegmentedMeter),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush), typeof(Brush), typeof(SegmentedMeter),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(
        nameof(Gap), typeof(double), typeof(SegmentedMeter),
        new FrameworkPropertyMetadata(2.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>How far the bottom edge is pulled left, in pixels.</summary>
    public static readonly DependencyProperty SlantProperty = DependencyProperty.Register(
        nameof(Slant), typeof(double), typeof(SegmentedMeter),
        new FrameworkPropertyMetadata(2.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public int SegmentCount
    {
        get => (int)GetValue(SegmentCountProperty);
        set => SetValue(SegmentCountProperty, value);
    }

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public Brush? ActiveBrush
    {
        get => (Brush?)GetValue(ActiveBrushProperty);
        set => SetValue(ActiveBrushProperty, value);
    }

    public Brush? TrackBrush
    {
        get => (Brush?)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public double Gap
    {
        get => (double)GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    public double Slant
    {
        get => (double)GetValue(SlantProperty);
        set => SetValue(SlantProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) => new(120, 6);

    protected override void OnRender(DrawingContext dc)
    {
        var count = Math.Max(1, SegmentCount);
        var width = RenderSize.Width;
        var height = RenderSize.Height;

        if (width <= 0 || height <= 0)
            return;

        var gap = Math.Max(0, Gap);
        var segment = (width - (gap * (count - 1))) / count;

        if (segment <= 0.5)
            return;

        EnsureSegments(count, width, height, gap, segment);

        // Same rounding as the design: the lit run is proportional to the value, and a meter at
        // 100% is completely filled.
        var lit = (int)Math.Round(Math.Clamp(Value, 0, 100) / 100.0 * count);

        if (TrackBrush is { } track && _trackGeometry is not null)
            dc.DrawGeometry(track, null, _trackGeometry);

        if (ActiveBrush is { } activeBrush && lit > 0 && _litGeometries is { } litRun)
            dc.DrawGeometry(activeBrush, null, litRun[Math.Min(lit, litRun.Length - 1)]);
    }

    private Geometry? _trackGeometry;
    private Geometry?[]? _litGeometries;
    private int _segmentCount = -1;
    private double _segmentWidth = -1;
    private double _segmentHeight = -1;
    private double _segmentGap = -1;
    private double _segmentSlant = -1;

    /// <summary>
    /// One frozen geometry per segment, plus the groups for "all" and for each lit count. They only
    /// depend on the size, so a value change - which is every sample - is a lookup, and scrolling
    /// or resizing rebuilds at most once.
    /// </summary>
    private void EnsureSegments(int count, double width, double height, double gap, double segment)
    {
        if (_litGeometries is not null && count == _segmentCount &&
            Math.Abs(width - _segmentWidth) < 0.01 && Math.Abs(height - _segmentHeight) < 0.01 &&
            Math.Abs(gap - _segmentGap) < 0.01 && Math.Abs(Slant - _segmentSlant) < 0.01)
        {
            return;
        }

        _segmentCount = count;
        _segmentWidth = width;
        _segmentHeight = height;
        _segmentGap = gap;
        _segmentSlant = Slant;

        var slant = Math.Min(Slant, segment);
        var segments = new Geometry[count];

        for (var index = 0; index < count; index++)
        {
            var x = index * (segment + gap);
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                context.BeginFigure(new Point(x, 0), isFilled: true, isClosed: true);
                context.LineTo(new Point(x + segment, 0), true, false);
                context.LineTo(new Point(x + segment - slant, height), true, false);
                context.LineTo(new Point(x, height), true, false);
            }

            geometry.Freeze();
            segments[index] = geometry;
        }

        var all = new GeometryGroup();
        foreach (var geometry in segments)
            all.Children.Add(geometry);
        all.Freeze();
        _trackGeometry = all;

        var litRun = new Geometry?[count + 1];
        for (var lit = 1; lit <= count; lit++)
        {
            var group = new GeometryGroup();
            for (var index = 0; index < lit; index++)
                group.Children.Add(segments[index]);
            group.Freeze();
            litRun[lit] = group;
        }

        _litGeometries = litRun;
    }
}
