using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using Nitrous.Localization;
using Nitrous.Ui.Desktop.Pages;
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

    private static readonly string[] ExtraSearchUiKeys =
    [
        "No settings match \"{0}\".",
        "Try a different term or pick a topic:",
        "Matched: {0}"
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
        var keys = SetupSearchEngine.Entries
            .SelectMany(e => new[] { e.Title, e.Desc }.Concat(e.ExtraLocalizedKeys))
            .Concat(ExtraSearchUiKeys)
            .Distinct()
            .ToArray();

        Assert.True(keys.Length >= 50, $"Expected all indexed search keys, got {keys.Length}");

        foreach (var code in new[] { "en", "ru", "uk", "tr", "pt", "es", "de", "fr", "id" })
        {
            var map = LoadLocale(code);
            foreach (var key in keys)
            {
                Assert.True(map.TryGetValue(key, out var value), $"{code} missing search key '{key}'");
                Assert.False(string.IsNullOrEmpty(value), $"{code} '{key}' is empty");
                if (code == "en") Assert.Equal(key, value);
            }
        }
    }

    [Fact]
    public void EverySearchTargetExistsInSetupPageXaml()
    {
        var doc = LoadSetupPage();
        foreach (var entry in SetupSearchEngine.Entries)
        {
            var target = doc.Descendants().SingleOrDefault(e =>
                e.Name.LocalName == "Border" &&
                e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == entry.TargetName));
            Assert.True(target is not null, $"Missing Border x:Name='{entry.TargetName}' for entry '{entry.Id}'");
        }
    }

    [Fact]
    public void EveryRelatedXamlKeyResolves()
    {
        foreach (var entry in SetupSearchEngine.Entries)
        {
            Assert.NotEmpty(entry.RelatedXamlKeys);
            foreach (var key in entry.RelatedXamlKeys)
            {
                Assert.True(XamlKeys.TryGet(key, out var source), $"Entry '{entry.Id}' references missing XamlKey '{key}'");
                Assert.False(string.IsNullOrWhiteSpace(source), $"Entry '{entry.Id}' XamlKey '{key}' is empty");
            }
        }
    }

    [Fact]
    public void Search_Sections_RanksThemeSurfacesFirst_AndIncludesDashboardCards()
    {
        Loc.UseLanguage("en");
        var hits = SetupSearchEngine.Search("sections");
        Assert.Equal(["theme_surfaces", "dashboard_cards"], hits.Select(h => h.Entry.Id).ToArray());
    }

    [Fact]
    public void Search_ShortAndFuzzyQueries_DoNotReturnNoisyMatches()
    {
        Loc.UseLanguage("en");

        var sectHits = SetupSearchEngine.Search("sect").Select(h => h.Entry.Id).ToArray();
        Assert.Contains("theme_surfaces", sectHits);
        Assert.DoesNotContain("backlight_brightness", sectHits);

        var secHits = SetupSearchEngine.Search("sec").Select(h => h.Entry.Id).ToArray();
        Assert.DoesNotContain("mic_guard", secHits);
        Assert.DoesNotContain("hardware_hud", secHits);
    }

    [Fact]
    public void ComputeTargetScrollOffset_KeepsHeaderVisibleWhenTargetFits()
    {
        Assert.Equal(0, SetupPage.ComputeTargetScrollOffset(targetTop: 240, targetHeight: 50, viewportHeight: 700, currentOffset: 0));
        Assert.Equal(0, SetupPage.ComputeTargetScrollOffset(targetTop: 240, targetHeight: 50, viewportHeight: 0, currentOffset: 100));
        Assert.Equal(200, SetupPage.ComputeTargetScrollOffset(targetTop: 400, targetHeight: 80, viewportHeight: 400, currentOffset: 200));
        Assert.Equal(720, SetupPage.ComputeTargetScrollOffset(targetTop: 800, targetHeight: 80, viewportHeight: 400, currentOffset: 0));
    }

    [Fact]
    public void Search_MissingSettingsAreNowIndexed()
    {
        Loc.UseLanguage("en");
        Assert.Equal("show_scrollbars", SetupSearchEngine.Search("scrollbars")[0].Entry.Id);
        Assert.Equal("battery_health", SetupSearchEngine.Search("battery health")[0].Entry.Id);
        Assert.Equal("backlight_brightness", SetupSearchEngine.Search("backlight brightness")[0].Entry.Id);
        Assert.Contains(SetupSearchEngine.Search("startup brightness"), h => h.Entry.Id == "backlight_brightness");
        Assert.Equal("pulse_with_sound", SetupSearchEngine.Search("pulse with sound")[0].Entry.Id);
        Assert.Contains(SetupSearchEngine.Search("vibe"), h => h.Entry.Id == "pulse_with_sound");
    }

    [Fact]
    public void Search_ChargeOnce_SurfacesMatchedDetail()
    {
        Loc.UseLanguage("en");
        var hits = SetupSearchEngine.Search("charge once");
        Assert.NotEmpty(hits);
        Assert.Equal("charge_limit", hits[0].Entry.Id);
        Assert.Equal("Charge to 100% once", hits[0].MatchedDetail);

        var percentHits = SetupSearchEngine.Search("100%");
        Assert.Contains(percentHits, h => h.Entry.Id == "charge_limit");
        Assert.Contains(percentHits, h => h.Entry.Id == "battery_calibration");
    }

    [Theory]
    [InlineData("battery 80", "charge_limit")]
    [InlineData("usb off", "usb_charging")]
    [InlineData("tray temp", "toast_tray")]
    [InlineData("theme dark", "theme_mode")]
    [InlineData("1% low", "hardware_hud")]
    [InlineData("frame time", "hardware_hud")]
    [InlineData("window size", "window_scale_opacity")]
    [InlineData("autoswitch", "auto_switch")]
    [InlineData("auto off", "backlight_timeout")]
    [InlineData("winkey", "win_key_lock")]
    public void Search_MultiWordAndCompoundQueriesMatch(string query, string expectedId)
    {
        Loc.UseLanguage("en");
        var hits = SetupSearchEngine.Search(query);
        Assert.Contains(hits, h => h.Entry.Id == expectedId);
    }

    [Theory]
    [InlineData("color", "theme_mode")]
    [InlineData("colors", "toast_tray")]
    [InlineData("license", "about")]
    [InlineData("behavior", "backlight_timeout")]
    public void Search_UkUsSpellingVariantsMatch(string query, string expectedId)
    {
        Loc.UseLanguage("en");
        var hits = SetupSearchEngine.Search(query);
        Assert.Contains(hits, h => h.Entry.Id == expectedId);
    }

    [Theory]
    [InlineData("batery", "battery_health")]
    [InlineData("scrolbar", "show_scrollbars")]
    [InlineData("sectinos", "theme_surfaces")]
    [InlineData("hotky", "global_hotkeys")]
    [InlineData("calibraton", "battery_calibration")]
    [InlineData("overaly", "hardware_hud")]
    public void Search_FuzzyTypoToleranceMatches(string query, string expectedId)
    {
        Loc.UseLanguage("en");
        var hits = SetupSearchEngine.Search(query);
        Assert.Contains(hits, h => h.Entry.Id == expectedId);
    }

    [Fact]
    public void Search_ShortNoiseReturnsNoMatches()
    {
        Loc.UseLanguage("en");
        Assert.Empty(SetupSearchEngine.Search("zzz"));
        Assert.Empty(SetupSearchEngine.Search("   "));
        Assert.Empty(SetupSearchEngine.Search(""));
    }

    [Fact]
    public void Search_MatchesBothLocalizedAndEnglishQueries()
    {
        try
        {
            Loc.UseLanguage("de");
            Assert.Equal("theme_surfaces", SetupSearchEngine.Search("Abschnitte")[0].Entry.Id);
            Assert.Equal("theme_surfaces", SetupSearchEngine.Search("sections")[0].Entry.Id);
            Assert.Contains(SetupSearchEngine.Search("Scrollbalken"), h => h.Entry.Id == "show_scrollbars");
            Assert.Contains(SetupSearchEngine.Search("scrollbars"), h => h.Entry.Id == "show_scrollbars");

            Loc.UseLanguage("ru");
            Assert.Equal("theme_surfaces", SetupSearchEngine.Search("Разделы")[0].Entry.Id);
            Assert.Equal("theme_surfaces", SetupSearchEngine.Search("sections")[0].Entry.Id);
        }
        finally
        {
            Loc.UseLanguage("en");
        }
    }

    [Fact]
    public void FindHighlightSpans_ReturnsMergedNonOverlappingSpans()
    {
        var spans = SetupSearchEngine.FindHighlightSpans("Theme mode, preset & accent colours", "color accent");
        Assert.Equal(2, spans.Count);
        Assert.Equal("accent", "Theme mode, preset & accent colours".Substring(spans[0].Start, spans[0].Length));
        Assert.Equal("colours", "Theme mode, preset & accent colours".Substring(spans[1].Start, spans[1].Length));

        // Verify strictly non-overlapping and sorted.
        for (var i = 1; i < spans.Count; i++)
            Assert.True(spans[i].Start > spans[i - 1].Start + spans[i - 1].Length - 1);
    }
}
