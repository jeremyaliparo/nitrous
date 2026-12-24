using System.Xml.Linq;
using Nitrous.Localization;
using Xunit;

namespace Nitrous.Tests;

public sealed class TrayTelemetryHistoryUiTests
{
    private static XDocument Load(string resource)
    {
        using var stream = typeof(TrayTelemetryHistoryUiTests).Assembly.GetManifestResourceStream(resource);
        Assert.NotNull(stream);
        return XDocument.Load(stream!);
    }

    private static List<XElement> TrayHistoryBoxes(XDocument doc) =>
        doc.Descendants()
            .Where(e => e.Name.LocalName == "CheckBox" &&
                        ((string?)e.Attribute("IsChecked") ?? "").Contains("TrayTelemetryHistory"))
            .ToList();

    [Theory]
    [InlineData("Nitrous.Tests.NitrousDashboard.xaml")]
    [InlineData("Nitrous.Tests.DesktopSetupPage.xaml")]
    public void TrayTelemetryHistoryToggleAppearsExactlyOnce(string resource)
    {
        var doc = Load(resource);
        Assert.Single(TrayHistoryBoxes(doc));
    }

    [Fact]
    public void CompactToggleIsNamed()
    {
        var doc = Load("Nitrous.Tests.NitrousDashboard.xaml");
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        Assert.Single(doc.Descendants(), e =>
            e.Name.LocalName == "CheckBox" &&
            (string?)e.Attribute(xaml + "Name") == "TogTrayTelemetryHistory");
    }

    [Theory]
    [InlineData("S0672", "Tray telemetry history")]
    [InlineData("S0673", "Keeps the last 15 minutes of graph history while the dashboard is closed. Samples every 2 s in the tray and never wakes a sleeping dGPU.")]
    public void LocalizationKeysResolve(string id, string expected)
    {
        var text = Loc.X(id);
        Assert.False(string.IsNullOrWhiteSpace(text));
        Assert.NotEqual(id, text);
        Assert.Equal(expected, text);
    }
}
