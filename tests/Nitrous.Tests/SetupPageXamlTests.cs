using System.Xml.Linq;
using Xunit;

namespace Nitrous.Tests;

public sealed class SetupPageXamlTests
{
    private static XDocument LoadSetupPage()
    {
        using var stream = typeof(SetupPageXamlTests).Assembly
            .GetManifestResourceStream("Nitrous.Tests.DesktopSetupPage.xaml");
        Assert.NotNull(stream);
        return XDocument.Load(stream!);
    }

    private static XElement ComboBoxByName(XDocument doc, string name) =>
        Assert.Single(doc.Descendants(), e =>
            e.Name.LocalName == "ComboBox" &&
            e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == name));

    [Fact]
    public void AutoSwitchAcComboHasTag1()
    {
        var box = ComboBoxByName(LoadSetupPage(), "AutoSwitchAcSceneBox");
        Assert.Equal("1", (string?)box.Attribute("Tag"));
    }

    [Fact]
    public void AutoSwitchDcComboHasTag0()
    {
        var box = ComboBoxByName(LoadSetupPage(), "AutoSwitchDcSceneBox");
        Assert.Equal("0", (string?)box.Attribute("Tag"));
    }

    [Fact]
    public void AppRunningBoxWiresDropDownOpened()
    {
        var box = ComboBoxByName(LoadSetupPage(), "AppRunningBox");
        Assert.Equal("AppRunningBox_DropDownOpened", (string?)box.Attribute("DropDownOpened"));
    }
}
