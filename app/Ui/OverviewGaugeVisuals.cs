using System.Windows;
using System.Windows.Media;
using WpfPoint = System.Windows.Point;
using WpfSize = System.Windows.Size;

namespace Nitrous.Ui;

internal static class OverviewGaugeVisuals
{
    public static Geometry CreateGauge(int percent) => CreateGauge(percent, 48, 20);

    public static Geometry CreateGauge(int percent, double size, double radius)
    {
        percent = Math.Clamp(percent, 0, 100);
        if (percent == 0) return Geometry.Empty;

        var center = size / 2;
        var start = new WpfPoint(center, center - radius);
        var angle = (-90 + percent * 3.6) * Math.PI / 180.0;
        var figure = new PathFigure { StartPoint = start, IsClosed = false, IsFilled = false };
        if (percent == 100)
        {
            AddArc(figure, new WpfPoint(center, center + radius), radius, largeArc: false);
            AddArc(figure, start, radius, largeArc: false);
        }
        else
        {
            var end = new WpfPoint(center + Math.Cos(angle) * radius, center + Math.Sin(angle) * radius);
            AddArc(figure, end, radius, largeArc: percent > 50);
        }

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        if (geometry.CanFreeze) geometry.Freeze();
        return geometry;
    }

    private static void AddArc(PathFigure figure, WpfPoint end, double radius, bool largeArc) =>
        figure.Segments.Add(new ArcSegment
        {
            Point = end,
            Size = new WpfSize(radius, radius),
            RotationAngle = 0,
            IsLargeArc = largeArc,
            SweepDirection = SweepDirection.Clockwise,
            IsStroked = true
        });

    public static int GaugeBandFor(int percent, int current)
    {
        percent = Math.Clamp(percent, 0, 100);
        return current switch
        {
            0 when percent >= 90 => 2,
            0 when percent >= 80 => 1,
            1 when percent >= 90 => 2,
            1 when percent < 77 => 0,
            2 when percent < 77 => 0,
            2 when percent <= 87 => 1,
            _ => current
        };
    }
}
