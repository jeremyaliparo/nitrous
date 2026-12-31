using System;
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
    public void TrayAccentChoiceKey_CombinesScopeAndMode(bool isDesktop, bool light, string expected) =>
        Assert.Equal(expected, ThemeManager.TrayAccentChoiceKey(isDesktop, light));

    [Fact]
    public void ResolveAccent_DiffersBetweenLightAndDark() =>
        Assert.NotEqual(
            ThemeManager.ResolveAccent("#B388FF", false),
            ThemeManager.ResolveAccent("#B388FF", true));

    [Theory]
    [InlineData(179, 136, 255, 18, 18, 20)]
    [InlineData(0, 229, 255, 18, 18, 20)]
    [InlineData(224, 30, 55, 255, 255, 255)]
    [InlineData(255, 255, 255, 18, 18, 20)]
    [InlineData(0, 0, 0, 255, 255, 255)]
    [InlineData(8, 145, 178, 18, 18, 20)]
    public void InkFor_PicksDarkOrWhite(
        int r, int g, int b, int expectedR, int expectedG, int expectedB) =>
        Assert.Equal(
            Color.FromArgb(expectedR, expectedG, expectedB).ToArgb(),
            ModeColors.InkFor(Color.FromArgb(r, g, b)).ToArgb());

    [Theory]
    [InlineData(false, 179, 136, 255, 47, 212, 230)]
    [InlineData(true, 130, 88, 220, 8, 145, 178)]
    [InlineData(false, 47, 212, 230, 255, 176, 32)]
    [InlineData(true, 8, 145, 178, 194, 110, 0)]
    public void GpuAccent_FollowsThemeAndStaysDistinctFromAccent(
        bool light, int ar, int ag, int ab, int er, int eg, int eb) =>
        Assert.Equal(
            Color.FromArgb(er, eg, eb).ToArgb(),
            MonitorOverlayPreferences.ResolveGpuAccent(Color.FromArgb(ar, ag, ab), light).ToArgb());

    [Theory]
    [InlineData(130, 88, 220)]
    [InlineData(8, 145, 178)]
    [InlineData(47, 212, 230)]
    public void ResolveTrayGpuAccent_LightModeUsesWhiteInk(int r, int g, int b)
    {
        var gpu = ThemeManager.ResolveTrayGpuAccent(light: true, Color.FromArgb(r, g, b));
        Assert.Equal(Color.White.ToArgb(), ModeColors.InkFor(gpu).ToArgb());
    }

    [Theory]
    [InlineData("4", false, 17f)]
    [InlineData("48", false, 14f)]
    [InlineData("100", false, 14f)]
    [InlineData("4", true, 21f)]
    [InlineData("48", true, 21f)]
    [InlineData("100", true, 17f)]
    public void GlyphPixelSize_UsesShapeAndLength(string glyph, bool square, float expected) =>
        Assert.Equal(expected, TrayIconRenderer.GlyphPixelSize(glyph, square));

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

    [Theory]
    [InlineData(TrayIconRenderer.NitrousMarkResource)]
    [InlineData(TrayIconRenderer.NitroMarkResource)]
    public void CreateMonochrome_RendersRequestedInkOnTransparent(string resource)
    {
        var ink = Color.FromArgb(18, 18, 20);

        using var icon = TrayIconRenderer.CreateMonochrome(resource, ink);
        Assert.NotNull(icon);
        Assert.Equal(32, icon!.Width);
        Assert.Equal(32, icon.Height);

        using var bitmap = icon.ToBitmap();
        Assert.Equal(0, bitmap.GetPixel(2, 2).A);

        var hasInkPixel = false;
        for (var y = 0; y < bitmap.Height && !hasInkPixel; y++)
            for (var x = 0; x < bitmap.Width; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.A > 0 && pixel.R == ink.R && pixel.G == ink.G && pixel.B == ink.B)
                {
                    hasInkPixel = true;
                    break;
                }
            }

        Assert.True(hasInkPixel);
    }

    [Fact]
    public void CreateMonochrome_TwoMarksDiffer()
    {
        using var nitrous = TrayIconRenderer.CreateMonochrome(TrayIconRenderer.NitrousMarkResource, Color.White);
        using var nitro = TrayIconRenderer.CreateMonochrome(TrayIconRenderer.NitroMarkResource, Color.White);
        Assert.NotNull(nitrous);
        Assert.NotNull(nitro);

        using var nitrousBitmap = nitrous!.ToBitmap();
        using var nitroBitmap = nitro!.ToBitmap();
        Assert.True(BitmapTestHelper.PixelsDiffer(nitrousBitmap, nitroBitmap));
    }

    [Fact]
    public void TrayIconStyles_MatchLabelCount() =>
        Assert.Equal(UiPreferences.TrayIconStyles.Length, UiPreferences.TrayIconLabels.Length);

    [Fact]
    public void TrayIconRenderer_PreviewBitmaps_RenderAllStylesCleanly()
    {
        var ink = Color.White;
        var fill = Color.FromArgb(47, 212, 230);

        using var logo = TrayIconRenderer.RenderLogoBitmap(32);
        using var nitrousMono = TrayIconRenderer.RenderMonochromeBitmap(TrayIconRenderer.NitrousMarkResource, ink, 32);
        using var nitroMono = TrayIconRenderer.RenderMonochromeBitmap(TrayIconRenderer.NitroMarkResource, ink, 32);
        using var temp = TrayIconRenderer.RenderGlyphBitmap("82", fill, ModeColors.InkFor(fill), square: true, size: 32);

        foreach (var bmp in new[] { logo, nitrousMono, nitroMono, temp })
        {
            Assert.NotNull(bmp);
            Assert.Equal(32, bmp!.Width);
            Assert.Equal(32, bmp.Height);
            Assert.True(BitmapTestHelper.CountNonTransparentPixels(bmp) > 0);
        }
    }
}
