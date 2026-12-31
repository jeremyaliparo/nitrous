using System;
using System.Linq;
using System.Xml.Linq;
using Nitrous.Ui;
using Nitrous.Ui.Desktop.Pages;
using Xunit;

namespace Nitrous.Tests;

public sealed class SetupPageLayoutTests
{
    // --- HUD preview helpers ---

    [Fact]
    public void HudTempSampleHonoursUnit()
    {
        Assert.Equal("82\u00b0C", SetupPage.HudTempSample(82, fahrenheit: false));
        Assert.Equal("180\u00b0F", SetupPage.HudTempSample(82, fahrenheit: true));
    }

    [Fact]
    public void HudValueColorUsesThermalThresholds()
    {
        var palette = MonitorOverlayPreferences.ResolveThemePalette(OverlayThemeMode.Dark, 85);

        Assert.Equal(palette.Danger, SetupPage.HudValueColor("cpu_temp", palette, true, 90, 0));
        Assert.Equal(palette.Warn, SetupPage.HudValueColor("cpu_temp", palette, true, 80, 0));
        Assert.Equal(palette.TextPrimary, SetupPage.HudValueColor("cpu_temp", palette, true, 60, 0));
        Assert.Equal(palette.TextPrimary, SetupPage.HudValueColor("cpu_temp", palette, false, 90, 0));

        Assert.Equal(palette.Danger, SetupPage.HudValueColor("cpu_load", palette, true, 0, 96));
        Assert.Equal(palette.Warn, SetupPage.HudValueColor("gpu_load", palette, true, 0, 85));
        Assert.Equal(palette.TextPrimary, SetupPage.HudValueColor("cpu_load", palette, true, 0, 50));

        Assert.Equal(palette.TextPrimary, SetupPage.HudValueColor("battery", palette, true, 90, 99));
    }

    [Theory]
    [InlineData("Top left", System.Windows.HorizontalAlignment.Left, System.Windows.VerticalAlignment.Top)]
    [InlineData("Top centre", System.Windows.HorizontalAlignment.Center, System.Windows.VerticalAlignment.Top)]
    [InlineData("Top right", System.Windows.HorizontalAlignment.Right, System.Windows.VerticalAlignment.Top)]
    [InlineData("Bottom left", System.Windows.HorizontalAlignment.Left, System.Windows.VerticalAlignment.Bottom)]
    [InlineData("Bottom centre", System.Windows.HorizontalAlignment.Center, System.Windows.VerticalAlignment.Bottom)]
    [InlineData("Bottom right", System.Windows.HorizontalAlignment.Right, System.Windows.VerticalAlignment.Bottom)]
    public void ComputeHudPreviewLayoutMapsAllPositionsWhenFitting(
        string position,
        System.Windows.HorizontalAlignment expectedH,
        System.Windows.VerticalAlignment expectedV)
    {
        var result = SetupPage.ComputeHudPreviewLayout(
            logicalW: 400,
            logicalH: 32,
            viewportWidth: 620,
            layout: OverlayLayout.Horizontal,
            position: position,
            actualSizeMode: false);

        Assert.False(result.Overflows);
        Assert.False(result.NeedsHScroll);
        Assert.False(result.NeedsVScroll);
        Assert.Equal(1.0, result.ScaleFactor, 3);
        Assert.Equal(400.0, result.DisplayWidth, 3);
        Assert.Equal(32.0, result.DisplayHeight, 3);
        Assert.Equal(84.0, result.ViewportHeight, 3);
        Assert.Equal(expectedH, result.HorizontalAlign);
        Assert.Equal(expectedV, result.VerticalAlign);
    }

    [Fact]
    public void ComputeHudPreviewLayoutHandlesHorizontalOverflowFitAndActualSize()
    {
        var fit = SetupPage.ComputeHudPreviewLayout(
            logicalW: 1140,
            logicalH: 30,
            viewportWidth: 620,
            layout: OverlayLayout.Horizontal,
            position: "Bottom right",
            actualSizeMode: false);

        Assert.True(fit.Overflows);
        Assert.False(fit.NeedsHScroll);
        Assert.False(fit.NeedsVScroll);
        Assert.True(fit.ScaleFactor < 1.0);
        Assert.Equal(600.0, fit.DisplayWidth, 1);
        Assert.Equal(System.Windows.HorizontalAlignment.Right, fit.HorizontalAlign);
        Assert.Equal(System.Windows.VerticalAlignment.Bottom, fit.VerticalAlign);

        var actual = SetupPage.ComputeHudPreviewLayout(
            logicalW: 1140,
            logicalH: 30,
            viewportWidth: 620,
            layout: OverlayLayout.Horizontal,
            position: "Bottom right",
            actualSizeMode: true);

        Assert.True(actual.Overflows);
        Assert.True(actual.NeedsHScroll);
        Assert.False(actual.NeedsVScroll);
        Assert.Equal(1.0, actual.ScaleFactor, 3);
        Assert.Equal(1140.0, actual.DisplayWidth, 1);
        Assert.Equal(System.Windows.HorizontalAlignment.Left, actual.HorizontalAlign);
        Assert.Equal(System.Windows.VerticalAlignment.Bottom, actual.VerticalAlign);
    }

