using System.Windows.Media;
using Nitrous.Ui.Theme;
using Xunit;
using Color = System.Windows.Media.Color;

namespace Nitrous.Tests;

public sealed class ThemePaletteTests
{
    [Fact]
    public void BlueprintDrift_IsNull() => Assert.Null(ThemePalette.BlueprintDrift());

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Build_HasDistinctHoverGradient(bool light)
    {
        var dict = ThemeTestHelper.Build(light);
        var card = Assert.IsType<LinearGradientBrush>(dict["CardGradBrush"]);
        var hover = Assert.IsType<LinearGradientBrush>(dict["CardHoverGradBrush"]);

        Assert.NotEmpty(card.GradientStops);
        Assert.Equal(card.GradientStops.Count, hover.GradientStops.Count);
        Assert.NotEqual(card.GradientStops[0].Color, hover.GradientStops[0].Color);
    }

    [Fact]
    public void Tint_NeutralGreyAccent_StaysGrey()
    {
        foreach (var light in new[] { false, true })
        {
            var dict = ThemeTestHelper.Build(light, ThemePalette.Parse("#808080"));
            var wash = ThemeTestHelper.GetColor(dict, "AccentWashBrush");
            Assert.True(wash.R == wash.G && wash.G == wash.B,
                $"grey accent wash should stay grey, was {ThemePalette.Hex(wash)} (light={light})");

            if (light)
            {
                var active = ThemeTestHelper.GetColor(dict, "AccentActiveBgBrush");
                Assert.True(active.R == active.G && active.G == active.B,
                    $"grey accent active bg should stay grey, was {ThemePalette.Hex(active)}");
            }
        }
    }

    [Fact]
    public void Tint_SaturatedAccent_StaysColoured()
    {
        var wash = ThemeTestHelper.GetColor(ThemeTestHelper.Build(light: false, ThemePalette.Parse("#B388FF")), "AccentWashBrush");
        Assert.False(wash.R == wash.G && wash.G == wash.B,
            $"saturated accent wash should stay coloured, was {ThemePalette.Hex(wash)}");
    }

    [Fact]
    public void LightCyanBrush_ContrastOnWhiteAtLeast45()
    {
        var light = ThemeTestHelper.Build(light: true, ThemePalette.Parse("#B388FF"));
        var cyan = ThemeTestHelper.GetColor(light, "CyanBrush");
        Assert.True(ThemeTestHelper.Contrast(cyan, Colors.White) >= 4.5,
            $"light Cyan contrast on white was {ThemeTestHelper.Contrast(cyan, Colors.White):0.00}");
        Assert.True(ThemeTestHelper.Contrast(cyan, ThemeTestHelper.GetColor(light, "DesktopBgBrush")) >= 4.5,
            $"light Cyan contrast on DesktopBg was {ThemeTestHelper.Contrast(cyan, ThemeTestHelper.GetColor(light, "DesktopBgBrush")):0.00}");

        var dark = ThemeTestHelper.Build(light: false, ThemePalette.Parse("#B388FF"));
        Assert.True(ThemeTestHelper.Contrast(
            ThemeTestHelper.GetColor(dark, "CyanBrush"),
            ThemeTestHelper.GetColor(dark, "DesktopBgBrush")) >= 4.5);
    }

    [Fact]
    public void LightSeriesGpu_ContrastOnWhiteAtLeast45ForAllChoices()
    {
        var display = ThemePalette.Display(light: true);
        foreach (var choice in ThemePalette.Choices)
        {
            var series = ThemeTestHelper.GetColor(ThemeTestHelper.Build(light: true, ThemePalette.Parse(choice.Hex)), "SeriesGpuBrush");
            var lum = ThemePalette.Luminance(series);
            Assert.True(lum >= display.AccentMin - 1e-9 && lum <= display.AccentMax + 1e-9,
                $"SeriesGpu for {choice.Name} luminance {lum:0.000} outside [{display.AccentMin},{display.AccentMax}] ({ThemePalette.Hex(series)})");
            Assert.True(ThemeTestHelper.Contrast(series, Colors.White) >= 4.5,
                $"SeriesGpu for {choice.Name} contrast on white was {ThemeTestHelper.Contrast(series, Colors.White):0.00}");
        }
    }

    [Fact]
    public void OnAccentBrush_PicksDarkInkForLightAccentAndWhiteForDarkAccent()
    {
        var lightAccent = ThemeTestHelper.Build(light: false, ThemePalette.Parse("#B388FF"));
        Assert.True(ThemeTestHelper.Contrast(ThemeTestHelper.GetColor(lightAccent, "OnAccentBrush"), ThemePalette.Parse("#B388FF")) >= 4.5);
        Assert.Equal(ThemePalette.Parse("#0A0B0E"), ThemeTestHelper.GetColor(lightAccent, "OnAccentBrush"));

        var darkAccent = ThemeTestHelper.Build(light: false, ThemePalette.Parse("#102040"));
        Assert.Equal(Colors.White, ThemeTestHelper.GetColor(darkAccent, "OnAccentBrush"));

        var darkAccentLightMode = ThemeTestHelper.Build(light: true, ThemePalette.Parse("#102040"));
        Assert.Equal(Colors.White, ThemeTestHelper.GetColor(darkAccentLightMode, "OnAccentBrush"));
    }

