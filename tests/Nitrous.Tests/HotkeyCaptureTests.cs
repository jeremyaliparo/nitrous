using System.Windows.Input;
using Nitrous.Helpers;
using Xunit;

namespace Nitrous.Tests;

// H19: Alt+<key> arrives as Key.System; Tab must never be captured as a hotkey.
public sealed class HotkeyCaptureTests
{
    [Fact]
    public void ResolveKey_System_UnpacksSystemKey()
    {
        Assert.Equal(Key.F10, HotkeyBinding.ResolveKey(Key.System, Key.F10));
        Assert.Equal(Key.A, HotkeyBinding.ResolveKey(Key.System, Key.A));
    }

    [Fact]
    public void ResolveKey_NonSystem_PassesThrough()
    {
        Assert.Equal(Key.A, HotkeyBinding.ResolveKey(Key.A, Key.F10));
        Assert.Equal(Key.Escape, HotkeyBinding.ResolveKey(Key.Escape, Key.None));
        Assert.Equal(Key.Tab, HotkeyBinding.ResolveKey(Key.Tab, Key.None));
    }

    [Fact]
    public void IsTabKey_OnlyTab()
    {
        Assert.True(HotkeyBinding.IsTabKey(Key.Tab));
        Assert.False(HotkeyBinding.IsTabKey(HotkeyBinding.ResolveKey(Key.System, Key.F10)));
        Assert.False(HotkeyBinding.IsTabKey(Key.F10));
    }

    [Theory]
    [InlineData(Key.LeftShift)]
    [InlineData(Key.RightShift)]
    [InlineData(Key.LeftCtrl)]
    [InlineData(Key.RightCtrl)]
    [InlineData(Key.LeftAlt)]
    [InlineData(Key.RightAlt)]
    [InlineData(Key.LWin)]
    [InlineData(Key.RWin)]
    public void IsBareModifier_Modifiers(Key key)
    {
        Assert.True(HotkeyBinding.IsBareModifier(key));
    }

    [Theory]
    [InlineData(Key.System)] // wraps the real key (e.g. F10); must not short-circuit capture
    [InlineData(Key.F10)]
    [InlineData(Key.A)]
    [InlineData(Key.Tab)]
    [InlineData(Key.Escape)]
    public void IsBareModifier_NonModifiers(Key key)
    {
        Assert.False(HotkeyBinding.IsBareModifier(key));
    }
}
