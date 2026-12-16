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
        Assert.False(FirmwareEvents.TryTouchpadState(new byte[] { 7, 4, 1 }, out _));
        Assert.False(FirmwareEvents.TryTouchpadState(new byte[] { 1, 0x82, 2 }, out _));
        Assert.False(FirmwareEvents.TryTouchpadState(new byte[] { 1, 0x82 }, out _));
        Assert.False(FirmwareEvents.TryTouchpadState(null, out _));
    }

    [Fact]
    public void ModeKeyEvent_StillRecognised() =>
        Assert.True(FirmwareEvents.IsModeKey(new byte[] { 7, 4, 1 }));
}
