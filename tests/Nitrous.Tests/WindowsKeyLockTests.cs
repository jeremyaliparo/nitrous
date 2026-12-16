using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public sealed class WindowsKeyLockTests
{
    [Fact]
    public void WindowsKeyPayload_MatchesAcerHardwareService()
    {
        Assert.Equal(0x1000002UL, AcerWmiProtocol.WindowsKeyPayload(true));
        Assert.Equal(0x2UL, AcerWmiProtocol.WindowsKeyPayload(false));
    }

    [Theory]
    [InlineData(0x0001000001000000UL, true)]  // AN16S-61: enabled + overdrive on
    [InlineData(0x0001000000000000UL, true)]  // byte 3 = 0, disabled is still supported
    [InlineData((0xFFUL << 24) | (1UL << 48), false)]
    [InlineData(0x02UL << 24, false)]
    public void WindowsKeySupported_OnlyZeroOrOneInByte3(ulong output, bool expected)
    {
        Assert.Equal(expected, AcerWmiProtocol.WindowsKeySupported(output));
    }

    [Theory]
    [InlineData(0x0001000001000000UL, true)]
    [InlineData(0x0001000000000000UL, false)]
    [InlineData(0x0000000001000000UL, true)]  // byte 3 alone
    [InlineData(0x0100000000000000UL, false)] // overdrive byte alone does not count
    public void WindowsKeyEnabled_ReadsByte3IgnoringOverdrive(ulong output, bool expected)
    {
        Assert.Equal(expected, AcerWmiProtocol.WindowsKeyEnabled(output));
    }

    [Fact]
    public void LcdOverdriveHelpers_Unchanged()
    {
        Assert.Equal(0x10UL | (1UL << 48), AcerWmiProtocol.LcdOverdrivePayload(true));
        Assert.True(AcerWmiProtocol.LcdOverdriveOn(1UL << 48));
        Assert.False(AcerWmiProtocol.LcdOverdriveOn(0UL));
        Assert.True(AcerWmiProtocol.LcdOverdriveSupported(0UL));
        Assert.False(AcerWmiProtocol.LcdOverdriveSupported(0xFFUL << 48));
    }
}
