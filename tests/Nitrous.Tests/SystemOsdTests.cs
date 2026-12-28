using Nitrous.Hooks;
using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public sealed class SystemOsdTests
{
    [Theory]
    [InlineData(0xFFu, 0x59u, true)]
    [InlineData(0xFFu, 0x62u, false)]
    public void WindowsKeyLockState_FromFnWinScan(uint vk, uint scan, bool? expected) =>
        Assert.Equal(expected, NitroKeyHook.WindowsKeyLockStateFromScan(vk, scan));

    [Theory]
    [InlineData(0x5Bu, 0x5Bu)]
    [InlineData(0xFFu, 0x58u)]
    public void WindowsKeyLockState_IgnoresOtherKeys(uint vk, uint scan) =>
        Assert.Null(NitroKeyHook.WindowsKeyLockStateFromScan(vk, scan));

    [Fact]
    public void TouchpadState_ParsesFirmwareEvent()
    {
        Assert.True(FirmwareEvents.TryTouchpadState(new byte[] { 1, 0x82, 0, 0, 0, 0, 0, 0 }, out var disabled));
        Assert.False(disabled);
        Assert.True(FirmwareEvents.TryTouchpadState(new byte[] { 1, 0x82, 1, 0 }, out var enabled));
        Assert.True(enabled);
        Assert.True(FirmwareEvents.TryTouchpadState(new byte[] { 1, 0x82, 2, 0, 0, 0, 0, 0 }, out var enabled2));
        Assert.True(enabled2);
        Assert.False(FirmwareEvents.TryTouchpadState(new byte[] { 7, 4, 1 }, out _));
        Assert.False(FirmwareEvents.TryTouchpadState(new byte[] { 1, 0x82, 3 }, out _));
        Assert.False(FirmwareEvents.TryTouchpadState(new byte[] { 1, 0x82 }, out _));
        Assert.False(FirmwareEvents.TryTouchpadState(null, out _));
    }

    [Fact]
    public void ModeKeyEvent_StillRecognised() =>
        Assert.True(FirmwareEvents.IsModeKey(new byte[] { 7, 4, 1 }));

    [Fact]
    public void FormatDetail_Null() =>
        Assert.Equal("null", FirmwareEvents.FormatDetail(null));

    [Fact]
    public void FormatDetail_ShortBytes_UppercaseHex() =>
        Assert.Equal("070401AB", FirmwareEvents.FormatDetail(new byte[] { 7, 4, 1, 0xAB }));

    [Fact]
    public void FormatDetail_LongBytes_TruncatesToFirst16() =>
        Assert.Equal(
            "000102030405060708090A0B0C0D0E0F",
            FirmwareEvents.FormatDetail(new byte[]
            {
                0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17
            }));

    [Fact]
    public void FormatDetail_Empty() =>
        Assert.Equal("", FirmwareEvents.FormatDetail(Array.Empty<byte>()));
}
