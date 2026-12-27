using Nitrous.Ui;
using Xunit;

namespace Nitrous.Tests;

public class LightingSectionTests
{
    [Fact]
    public void Zone_BeforeLoad_DoesNotThrow()
    {
        var section = new LightingSection();
        var zone = Record.Exception(() => section.Zone(0));
        Assert.Null(zone);
    }
}
