using System;
using System.Linq;
using System.Xml.Linq;
using Nitrous.Ui;
using Nitrous.Ui.Desktop;
using Nitrous.Ui.Desktop.Pages;
using Xunit;

namespace Nitrous.Tests;

public sealed class SetupPageLayoutTests
{
    private static XDocument LoadSetupPage()
    {
        using var stream = typeof(SetupPageLayoutTests).Assembly
            .GetManifestResourceStream("Nitrous.Tests.DesktopSetupPage.xaml");
        Assert.NotNull(stream);
        return XDocument.Load(stream!);
    }

    private static XDocument LoadDesktop()
    {
        using var stream = typeof(SetupPageLayoutTests).Assembly
            .GetManifestResourceStream("Nitrous.Tests.DesktopDashboard.xaml");
        Assert.NotNull(stream);
        return XDocument.Load(stream!);
    }

    private static XDocument LoadCompact()
    {
        using var stream = typeof(SetupPageLayoutTests).Assembly
            .GetManifestResourceStream("Nitrous.Tests.NitrousDashboard.xaml");
        Assert.NotNull(stream);
        return XDocument.Load(stream!);
    }

    private static XElement ByName(XDocument doc, string localName, string name) =>
        Assert.Single(doc.Descendants(), e =>
            e.Name.LocalName == localName &&
            e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == name));

    private static string? Attr(XElement e, string localName) =>
        e.Attributes().FirstOrDefault(a => a.Name.LocalName == localName)?.Value;

    private static string? GridColumn(XElement e) =>
        e.Attributes().FirstOrDefault(a =>
            a.Name.LocalName == "Column" || a.Name.LocalName.EndsWith(".Column"))?.Value;

    private static void AssertTwoColumnGrid(XElement grid)
    {
        Assert.Equal("Grid", grid.Name.LocalName);
        var defs = grid.Elements().Where(c => c.Name.LocalName == "Grid.ColumnDefinitions").ToList();
        Assert.Single(defs);
        var cols = defs[0].Elements().Where(c => c.Name.LocalName == "ColumnDefinition").ToList();
        Assert.Equal(2, cols.Count);
        Assert.Equal("*", Attr(cols[0], "Width"));
        Assert.Equal("Auto", Attr(cols[1], "Width"));
    }

    // --- L13a: slide index follows XAML tab order (Sound before Theme) ---

    [Theory]
    [InlineData("power", 0)]
    [InlineData("system", 1)]
    [InlineData("keys", 2)]
    [InlineData("sound", 3)]
    [InlineData("theme", 4)]
    [InlineData("about", 5)]
    [InlineData("other", 5)]
    public void CategorySlideIndexMatchesTabOrder(string category, int expected) =>
        Assert.Equal(expected, SetupPage.CategorySlideIndex(category));

    // --- M22: HUD preview helpers ---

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
        // Under DesktopScaleBase (1.25), a 550px overlay fits inside a 492px pre-transform viewport
        // (availW = 472, effective on-screen space = 472 * 1.25 = 590px).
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

        // An 1141px overlay inside a 492px pre-transform viewport (availW = 472 -> 590px on screen)
        // reports ~51.7% (not 41%) and fills the entire available width cleanly.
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

    [Fact]
    public void HudPreviewElementsExistInDesktopSetupPage()
    {
        var doc = LoadSetupPage();
        _ = ByName(doc, "Border", "HudPreviewFrame");
        _ = ByName(doc, "Grid", "HudPreviewViewport");
        _ = ByName(doc, "ScrollViewer", "HudPreviewScroller");
        _ = ByName(doc, "Image", "HudPreviewImage");
        _ = ByName(doc, "TextBlock", "HudPreviewMetaText");
        _ = ByName(doc, "Button", "HudPreviewZoomBtn");
        _ = ByName(doc, "Button", "HudPreviewBackdropBtn");
    }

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

    [Fact]
    public void ToastPreviewElementsExistInDesktopSetupPage()
    {
        var doc = LoadSetupPage();
        _ = ByName(doc, "Border", "ToastPreviewFrame");
        _ = ByName(doc, "Grid", "ToastPreviewViewport");
        _ = ByName(doc, "Image", "ToastPreviewImage");
        _ = ByName(doc, "Image", "TrayPreviewIcon1");
        _ = ByName(doc, "Image", "TrayPreviewIcon2");
        _ = ByName(doc, "TextBlock", "ToastPreviewMetaText");
        _ = ByName(doc, "Button", "ToastPreviewBackdropBtn");
    }

    // --- L13d: live normal window size ---

    [Fact]
    public void ResolveNormalSizePrefersLiveNormalBounds()
    {
        Assert.Equal((1400, 900), DesktopDashboard.ResolveNormalSize(true, 1400, 900, 1200, 800, 1280, 820));
    }

    [Fact]
    public void ResolveNormalSizeUsesRestoreBoundsWhenMaximised()
    {
        Assert.Equal((1200, 800), DesktopDashboard.ResolveNormalSize(false, 1920, 1080, 1200, 800, 1280, 820));
    }

    [Fact]
    public void ResolveNormalSizeFallsBackToSaved()
    {
        Assert.Equal((1280, 820), DesktopDashboard.ResolveNormalSize(false, 1920, 1080, double.NaN, 0, 1280, 820));
        Assert.Equal((1200, 800), DesktopDashboard.ResolveNormalSize(true, double.NaN, double.NaN, 1200, 800, 1280, 820));
    }

    // --- M20: two-column rows ---

    [Fact]
    public void AllHotkeyRowsAreTwoColumn()
    {
        var doc = LoadSetupPage();
        var boxes = doc.Descendants().Where(e => e.Name.LocalName == "HotkeyCaptureBox").ToList();
        Assert.Equal(11, boxes.Count);
        Assert.All(boxes, box =>
        {
            Assert.Equal("1", GridColumn(box));
            AssertTwoColumnGrid(box.Parent!);
        });
    }

    [Fact]
    public void CalibrationWarningAndFooterAreTwoColumn()
    {
        var doc = LoadSetupPage();

        var status = ByName(doc, "TextBlock", "BatteryCalibrationStatus");
        Assert.Equal("0", GridColumn(status));
        AssertTwoColumnGrid(status.Parent!);

        var button = ByName(doc, "Button", "BatteryCalibrationButton");
        Assert.Equal("1", GridColumn(button));

        var warnText = Assert.Single(doc.Descendants(), e =>
            e.Name.LocalName == "TextBlock" &&
            (Attr(e, "Text") ?? "").Contains("S0772"));
        Assert.Equal("0", GridColumn(warnText));
        AssertTwoColumnGrid(warnText.Parent!);
    }

    [Fact]
    public void AcerServicesFooterAndFirmwareRowsAreTwoColumn()
    {
        var doc = LoadSetupPage();

        var services = Assert.Single(doc.Descendants(), e =>
            e.Name.LocalName == "StackPanel" && GridColumn(e) == "1" &&
            e.Descendants().Any(d => (Attr(d, "Command") ?? "").Contains("DisableAcerServicesCommand")));
        AssertTwoColumnGrid(services.Parent!);

        foreach (var name in new[] { "KeyboardBrightnessBox", "TogBrightnessSync" })
        {
            var control = doc.Descendants().Single(e =>
                e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == name));
            Assert.Equal("1", GridColumn(control));
            AssertTwoColumnGrid(control.Parent!);
        }
    }

    // --- M21/M22: named LIGHT PAGE hotkey rows start collapsed; ShowOnDisabled ---

    [Fact]
    public void LightHotkeyRowsExistAndStartCollapsed()
    {
        var doc = LoadSetupPage();
        foreach (var name in new[] { "HotkeyScreenSyncRow", "HotkeySoundSyncRow", "HotkeyNextEffectRow" })
        {
            var row = ByName(doc, "Grid", name);
            Assert.Equal("Collapsed", Attr(row, "Visibility"));
        }
    }

    [Fact]
    public void UsbChargingAndKeyboardTimeoutShowTooltipWhenDisabled()
    {
        var doc = LoadSetupPage();
        foreach (var (local, name) in new[] { ("CheckBox", "TogUsbCharging"), ("ComboBox", "KeyboardTimeoutBox") })
        {
            var control = ByName(doc, local, name);
            Assert.Contains(control.Attributes(), a =>
                a.Name.LocalName.Contains("ShowOnDisabled") && a.Value == "True");
        }
    }

    // --- L12 ---

    [Fact]
    public void BatteryCalibrationCardStartsCollapsed()
    {
        var doc = LoadSetupPage();
        Assert.Equal("Collapsed", Attr(ByName(doc, "Border", "BatteryCalibrationCard"), "Visibility"));
    }

    [Fact]
    public void BatteryCyclesChipCollapsesWhenEmpty()
    {
        var doc = LoadSetupPage();
        var chip = ByName(doc, "Border", "BatteryCyclesChip");
        var trigger = Assert.Single(chip.Descendants(), e => e.Name.LocalName == "DataTrigger");
        Assert.Contains("BatteryCyclesValue", Attr(trigger, "Binding") ?? "");
        Assert.Contains(trigger.Descendants(), s =>
            s.Name.LocalName == "Setter" &&
            Attr(s, "Property") == "Visibility" &&
            Attr(s, "Value") == "Collapsed");
        _ = ByName(doc, "TextBlock", "BatteryCyclesValue");
    }

    [Fact]
    public void BootLogoMonogramExists()
    {
        var doc = LoadSetupPage();
        _ = ByName(doc, "TextBlock", "BootLogoMonogram");
        _ = ByName(doc, "Image", "BootLogoPreview");
    }

    [Fact]
    public void CoolBoostDividerIsNamed()
    {
        _ = ByName(LoadDesktop(), "Border", "DashCoolBoostDivider");
    }

    // --- L13b/c ---

    [Fact]
    public void SearchBoxEscapeClearsViaPreviewKeyDown()
    {
        var doc = LoadSetupPage();
        Assert.Equal("SetupSearchBox_PreviewKeyDown", Attr(ByName(doc, "TextBox", "SetupSearchBox"), "PreviewKeyDown"));
    }

    [Fact]
    public void ChargeLimitInitialTextIsNotHardcodedEnglish()
    {
        var doc = LoadSetupPage();
        Assert.NotEqual("Off", Attr(ByName(doc, "Run", "SetupChargeLimitRun"), "Text"));
    }

    [Fact]
    public void DesktopSetupChargeOnceButtonIsBoundAndVisibleOnlyWithChargeLimit()
    {
        var doc = LoadSetupPage();
        var button = ByName(doc, "Button", "ChargeOnceButton");
        Assert.Equal("{Binding ChargeOnceButtonText}", Attr(button, "Content"));
        Assert.Equal("{Binding ChargeOnceToolTip}", Attr(button, "ToolTip"));
        Assert.Equal("ChargeOnce_Click", Attr(button, "Click"));

        var wrapper = button.Parent;
        Assert.NotNull(wrapper);
        Assert.Equal("StackPanel", wrapper!.Name.LocalName);
        var visibility = Attr(wrapper, "Visibility") ?? "";
        Assert.Contains("ChargeLimit", visibility);
        Assert.Contains("BoolToVis", visibility);
    }

    [Fact]
    public void DesktopDashboardChargeOnceButtonIsBoundInsideBatteryCard()
    {
        var doc = LoadDesktop();
        var button = ByName(doc, "Button", "DashChargeOnceButton");
        Assert.Equal("{Binding ChargeOnceButtonText}", Attr(button, "Content"));
        Assert.Equal("{Binding ChargeOnceToolTip}", Attr(button, "ToolTip"));
        Assert.Equal("ChargeOnce_Click", Attr(button, "Click"));
        Assert.Contains("ChargeLimit", Attr(button, "Visibility") ?? "");
        Assert.Contains("BoolToVis", Attr(button, "Visibility") ?? "");

        // Shares the bottom row with the existing go-to-battery button.
        Assert.NotNull(button.Parent);
        Assert.Contains(button.Parent!.Descendants(),
            e => e.Name.LocalName == "Button" && Attr(e, "Click") == "GotoBattery_Click");
    }

    [Fact]
    public void CompactChargeOnceButtonIsBoundAndVisibleOnlyWithChargeLimit()
    {
        var doc = LoadCompact();
        var button = ByName(doc, "Button", "ChargeOnceButton");
        Assert.Equal("{Binding ChargeOnceButtonText}", Attr(button, "Content"));
        Assert.Equal("{Binding ChargeOnceToolTip}", Attr(button, "ToolTip"));
        Assert.Equal("ChargeOnce_Click", Attr(button, "Click"));

        var wrapper = button.Parent;
        Assert.NotNull(wrapper);
        Assert.Equal("StackPanel", wrapper!.Name.LocalName);
        var visibility = Attr(wrapper, "Visibility") ?? "";
        Assert.Contains("ChargeLimit", visibility);
        Assert.Contains("BoolToVis", visibility);
    }

    [Fact]
    public void AutoSwitchPill_UsesOneTextBlockForBaselineAlignment()
    {
        var doc = LoadSetupPage();
        var run = ByName(doc, "Run", "SetupChargeLimitRun");
        Assert.Equal("TextBlock", run.Parent!.Name.LocalName);
        var runs = run.Parent!.Elements().Where(e => e.Name.LocalName == "Run").ToList();
        Assert.Equal(3, runs.Count);
    }
}
