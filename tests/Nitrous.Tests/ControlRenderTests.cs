using System;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using Nitrous.Ui.Controls;
using Nitrous.Ui.Theme;
using Xunit;
using Color = System.Windows.Media.Color;
using Size = System.Windows.Size;

namespace Nitrous.Tests;

public sealed class ControlRenderTests
{
    private static Color Get(System.Windows.ResourceDictionary dict, string key) =>
        Assert.IsType<SolidColorBrush>(dict[key]).Color;

    private static System.Windows.ResourceDictionary Build(string hex, bool light = false) =>
        ThemePalette.Build(
            ThemePalette.Parse(hex),
            light ? ThemePalette.ThemeSurface.Paper : ThemePalette.ThemeSurface.Midnight,
            ThemePalette.ThemeCard.Default,
            light);

    [Fact]
    public void Tint_NeutralGreyAccent_StaysGrey()
    {
        foreach (var light in new[] { false, true })
        {
            var dict = Build("#808080", light);
            var wash = Get(dict, "AccentWashBrush");
            Assert.True(wash.R == wash.G && wash.G == wash.B,
                $"grey accent wash should stay grey, was {ThemePalette.Hex(wash)} (light={light})");

            // AccentActiveBgBrush (light) is also a Tint of the accent.
            if (light)
            {
                var active = Get(dict, "AccentActiveBgBrush");
                Assert.True(active.R == active.G && active.G == active.B,
                    $"grey accent active bg should stay grey, was {ThemePalette.Hex(active)}");
            }
        }
    }

    [Fact]
    public void Tint_SaturatedAccent_StaysColoured()
    {
        var wash = Get(Build("#B388FF"), "AccentWashBrush");
        Assert.False(wash.R == wash.G && wash.G == wash.B,
            $"saturated accent wash should stay coloured, was {ThemePalette.Hex(wash)}");
    }

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    private static object? Field(object target, string name) =>
        target.GetType()
            .GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(target);

    private static void Render(RadialArcGauge gauge)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            gauge.GetType()
                .GetMethod("OnRender", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(gauge, new object[] { dc });
        }
    }

    [Fact]
    public void RadialArcGauge_ShowTicksToggle_RebuildsCachedGeometry()
    {
        RunSta(() =>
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
        RunSta(() =>
        {
            // Emoji surrogate code units are absent from the message font's glyph map,
            // so this takes the FormattedText fallback path in both measure and render.
            var block = new TrackedTextBlock { Text = "A\uD83D\uDE00B", FontSize = 12 };
            block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(block.DesiredSize.Width > 0,
                $"fallback text width was {block.DesiredSize.Width}");
            Assert.True(block.DesiredSize.Height > 0,
                $"fallback text height was {block.DesiredSize.Height}");

            var plain = new TrackedTextBlock { Text = "HELLO", FontSize = 12 };
            plain.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(plain.DesiredSize.Width > 0 && plain.DesiredSize.Height > 0);
        });
    }
}
