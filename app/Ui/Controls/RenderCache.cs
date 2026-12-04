using System;
using System.Windows;
using System.Windows.Media;

using Brush = System.Windows.Media.Brush;
using Geometry = System.Windows.Media.Geometry;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace Nitrous.Ui.Controls;

/// <summary>
/// Small caches for the custom controls' render paths. A gauge re-renders up to sixty times a
/// second while it animates, and each render used to build fresh pens, brushes and circles; the
/// values only change when the theme or the size does, so they are kept until then.
///
/// Everything here is single-threaded: only the control's own OnRender touches it.
/// </summary>
internal static class RenderCache
{
    public static Pen Solid(ref Pen? pen, ref Brush? brush, ref double width, Brush source, double thickness)
    {
        if (pen is not null && ReferenceEquals(brush, source) && Math.Abs(width - thickness) < 0.01)
            return pen;

        brush = source;
        width = thickness;
        pen = Freeze(new Pen(source, thickness));
        return pen;
    }

    /// <summary>
    /// A dashed pen needs its brush copied to carry the dash opacity (a Pen has no opacity of its
    /// own), which is the expensive part - so it is cached per brush and render scale.
    /// </summary>
    public static Pen Dashed(ref Pen? pen, ref Brush? brush, ref double scale,
        Brush source, double thickness, double dash, double gap, double opacity, double renderScale)
    {
        if (pen is not null && ReferenceEquals(brush, source) && Math.Abs(scale - renderScale) < 0.01)
            return pen;

        var faded = source.Clone();
        faded.Opacity = opacity;
        faded.Freeze();

        brush = source;
        scale = renderScale;
        pen = Freeze(new Pen(faded, thickness) { DashStyle = new DashStyle([dash, gap], 0) });
        return pen;
    }

    public static Geometry Circle(ref Geometry? geometry, ref Point centre, ref double radius,
        Point center, double r)
    {
        if (geometry is not null && centre == center && Math.Abs(radius - r) < 0.01)
            return geometry;

        centre = center;
        radius = r;
        geometry = Freeze(new EllipseGeometry(center, r, r));
        return geometry;
    }

    public static Pen Freeze(Pen pen)
    {
        if (pen.CanFreeze) pen.Freeze();
        return pen;
    }

    public static Geometry Freeze(Geometry geometry)
    {
        if (geometry.CanFreeze) geometry.Freeze();
        return geometry;
    }
}
