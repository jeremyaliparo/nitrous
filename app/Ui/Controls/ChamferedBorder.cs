using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

using Brush = System.Windows.Media.Brush;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace Nitrous.Ui.Controls;

/// <summary>
/// The blueprint's chamfered panel: a 1 px border with a 45-degree cut at the top-left and
/// bottom-right, filled with whatever background it is given (usually the card gradient).
///
/// WPF has no clip-path, and a plain Border cannot cut corners, so the geometry is built here:
/// the border is the outer polygon minus the inset polygon, which gives a band of exactly
/// <see cref="BorderThickness"/> with no anti-aliasing seam on the diagonals. The child is clipped
/// to the interior polygon so nothing paints over the border in the cut corners.
/// </summary>
public sealed class ChamferedBorder : Decorator
{
    public static readonly DependencyProperty CutSizeProperty = DependencyProperty.Register(
        nameof(CutSize), typeof(double), typeof(ChamferedBorder),
        new FrameworkPropertyMetadata(
            10.0,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender,
            OnGeometryChanged));

    public static readonly DependencyProperty BorderThicknessProperty = DependencyProperty.Register(
        nameof(BorderThickness), typeof(double), typeof(ChamferedBorder),
        new FrameworkPropertyMetadata(
            1.0,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender,
            OnGeometryChanged));

    public static readonly DependencyProperty BorderBrushProperty = DependencyProperty.Register(
        nameof(BorderBrush), typeof(Brush), typeof(ChamferedBorder),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BackgroundProperty = DependencyProperty.Register(
        nameof(Background), typeof(Brush), typeof(ChamferedBorder),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PaddingProperty = DependencyProperty.Register(
        nameof(Padding), typeof(Thickness), typeof(ChamferedBorder),
        new FrameworkPropertyMetadata(
            new Thickness(0),
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange,
            OnGeometryChanged));

    /// <summary>Draws the border in the accent colour, for the panel that owns the active focus.</summary>
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
        nameof(IsActive), typeof(bool), typeof(ChamferedBorder),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ActiveBrushProperty = DependencyProperty.Register(
        nameof(ActiveBrush), typeof(Brush), typeof(ChamferedBorder),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public double CutSize
    {
        get => (double)GetValue(CutSizeProperty);
        set => SetValue(CutSizeProperty, value);
    }

    public double BorderThickness
    {
        get => (double)GetValue(BorderThicknessProperty);
        set => SetValue(BorderThicknessProperty, value);
    }

    public Brush? BorderBrush
    {
        get => (Brush?)GetValue(BorderBrushProperty);
        set => SetValue(BorderBrushProperty, value);
    }

    public Brush? Background
    {
        get => (Brush?)GetValue(BackgroundProperty);
        set => SetValue(BackgroundProperty, value);
    }

    public Thickness Padding
    {
        get => (Thickness)GetValue(PaddingProperty);
        set => SetValue(PaddingProperty, value);
    }

    public bool IsActive
    {
        get => (bool)GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    public Brush? ActiveBrush
    {
        get => (Brush?)GetValue(ActiveBrushProperty);
        set => SetValue(ActiveBrushProperty, value);
    }

    private Geometry? _ring;
    private Geometry? _outer;
    private Geometry? _interior;
    private Size _builtFor;
    private double _builtCut;
    private double _builtThickness;
    private bool _geometryDirty = true;

    private static void OnGeometryChanged(DependencyObject element, DependencyPropertyChangedEventArgs e) =>
        ((ChamferedBorder)element).InvalidateGeometry();

    private void InvalidateGeometry()
    {
        _geometryDirty = true;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size constraint)
    {
        var inset = new Size(
            Padding.Left + Padding.Right + (2 * BorderThickness),
            Padding.Top + Padding.Bottom + (2 * BorderThickness));

        if (Child is null)
            return inset;

        var available = new Size(
            Math.Max(0, constraint.Width - inset.Width),
            Math.Max(0, constraint.Height - inset.Height));

        Child.Measure(available);

        return new Size(
            Child.DesiredSize.Width + inset.Width,
            Child.DesiredSize.Height + inset.Height);
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        var inset = new Thickness(
            Padding.Left + BorderThickness,
            Padding.Top + BorderThickness,
            Padding.Right + BorderThickness,
            Padding.Bottom + BorderThickness);

        Child?.Arrange(new Rect(
            inset.Left,
            inset.Top,
            Math.Max(0, arrangeSize.Width - inset.Left - inset.Right),
            Math.Max(0, arrangeSize.Height - inset.Top - inset.Bottom)));

        EnsureGeometry(arrangeSize);

        // Keep the child's own drawing inside the outer chamfer while preserving the 1 px border ring.
        Clip = _outer;

        return arrangeSize;
    }

    protected override void OnRender(DrawingContext dc)
    {
        EnsureGeometry(RenderSize);

        if (_ring is not null)
        {
            var border = (IsActive ? ActiveBrush : null) ?? BorderBrush;
            if (border is not null)
                dc.DrawGeometry(border, null, _ring);
        }

        if (_interior is not null && Background is not null)
            dc.DrawGeometry(Background, null, _interior);
    }

    private void EnsureGeometry(Size size)
    {
        if (size.Width <= 0 || size.Height <= 0)
        {
            _ring = null;
            _outer = null;
            _interior = null;
            return;
        }

        if (!_geometryDirty && size == _builtFor && CutSize == _builtCut && BorderThickness == _builtThickness)
            return;

        _geometryDirty = false;
        _builtFor = size;
        _builtCut = CutSize;
        _builtThickness = BorderThickness;

        var thickness = Math.Max(0, BorderThickness);
        var cut = Math.Clamp(CutSize, 0, Math.Min(size.Width, size.Height) / 2);
        var innerCut = Math.Max(0, cut - thickness);

        var outer = Chamfer(size, 0, cut);
        var inner = Chamfer(size, thickness, innerCut);

        _outer = outer;
        _interior = inner;

        if (thickness <= 0)
        {
            _ring = null;
            return;
        }

        var ring = Geometry.Combine(outer, inner, GeometryCombineMode.Exclude, null);
        ring.Freeze();
        _ring = ring;

        inner.Freeze();
    }

    /// <summary>The 6-vertex polygon: chamfer top-left and bottom-right, square the other two.</summary>
    private static StreamGeometry Chamfer(Size size, double inset, double cut)
    {
        var left = inset;
        var top = inset;
        var right = size.Width - inset;
        var bottom = size.Height - inset;

        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(new Point(left + cut, top), isFilled: true, isClosed: true);
            context.LineTo(new Point(right, top), true, false);
            context.LineTo(new Point(right, bottom - cut), true, false);
            context.LineTo(new Point(right - cut, bottom), true, false);
            context.LineTo(new Point(left, bottom), true, false);
            context.LineTo(new Point(left, top + cut), true, false);
        }

        geometry.Freeze();
        return geometry;
    }
}
