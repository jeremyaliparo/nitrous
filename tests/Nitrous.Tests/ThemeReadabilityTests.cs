using System;
using System.Windows.Media;
using Nitrous.Ui.Theme;
using Xunit;
using Color = System.Windows.Media.Color;

namespace Nitrous.Tests;

public sealed class ThemeReadabilityTests
{
    private static Color Get(System.Windows.ResourceDictionary dict, string key) =>
        Assert.IsType<SolidColorBrush>(dict[key]).Color;

    private static double Contrast(Color a, Color b)
    {
        var la = ThemePalette.Luminance(a);
        var lb = ThemePalette.Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static System.Windows.ResourceDictionary Build(bool light) =>
        ThemePalette.Build(
            ThemePalette.Parse("#B388FF"),
            light ? ThemePalette.ThemeSurface.Paper : ThemePalette.ThemeSurface.Midnight,
            ThemePalette.ThemeCard.Default,
            light);

    // M23.1: the Quiet dot must not be near-white on a light surface.
    [Fact]
    public void QuietModeBrush_ContrastOnDesktopBgBothThemes()
    {
        var light = Build(light: true);
        Assert.Equal(ThemePalette.Parse("#64748B"), Get(light, "QuietModeBrush"));
        Assert.True(Contrast(Get(light, "QuietModeBrush"), Get(light, "DesktopBgBrush")) >= 3.0,
            $"light Quiet contrast was {Contrast(Get(light, "QuietModeBrush"), Get(light, "DesktopBgBrush")):0.00}");
        Assert.True(Contrast(Get(light, "QuietModeBrush"), Colors.White) >= 4.5);

        var dark = Build(light: false);
        Assert.Equal(ThemePalette.Parse("#E2E8F0"), Get(dark, "QuietModeBrush"));
        Assert.True(Contrast(Get(dark, "QuietModeBrush"), Get(dark, "DesktopBgBrush")) >= 4.5,
            $"dark Quiet contrast was {Contrast(Get(dark, "QuietModeBrush"), Get(dark, "DesktopBgBrush")):0.00}");
    }

    // M23.2a: lid-badge foreground is the better-contrasting ink for the badge colour itself.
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
        Assert.True(Contrast(fg, bg) >= Contrast(other, bg),
            $"for {hex}: chosen {ThemePalette.Hex(fg)} contrast {Contrast(fg, bg):0.00} < other {Contrast(other, bg):0.00}");
    }

    // M23.2b: raw colour-button colours are pulled into the readable luminance window per mode.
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
        Assert.True(Contrast(lightLabel, Colors.White) >= 4.5,
            $"light label for {hex} ({ThemePalette.Hex(lightLabel)}) contrast was {Contrast(lightLabel, Colors.White):0.00}");

        var darkLabel = ThemePalette.ReadableLabel(raw, light: false);
        Assert.True(Contrast(darkLabel, Colors.Black) >= 4.0,
            $"dark label for {hex} ({ThemePalette.Hex(darkLabel)}) contrast was {Contrast(darkLabel, Colors.Black):0.00}");
    }

    // M23.3: DisplayAccent's clamp (ResolveAccent is the same formula with an explicit mode).
    [Fact]
    public void ResolveAccent_ClampsCustomAccentIntoDisplayWindow()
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

        // A custom hex resolves as itself before clamping.
        Assert.Equal(
            ThemePalette.ClampLuminance(ThemePalette.Parse("#FF8A3D"), darkDisplay.AccentMin, darkDisplay.AccentMax),
            ThemeManager.ResolveAccent("#FF8A3D", light: false));
    }
}
