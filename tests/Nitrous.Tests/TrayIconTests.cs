using System.Drawing;
using Nitrous.Ui;
using Nitrous.Ui.Theme;
using Xunit;

namespace Nitrous.Tests;

public sealed class TrayIconTests
{
    [Theory]
    [InlineData(false, false, "AccentChoice")]
    [InlineData(false, true, "LightAccentChoice")]
    [InlineData(true, false, "DesktopAccentChoice")]
    [InlineData(true, true, "DesktopLightAccentChoice")]
    public void TrayAccentChoiceKey_CombinesScopeAndMode(bool isDesktop, bool light, string expected)
    {
        Assert.Equal(expected, ThemeManager.TrayAccentChoiceKey(isDesktop, light));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResolveAccent_ClampsResolvedChoice(bool light)
    {
        var display = ThemePalette.Display(light);
        var expected = ThemePalette.ClampLuminance(
            ThemeManager.Resolve("#B388FF"), display.AccentMin, display.AccentMax);

        Assert.Equal(expected, ThemeManager.ResolveAccent("#B388FF", light));
    }

    [Fact]
    public void ResolveAccent_DiffersBetweenLightAndDark()
    {
        Assert.NotEqual(
            ThemeManager.ResolveAccent("#B388FF", false),
            ThemeManager.ResolveAccent("#B388FF", true));
    }

    [Theory]
    [InlineData(179, 136, 255, 18, 18, 20)]
    [InlineData(0, 229, 255, 18, 18, 20)]
    [InlineData(224, 30, 55, 255, 255, 255)]
    [InlineData(255, 255, 255, 18, 18, 20)]
    [InlineData(0, 0, 0, 255, 255, 255)]
    [InlineData(8, 145, 178, 18, 18, 20)]
    public void InkFor_PicksDarkOrWhite(
        int r, int g, int b, int expectedR, int expectedG, int expectedB)
    {
        Assert.Equal(
            Color.FromArgb(expectedR, expectedG, expectedB).ToArgb(),
            ModeColors.InkFor(Color.FromArgb(r, g, b)).ToArgb());
    }

    [Theory]
    [InlineData(false, 179, 136, 255, 47, 212, 230)]
    [InlineData(true, 130, 88, 220, 8, 145, 178)]
    [InlineData(false, 47, 212, 230, 255, 176, 32)]
    [InlineData(true, 8, 145, 178, 194, 110, 0)]
    public void GpuAccent_FollowsThemeAndStaysDistinctFromAccent(
        bool light, int ar, int ag, int ab, int er, int eg, int eb)
    {
        Assert.Equal(
            Color.FromArgb(er, eg, eb).ToArgb(),
            MonitorOverlayPreferences.ResolveGpuAccent(Color.FromArgb(ar, ag, ab), light).ToArgb());
    }

    [Theory]
    [InlineData(130, 88, 220)]
    [InlineData(8, 145, 178)]
    [InlineData(47, 212, 230)]
    public void ResolveTrayGpuAccent_LightModeUsesWhiteInk(int r, int g, int b)
    {
        var gpu = ThemeManager.ResolveTrayGpuAccent(light: true, Color.FromArgb(r, g, b));
        Assert.Equal(Color.White.ToArgb(), ModeColors.InkFor(gpu).ToArgb());
    }

    [Fact]
    public void ResolveTrayGpuAccent_DarkModeKeepsRawOverlayColours()
    {
        Assert.Equal(
            Color.FromArgb(47, 212, 230).ToArgb(),
            ThemeManager.ResolveTrayGpuAccent(false, Color.FromArgb(179, 136, 255)).ToArgb());
        Assert.Equal(
            Color.FromArgb(255, 176, 32).ToArgb(),
            ThemeManager.ResolveTrayGpuAccent(false, Color.FromArgb(47, 212, 230)).ToArgb());
    }

    [Theory]
    [InlineData("4", false, 17f)]
    [InlineData("48", false, 14f)]
    [InlineData("100", false, 14f)]
    [InlineData("4", true, 21f)]
    [InlineData("48", true, 21f)]
    [InlineData("100", true, 17f)]
    public void GlyphPixelSize_UsesShapeAndLength(string glyph, bool square, float expected)
    {
        Assert.Equal(expected, TrayIconRenderer.GlyphPixelSize(glyph, square));
    }

    [Fact]
    public void Create_SquareFillsCorner_CircleLeavesItTransparent()
    {
        var fill = Color.FromArgb(179, 136, 255);
        var ink = Color.FromArgb(18, 18, 20);

        using var square = TrayIconRenderer.Create("48", fill, ink, square: true);
        Assert.Equal(32, square.Width);
        Assert.Equal(32, square.Height);
        using (var bitmap = square.ToBitmap())
            Assert.True(bitmap.GetPixel(2, 2).A > 0);

        using var circle = TrayIconRenderer.Create("48", fill, ink);
        using (var bitmap = circle.ToBitmap())
            Assert.Equal(0, bitmap.GetPixel(2, 2).A);
    }

    [Fact]
    public void TrayRefreshOptions_AreOneToFiveSeconds()
    {
        Assert.Equal([1, 2, 3, 4, 5], UiPreferences.TrayRefreshOptions);
    }
}
