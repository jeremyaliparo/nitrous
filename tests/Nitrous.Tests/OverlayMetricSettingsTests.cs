using System.Xml.Linq;
using Nitrous.Ui;
using Xunit;

namespace Nitrous.Tests;

public sealed class OverlayMetricSettingsTests
{
    [Theory]
    [InlineData("Nitrous.Tests.NitrousDashboard.xaml")]
    [InlineData("Nitrous.Tests.DesktopSetupPage.xaml")]
    public void EveryOverlayMetricAppearsExactlyOnceInEachDashboard(string resource)
    {
        using var stream = typeof(OverlayMetricSettingsTests).Assembly.GetManifestResourceStream(resource);
        Assert.NotNull(stream);
        var doc = XDocument.Load(stream!);
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var grid = Assert.Single(doc.Descendants(), element =>
            element.Name.LocalName is "UniformGrid" or "StackPanel" &&
            (string?)element.Attribute(xaml + "Name") == "MonitorMetricsGrid");
        var boxes = grid.Descendants().Where(element => element.Name.LocalName == "CheckBox").ToArray();
        var expected = MonitorOverlayPreferences.MetricDefinitions.Select(def => def.Id).ToArray();
        var actual = boxes.Select(box => (string?)box.Attribute("Tag")).ToArray();
        Assert.Equal(expected, actual);
        Assert.All(boxes, box =>
        {
            Assert.Equal("MonitorMetric_Changed", (string?)box.Attribute("Checked"));
            Assert.Equal("MonitorMetric_Changed", (string?)box.Attribute("Unchecked"));
        });
    }
}
