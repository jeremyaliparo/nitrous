using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using Xunit;

namespace Nitrous.Tests;

public sealed class SetupSearchTests
{
    private static XDocument LoadSetupPage()
    {
        using var stream = typeof(SetupSearchTests).Assembly
            .GetManifestResourceStream("Nitrous.Tests.DesktopSetupPage.xaml");
        Assert.NotNull(stream);
        return XDocument.Load(stream!);
    }

    private static XElement ByName(XDocument doc, string localName, string name) =>
        Assert.Single(doc.Descendants(), e =>
            e.Name.LocalName == localName &&
            e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == name));

    private static XElement ButtonByCommand(XDocument doc, string command) =>
        Assert.Single(doc.Descendants(), e =>
            e.Name.LocalName == "Button" &&
            e.Attributes().Any(a => a.Value.Contains(command)));

    private static string? Attr(XElement e, string localName) =>
        e.Attributes().FirstOrDefault(a => a.Name.LocalName == localName)?.Value;

    [Fact]
    public void AcerServiceButtonsGateOnCanDisableRestoreWithDisabledTooltip()
    {
        var doc = LoadSetupPage();

        var disable = ButtonByCommand(doc, "DisableAcerServicesCommand");
        Assert.Equal("{Binding CanDisableAcerServices}", Attr(disable, "IsEnabled"));
        Assert.Contains(disable.Attributes(), a => a.Name.LocalName.Contains("ShowOnDisabled") && a.Value == "True");

        var restore = ButtonByCommand(doc, "RestoreAcerServicesCommand");
        Assert.Equal("{Binding CanRestoreAcerServices}", Attr(restore, "IsEnabled"));
        Assert.Contains(restore.Attributes(), a => a.Name.LocalName.Contains("ShowOnDisabled") && a.Value == "True");
    }

    [Fact]
    public void BootLogoCardStartsCollapsedAndRemoveDisabled()
    {
        var doc = LoadSetupPage();
        var card = ByName(doc, "Border", "BootLogoCard");
        Assert.Equal("Collapsed", Attr(card, "Visibility"));

        var remove = ByName(doc, "Button", "BootLogoRemoveButton");
        Assert.Equal("False", Attr(remove, "IsEnabled"));
    }

    [Fact]
    public void NavRadiosWireClickAsWellAsChecked()
    {
        var doc = LoadSetupPage();
        var radios = doc.Descendants()
            .Where(e => e.Name.LocalName == "RadioButton" && Attr(e, "GroupName") == "SetupNav")
            .ToList();
        Assert.Equal(6, radios.Count);
        Assert.All(radios, r =>
        {
            Assert.Equal("SetupNav_Checked", Attr(r, "Checked"));
            Assert.Equal("SetupNav_Click", Attr(r, "Click"));
        });
    }

    [Fact]
    public void AppRunningBoxWiresDropDownOpened()
    {
        var box = ByName(LoadSetupPage(), "ComboBox", "AppRunningBox");
        Assert.Equal("AppRunningBox_DropDownOpened", Attr(box, "DropDownOpened"));
    }

    // Every SearchIndex Title/Desc key missing from the SearchIndex (14 Titles + 26 Descs);
    // raw-English keys as passed to Loc.T in SetupPage.xaml.cs.
    private static readonly string[] SearchKeys =
    [
        "App profiles", "Boot logo", "Acer services", "Diagnostics & EC probe",
        "Global hotkeys", "Microphone guard", "Theme mode, preset & accent",
        "Font, corners & language", "UI scale & window opacity",
        "Animations & smooth scrolling", "Dashboard cards",
        "Hardware overlay (HUD) & FPS", "Toast & tray colours",
        "About, licence & privacy",
        "Battery · stops charging at 80%",
        "Power USB ports while off (10% / 20% / 30%)",
        "Drain to empty and recharge to 100%",
        "Switch scene on AC vs DC (battery)",
        "Apply a scene while a chosen app runs",
        "NVIDIA clocks, load, VRAM and power",
        "Effective clock and PawnIO package power",
        "Keep 15 min of graph history while closed",
        "Start Nitrous in the tray at sign-in",
        "Custom splash picture at power-on",
        "Disable or restore Acer OEM services",
        "Export zip bundle, EC probe, open logs",
        "Dashboard, Power Mode, Scenes, Fans, Mute, HUD, Sync",
        "Turn off keyboard backlight after inactivity",
        "Prevent Windows key opening Start",
        "Windows accessibility setting",
        "Pin capture input level & mute per mic",
        "Switch between Compact and Desktop window",
        "Dark/Light/System, presets, colours",
        "Typography, radius, °C/°F, 9 languages",
        "90–125% scale, 90–100% opacity, reset size",
        "Chart motion, scroll spring, transitions",
        "Show/hide Temperature, Power, Display, Fans",
        "Click-through overlay, 18 CPU/GPU/SYS/FPS sensors",
        "Profile toast design, position, tray icon style",
        "MIT licence, GitHub, Discord, zero telemetry"
    ];

    private static Dictionary<string, string> LoadLocale(string code)
    {
        var assembly = typeof(Nitrous.Localization.Loc).Assembly;
        using var stream = assembly.GetManifestResourceStream($"Nitrous.Localization.strings.{code}.json");
        Assert.NotNull(stream);
        var map = JsonSerializer.Deserialize<Dictionary<string, string>>(stream!);
        Assert.NotNull(map);
        return map!;
    }

    [Fact]
    public void EverySearchKeyExistsInAllLocales()
    {
        Assert.Equal(40, SearchKeys.Length);
        foreach (var code in new[] { "en", "ru", "uk", "tr", "pt", "es", "de", "fr", "id" })
        {
            var map = LoadLocale(code);
            foreach (var key in SearchKeys)
            {
                Assert.True(map.TryGetValue(key, out var value), $"{code} missing search key '{key}'");
                Assert.False(string.IsNullOrEmpty(value), $"{code} '{key}' is empty");
                if (code == "en") Assert.Equal(key, value);
            }
        }
    }
}
