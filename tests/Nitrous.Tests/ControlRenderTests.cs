using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Nitrous.Ui.Controls;
using Xunit;
using Size = System.Windows.Size;

namespace Nitrous.Tests;

public sealed class ControlRenderTests
{
    private static object? Field(object target, string name) =>
        target.GetType()
            .GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(target);

    private static void Render(RadialArcGauge gauge)
    {
        var visual = new DrawingVisual();
        using var dc = visual.RenderOpen();
        gauge.GetType()
            .GetMethod("OnRender", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(gauge, [dc]);
    }

    [Fact]
    public void RadialArcGauge_ShowTicksToggle_RebuildsCachedGeometry()
    {
        StaUi.Run(() =>
        {
            var gauge = new RadialArcGauge { ShowTicks = true };
            gauge.Measure(new Size(140, 140));
            gauge.Arrange(new Rect(0, 0, 140, 140));

            Render(gauge);
            Assert.True((bool)Field(gauge, "_cachedShowTicks")!);
            var radiusWithTicks = (double)Field(gauge, "_radius")!;

            gauge.ShowTicks = false;
            Render(gauge);

            Assert.False((bool)Field(gauge, "_cachedShowTicks")!);
            var radiusWithoutTicks = (double)Field(gauge, "_radius")!;
            Assert.NotEqual(radiusWithTicks, radiusWithoutTicks);
        });
    }

    [Fact]
    public void TrackedTextBlock_GlyphFallback_MeasuresNonZero()
    {
        StaUi.Run(() =>
        {
            var block = new TrackedTextBlock { Text = "A\uD83D\uDE00B", FontSize = 12 };
            block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(block.DesiredSize.Width > 0, $"fallback text width was {block.DesiredSize.Width}");
            Assert.True(block.DesiredSize.Height > 0, $"fallback text height was {block.DesiredSize.Height}");

            var plain = new TrackedTextBlock { Text = "HELLO", FontSize = 12 };
            plain.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(plain.DesiredSize.Width > 0 && plain.DesiredSize.Height > 0);
        });
    }

    [Fact]
    public void SegmentedMeter_MeasureClampsToFiniteAvailableSize()
    {
        StaUi.Run(() =>
        {
            var narrow = new SegmentedMeter();
            narrow.Measure(new Size(82, 4));
            Assert.Equal(new Size(82, 4), narrow.DesiredSize);

            var wide = new SegmentedMeter();
            wide.Measure(new Size(200, 20));
            Assert.Equal(new Size(120, 6), wide.DesiredSize);

            var unconstrained = new SegmentedMeter();
            unconstrained.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.Equal(new Size(120, 6), unconstrained.DesiredSize);

            var zero = new SegmentedMeter { SegmentCount = 10, Value = 100 };
            zero.Measure(new Size(0, 0));
            Assert.Equal(new Size(0, 0), zero.DesiredSize);
            zero.Arrange(new Rect(0, 0, 0, 0));
        });
    }

    [Fact]
    public void ChamferedBorder_ClipPreservesOuterBorderRing()
    {
        StaUi.Run(() =>
        {
            var border = new ChamferedBorder
            {
                CutSize = 10,
                BorderThickness = 1,
                Width = 120,
                Height = 40,
                Child = new Border()
            };

            border.Measure(new Size(120, 40));
            border.Arrange(new Rect(0, 0, 120, 40));

            var clipBounds = border.Clip?.Bounds;
            Assert.NotNull(clipBounds);
            Assert.Equal(0, clipBounds!.Value.Left, 3);
            Assert.Equal(0, clipBounds.Value.Top, 3);
            Assert.Equal(120, clipBounds.Value.Width, 3);
            Assert.Equal(40, clipBounds.Value.Height, 3);
        });
    }
}
