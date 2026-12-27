using System;
using System.Windows.Media;
using Nitrous.Ui.Theme;
using Xunit;
using Color = System.Windows.Media.Color;

namespace Nitrous.Tests;

public sealed class ThemeContrastTests
{
    private static Color Get(System.Windows.ResourceDictionary dict, string key) =>
        Assert.IsType<SolidColorBrush>(dict[key]).Color;

    private static double Contrast(Color a, Color b)
    {
        var la = ThemePalette.Luminance(a);
        var lb = ThemePalette.Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static System.Windows.ResourceDictionary Build(string hex, bool light) =>
        ThemePalette.Build(
            ThemePalette.Parse(hex),
            light ? ThemePalette.ThemeSurface.Paper : ThemePalette.ThemeSurface.Midnight,
            ThemePalette.ThemeCard.Default,
            light);

    [Fact]
    public void LightCyanBrush_ContrastOnWhiteAtLeast45()
    {
        var light = Build("#B388FF", light: true);
        var cyan = Get(light, "CyanBrush");
        Assert.Equal(ThemePalette.Parse("#0E7490"), cyan);
        Assert.True(Contrast(cyan, Colors.White) >= 4.5,
            $"light Cyan contrast on white was {Contrast(cyan, Colors.White):0.00}");
        Assert.True(Contrast(cyan, Get(light, "DesktopBgBrush")) >= 4.5,
            $"light Cyan contrast on DesktopBg was {Contrast(cyan, Get(light, "DesktopBgBrush")):0.00}");

        var dark = Build("#B388FF", light: false);
        Assert.Equal(ThemePalette.Parse("#00E5FF"), Get(dark, "CyanBrush"));
    }

    [Fact]
    public void LightSeriesGpu_ContrastOnWhiteAtLeast45ForAllChoices()
    {
        var display = ThemePalette.Display(light: true);
        foreach (var accentHex in new[] { "#B388FF", "#5B9DFF", "#2FD4E6", "#34C759", "#FFB020", "#FF8A3D", "#FF6FB5" })
        {
            var series = Get(Build(accentHex, light: true), "SeriesGpuBrush");
            var lum = ThemePalette.Luminance(series);
            Assert.True(lum >= display.AccentMin - 1e-9 && lum <= display.AccentMax + 1e-9,
                $"SeriesGpu for {accentHex} luminance {lum:0.000} outside [{display.AccentMin},{display.AccentMax}] ({ThemePalette.Hex(series)})");
            Assert.True(Contrast(series, Colors.White) >= 4.5,
                $"SeriesGpu for {accentHex} contrast on white was {Contrast(series, Colors.White):0.00}");
        }
    }

    [Fact]
    public void OnAccentBrush_PicksDarkInkForLightAccentAndWhiteForDarkAccent()
    {
        var lightAccent = Build("#B388FF", light: false);
        Assert.Equal(ThemePalette.Parse("#0A0B0E"), Get(lightAccent, "OnAccentBrush"));

        var darkAccent = Build("#102040", light: false);
        Assert.Equal(Colors.White, Get(darkAccent, "OnAccentBrush"));

        var darkAccentLightMode = Build("#102040", light: true);
        Assert.Equal(Colors.White, Get(darkAccentLightMode, "OnAccentBrush"));
    }

    [Fact]
    public void LightDesktopSurfaces_InnerAndHoverDistinctFromBgAndPanel()
    {
        var dict = Build("#B388FF", light: true);
        var bg = Get(dict, "DesktopBgBrush");
        var panel = Get(dict, "DesktopPanelBrush");
        var inner = Get(dict, "DesktopPanelInnerBrush");
        var hover = Get(dict, "DesktopPanelHoverBrush");

        Assert.NotEqual(bg, panel);
        Assert.NotEqual(bg, inner);
        Assert.NotEqual(bg, hover);
        Assert.NotEqual(panel, inner);
        Assert.NotEqual(panel, hover);
        Assert.NotEqual(inner, hover);
        // Light inner/hover are shaded (darker) from the panel, not lifted/colliding with bg.
        Assert.True(inner.R < panel.R && hover.R < panel.R);
    }
}