    [Fact]
    public void ComputeHudPreviewLayoutCompensatesForHostScale()
    {
        var fitting = SetupPage.ComputeHudPreviewLayout(
            logicalW: 550,
            logicalH: 28,
            viewportWidth: 492,
            layout: OverlayLayout.Horizontal,
            position: "Top left",
            actualSizeMode: false,
            hostScale: 1.25);

        Assert.False(fitting.Overflows);
        Assert.Equal(1.0, fitting.ScaleFactor, 3);
        Assert.Equal(440.0, fitting.DisplayWidth, 2);
        Assert.Equal(22.4, fitting.DisplayHeight, 2);

        var overflow = SetupPage.ComputeHudPreviewLayout(
            logicalW: 1141,
            logicalH: 26,
            viewportWidth: 492,
            layout: OverlayLayout.Horizontal,
            position: "Top left",
            actualSizeMode: false,
            hostScale: 1.25);

        Assert.True(overflow.Overflows);
        Assert.Equal(472.0, overflow.DisplayWidth, 1);
        Assert.Equal(52, (int)Math.Round(overflow.ScaleFactor * 100));
    }

    [Fact]
    public void ComputeHudPreviewLayoutCapsVerticalViewportAndHandlesOverflow()
    {
        var fit = SetupPage.ComputeHudPreviewLayout(
            logicalW: 200,
            logicalH: 430,
            viewportWidth: 620,
            layout: OverlayLayout.Vertical,
            position: "Top right",
            actualSizeMode: false);

        Assert.Equal(232.0, fit.ViewportHeight, 3);
        Assert.True(fit.Overflows);
        Assert.False(fit.NeedsHScroll);
        Assert.False(fit.NeedsVScroll);
        Assert.True(fit.ScaleFactor < 1.0);
        Assert.Equal(212.0, fit.DisplayHeight, 1);
        Assert.Equal(System.Windows.HorizontalAlignment.Right, fit.HorizontalAlign);
        Assert.Equal(System.Windows.VerticalAlignment.Top, fit.VerticalAlign);

        var actual = SetupPage.ComputeHudPreviewLayout(
            logicalW: 200,
            logicalH: 430,
            viewportWidth: 620,
            layout: OverlayLayout.Vertical,
            position: "Top right",
            actualSizeMode: true);

        Assert.True(actual.NeedsVScroll);
        Assert.False(actual.NeedsHScroll);
        Assert.Equal(1.0, actual.ScaleFactor, 3);
        Assert.Equal(System.Windows.HorizontalAlignment.Right, actual.HorizontalAlign);
        Assert.Equal(System.Windows.VerticalAlignment.Top, actual.VerticalAlign);
    }

    // --- Toast preview helpers ---

    [Theory]
    [InlineData("Bottom centre", System.Windows.HorizontalAlignment.Center, System.Windows.VerticalAlignment.Bottom, false)]
    [InlineData("Top centre", System.Windows.HorizontalAlignment.Center, System.Windows.VerticalAlignment.Top, true)]
    [InlineData("Bottom right", System.Windows.HorizontalAlignment.Right, System.Windows.VerticalAlignment.Bottom, false)]
    [InlineData("Bottom left", System.Windows.HorizontalAlignment.Left, System.Windows.VerticalAlignment.Bottom, false)]
    public void ComputeToastPreviewLayoutMapsAllPositions(
        string position,
        System.Windows.HorizontalAlignment expectedH,
        System.Windows.VerticalAlignment expectedV,
        bool expectedSlideFromTop)
    {
        var result = SetupPage.ComputeToastPreviewLayout(
            UiPreferences.ToastDesign.Card,
            100,
            position,
            stageWidth: 340,
            stageHeight: 74,
            hostScale: 1.0);

        Assert.Equal(expectedH, result.HorizontalAlign);
        Assert.Equal(expectedV, result.VerticalAlign);
        Assert.Equal(expectedSlideFromTop, result.SlideFromTop);
        Assert.True(result.DisplayWidth > 0 && result.DisplayHeight > 0);
    }

