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

    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius), typeof(double), typeof(SegmentedMeter),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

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

    public double CornerRadius
    {
        get => (double)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // Never report more than the parent offered: a fixed 120-wide desire overflows
        // narrow cells and clips the rightmost segments. OnRender derives segment
        // widths from RenderSize, so a clamped size just narrows each segment.
        var width = double.IsInfinity(availableSize.Width) ? 120 : Math.Min(120, availableSize.Width);
        var height = double.IsInfinity(availableSize.Height) ? 6 : Math.Min(6, availableSize.Height);
        return new Size(Math.Max(0, width), Math.Max(0, height));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var count = Math.Max(1, SegmentCount);
        var width = RenderSize.Width;
        var height = RenderSize.Height;

        if (width <= 0 || height <= 0)
            return;

        var gap = Math.Max(0, Gap);
        var rawSegment = (width - (gap * (count - 1))) / count;
        if (rawSegment <= 0.5)
            return;

        var slant = Math.Clamp(Slant, 0, Math.Min(height, rawSegment * 0.4));
        var segment = (width - slant - (gap * (count - 1))) / count;

        if (segment <= 0.5)
            return;

        // Same rounding as the design: the lit run is proportional to the value, and a meter at
        // 100% is completely filled.
        var lit = (int)Math.Round(Math.Clamp(Value, 0, 100) / 100.0 * count);
        var radius = Math.Max(0, CornerRadius);

        if (slant <= 0.01 && radius > 0)
        {
            for (var index = 0; index < count; index++)
            {
                var brush = index < lit ? ActiveBrush : TrackBrush;
                if (brush is null) continue;
                var x = index * (segment + gap);
                dc.DrawRoundedRectangle(brush, null, new Rect(x, 0, segment, height), radius, radius);
            }
            return;
        }

        var on = new StreamGeometry();
        var off = new StreamGeometry();

        using (var active = on.Open())
        using (var inactive = off.Open())
        {
            for (var index = 0; index < count; index++)
            {
                var x = index * (segment + gap);
                var target = index < lit ? active : inactive;

                target.BeginFigure(new Point(x + slant, 0), isFilled: true, isClosed: true);
                target.LineTo(new Point(x + slant + segment, 0), true, false);
                target.LineTo(new Point(x + segment, height), true, false);
                target.LineTo(new Point(x, height), true, false);
            }
        }

        on.Freeze();
        off.Freeze();

        if (TrackBrush is { } track)
            dc.DrawGeometry(track, null, off);

        if (ActiveBrush is { } activeBrush)
            dc.DrawGeometry(activeBrush, null, on);
    }
}
