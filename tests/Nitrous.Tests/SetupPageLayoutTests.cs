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
