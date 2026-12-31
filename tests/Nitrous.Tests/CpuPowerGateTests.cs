using System.Xml.Linq;
using Xunit;

namespace Nitrous.Tests;

public sealed class CpuPowerGateTests
{
    [Fact]
    public void FooterButtonsPanelBindsIsEnabledToManageCpuPower()
    {
        using var stream = typeof(CpuPowerGateTests).Assembly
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

    [Fact]
    public void SiliconTuningInputsAndDesktopApplyBindingExist()
    {
        using var stream = typeof(CpuPowerGateTests).Assembly
            .GetManifestResourceStream("Nitrous.Tests.DesktopSiliconPage.xaml");
        Assert.NotNull(stream);
        var doc = XDocument.Load(stream!);

        foreach (var name in new[]
                 {
                     "CpuPowerCapInput",
                     "CpuPowerCapBurstInput",
                     "CpuPowerCapTdcInput",
                     "GpuCoreInput",
                     "GpuMemoryInput",
                     "GpuClockInput"
                 })
        {
            Assert.Single(doc.Descendants(), e =>
                e.Name.LocalName == "TextBox" &&
                e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == name));
        }

        Assert.Single(doc.Descendants(), e =>
            e.Name.LocalName == "Button" &&
            (e.Attributes().FirstOrDefault(a => a.Name.LocalName == "Content")?.Value ?? "")
                .Contains("DesktopApplyBtnText"));
    }
}