    [Fact]
    public void LightDesktopSurfaces_InnerAndHoverDistinctFromBgAndPanel()
    {
        var dict = ThemeTestHelper.Build(light: true, ThemePalette.Parse("#B388FF"));
        var bg = ThemeTestHelper.GetColor(dict, "DesktopBgBrush");
        var panel = ThemeTestHelper.GetColor(dict, "DesktopPanelBrush");
        var inner = ThemeTestHelper.GetColor(dict, "DesktopPanelInnerBrush");
        var hover = ThemeTestHelper.GetColor(dict, "DesktopPanelHoverBrush");

        Assert.NotEqual(bg, panel);
        Assert.NotEqual(bg, inner);
        Assert.NotEqual(bg, hover);
        Assert.NotEqual(panel, inner);
        Assert.NotEqual(panel, hover);
        Assert.NotEqual(inner, hover);
        Assert.True(inner.R < panel.R && hover.R < panel.R);
    }

    [Fact]
    public void QuietModeBrush_ContrastOnDesktopBgBothThemes()
    {
        var light = ThemeTestHelper.Build(light: true, ThemePalette.Parse("#B388FF"));
        Assert.True(ThemeTestHelper.Contrast(
            ThemeTestHelper.GetColor(light, "QuietModeBrush"),
            ThemeTestHelper.GetColor(light, "DesktopBgBrush")) >= 3.0);
        Assert.True(ThemeTestHelper.Contrast(ThemeTestHelper.GetColor(light, "QuietModeBrush"), Colors.White) >= 4.5);

        var dark = ThemeTestHelper.Build(light: false, ThemePalette.Parse("#B388FF"));
        Assert.True(ThemeTestHelper.Contrast(
            ThemeTestHelper.GetColor(dark, "QuietModeBrush"),
            ThemeTestHelper.GetColor(dark, "DesktopBgBrush")) >= 4.5);
    }

    [Theory]
    [InlineData("#FFFFFF")]
    [InlineData("#000000")]
    [InlineData("#FFEB3B")]
    [InlineData("#1A237E")]
    [InlineData("#B388FF")]
    [InlineData("#64748B")]
    public void ReadableForeground_BestContrastForAnyBadgeColour(string hex)
    {
        var bg = ThemePalette.Parse(hex);
        var fg = ThemePalette.ReadableForeground(bg);
        var ink = ThemePalette.Parse("#0A0B0E");

        Assert.True(fg == ink || fg == Colors.White, $"unexpected foreground {ThemePalette.Hex(fg)}");
        var other = fg == ink ? Colors.White : ink;
        Assert.True(ThemeTestHelper.Contrast(fg, bg) >= ThemeTestHelper.Contrast(other, bg),
            $"for {hex}: chosen {ThemePalette.Hex(fg)} contrast {ThemeTestHelper.Contrast(fg, bg):0.00} < other {ThemeTestHelper.Contrast(other, bg):0.00}");
    }

    [Theory]
    [InlineData("#FFFFFF")]
    [InlineData("#000000")]
    [InlineData("#FFEB3B")]
    [InlineData("#0000FF")]
    [InlineData("#B388FF")]
    public void ReadableLabel_ContrastBothModes(string hex)
    {
        var raw = ThemePalette.Parse(hex);

        var lightLabel = ThemePalette.ReadableLabel(raw, light: true);
        Assert.True(ThemeTestHelper.Contrast(lightLabel, Colors.White) >= 4.5,
            $"light label for {hex} ({ThemePalette.Hex(lightLabel)}) contrast was {ThemeTestHelper.Contrast(lightLabel, Colors.White):0.00}");

        var darkLabel = ThemePalette.ReadableLabel(raw, light: false);
        Assert.True(ThemeTestHelper.Contrast(darkLabel, Colors.Black) >= 4.0,
            $"dark label for {hex} ({ThemePalette.Hex(darkLabel)}) contrast was {ThemeTestHelper.Contrast(darkLabel, Colors.Black):0.00}");
    }

    [Fact]
    public void ResolveAccent_ClampsExtremeAccentsIntoDisplayWindow()
    {
        var lightDisplay = ThemePalette.Display(light: true);
        var clampedLight = ThemeManager.ResolveAccent("#FFFFFF", light: true);
        var lightLum = ThemePalette.Luminance(clampedLight);
        Assert.True(lightLum <= lightDisplay.AccentMax + 1e-9 && lightLum >= lightDisplay.AccentMin - 1e-9,
            $"light clamped white luminance {lightLum:0.000} outside window");

        var darkDisplay = ThemePalette.Display(light: false);
        var clampedDark = ThemeManager.ResolveAccent("#000000", light: false);
        var darkLum = ThemePalette.Luminance(clampedDark);
        Assert.True(darkLum >= darkDisplay.AccentMin - 1e-9 && darkLum <= darkDisplay.AccentMax + 1e-9,
            $"dark clamped black luminance {darkLum:0.000} outside window");
    }
}