    [Fact]
    public void ComputeToastPreviewLayoutScalesByDesignSizeHostScaleAndFit()
    {
        var small = SetupPage.ComputeToastPreviewLayout(UiPreferences.ToastDesign.Card, 80, "Bottom centre", 400, 100);
        var medium = SetupPage.ComputeToastPreviewLayout(UiPreferences.ToastDesign.Card, 100, "Bottom centre", 400, 100);
        var large = SetupPage.ComputeToastPreviewLayout(UiPreferences.ToastDesign.Card, 120, "Bottom centre", 400, 100);
        Assert.True(small.DisplayWidth < medium.DisplayWidth && medium.DisplayWidth < large.DisplayWidth);

        var minimal = SetupPage.ComputeToastPreviewLayout(UiPreferences.ToastDesign.Minimal, 100, "Bottom centre", 400, 100);
        var compact = SetupPage.ComputeToastPreviewLayout(UiPreferences.ToastDesign.Compact, 100, "Bottom centre", 400, 100);
        Assert.True(minimal.DisplayWidth < compact.DisplayWidth && compact.DisplayWidth < medium.DisplayWidth);

        var scaled = SetupPage.ComputeToastPreviewLayout(UiPreferences.ToastDesign.Card, 100, "Bottom centre", 400, 100, hostScale: 1.25);
        Assert.Equal(medium.DisplayWidth / 1.25, scaled.DisplayWidth, 2);
        Assert.Equal(medium.DisplayHeight / 1.25, scaled.DisplayHeight, 2);

        var cramped = SetupPage.ComputeToastPreviewLayout(UiPreferences.ToastDesign.Card, 120, "Bottom centre", 100, 40);
        Assert.True(cramped.DisplayWidth <= 100.01);
        Assert.True(cramped.DisplayHeight <= 40.01);
    }

    // --- High-value untyped XAML contracts ---

    [Theory]
    [InlineData("Nitrous.Tests.DesktopDashboard.xaml")]
    [InlineData("Nitrous.Tests.DesktopSetupPage.xaml")]
    public void BatteryHealthProgressBar_UsesOneWayBinding(string resource)
    {
        var doc = EmbeddedXaml.Load(resource);
        var bar = Assert.Single(doc.Descendants(), e =>
            e.Name.LocalName == "ProgressBar" &&
            EmbeddedXaml.Attr(e, "Value").Contains("BatteryHealthPercent", StringComparison.Ordinal));
        var value = EmbeddedXaml.Attr(bar, "Value");
        Assert.Matches(@"Mode\s*=\s*OneWay", value);
    }

    [Fact]
    public void AutoSwitchCombosHaveDistinctAcDcTags()
    {
        var doc = EmbeddedXaml.LoadSetupPage();
        Assert.Equal("1", EmbeddedXaml.Attr(EmbeddedXaml.ByName(doc, "ComboBox", "AutoSwitchAcSceneBox"), "Tag"));
        Assert.Equal("0", EmbeddedXaml.Attr(EmbeddedXaml.ByName(doc, "ComboBox", "AutoSwitchDcSceneBox"), "Tag"));
    }

    [Fact]
    public void UsbChargingAndKeyboardTimeoutShowTooltipWhenDisabled()
    {
        var doc = EmbeddedXaml.LoadSetupPage();
        foreach (var (local, name) in new[] { ("CheckBox", "TogUsbCharging"), ("ComboBox", "KeyboardTimeoutBox") })
        {
            var control = EmbeddedXaml.ByName(doc, local, name);
            Assert.Contains(control.Attributes(), a =>
                a.Name.LocalName.Contains("ShowOnDisabled") && a.Value == "True");
        }
    }

    [Fact]
    public void ChargeLimitInitialTextIsNotHardcodedEnglish()
    {
        var doc = EmbeddedXaml.LoadSetupPage();
        Assert.NotEqual("Off", EmbeddedXaml.Attr(EmbeddedXaml.ByName(doc, "Run", "SetupChargeLimitRun"), "Text"));
    }
}
