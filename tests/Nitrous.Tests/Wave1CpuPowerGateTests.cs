using System.Xml.Linq;
using Xunit;

namespace Nitrous.Tests;

public sealed class Wave1CpuPowerGateTests
{
    [Fact]
    public void FooterButtonsPanelBindsIsEnabledToManageCpuPower()
    {
        using var stream = typeof(Wave1CpuPowerGateTests).Assembly
            .GetManifestResourceStream("Nitrous.Tests.DesktopSiliconPage.xaml");
        Assert.NotNull(stream);
        var doc = XDocument.Load(stream!);

        var applyButton = Assert.Single(doc.Descendants(), e =>
            e.Name.LocalName == "Button" &&
            e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "CpuPowerCapApplyButton"));
        var panel = applyButton.Ancestors().FirstOrDefault(e => e.Name.LocalName == "StackPanel");
        Assert.NotNull(panel);
        var isEnabled = panel!.Attributes()
            .FirstOrDefault(a => a.Name.LocalName == "IsEnabled")?.Value ?? "";
        Assert.Contains("Binding ManageCpuPower", isEnabled);
    }
}
