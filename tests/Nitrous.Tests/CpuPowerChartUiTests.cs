using System.Xml.Linq;
using Nitrous.Localization;
using Xunit;

namespace Nitrous.Tests;

public sealed class CpuPowerChartUiTests
{
    private static XDocument Load(string resource)
    {
        using var stream = typeof(CpuPowerChartUiTests).Assembly.GetManifestResourceStream(resource);
        Assert.NotNull(stream);
        return XDocument.Load(stream!);
    }

    private static int CountBindings(XDocument doc, string property) =>
        doc.Descendants()
            .SelectMany(e => e.Attributes())
            .Count(a => a.Value.Contains($"Binding {property}") || a.Value.Contains($"Binding {property}}}"));

    [Theory]
    [InlineData("Nitrous.Tests.NitrousDashboard.xaml")]
    [InlineData("Nitrous.Tests.DesktopSiliconPage.xaml")]
    public void CpuPowerPlotAndTextAppearExactlyOnce(string resource)
    {
        var doc = Load(resource);
        Assert.Equal(1, CountBindings(doc, "CpuClockPlotData"));
        Assert.Equal(1, CountBindings(doc, "CpuPowerText"));

        var plot = Assert.Single(doc.Descendants(), e =>
            e.Name.LocalName == "SmoothTimePlot" &&
            ((string?)e.Attribute("Data") ?? "").Contains("Binding CpuClockPlotData"));
        Assert.Contains("SeriesGpuBrush", (string?)plot.Attribute("SecondaryBrush") ?? "");
    }

    [Theory]
    [InlineData("S0276")]
    [InlineData("S0591")]
    public void ClockPowerHistoryLabelResolves(string id)
    {
        var text = Loc.X(id);
        Assert.False(string.IsNullOrWhiteSpace(text));
        Assert.NotEqual(id, text);
    }
}
