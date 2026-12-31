using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public sealed class FrameRateMonitorTests
{
    private static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3d9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");

    private static byte[] StartPayload(ulong chain, uint flags, int length = 16)
    {
        var bytes = new byte[length];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(), chain);
        if (length >= 12) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), flags);
        return bytes;
    }

    private static byte[] Start32Payload(uint chain, uint flags, int length = 8)
    {
        var bytes = new byte[length];
        if (length >= 4) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(), chain);
        if (length >= 8) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), flags);
        return bytes;
    }

    private static byte[] StopPayload(uint result, int length = 4)
    {
        var bytes = new byte[length];
        if (length >= 4) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(), result);
        return bytes;
    }

    [Theory]
    [InlineData(42)]
    [InlineData(55)]
    public void DxgiStartDecodesSwapChainAndFlags(int eventId)
    {
        Assert.True(FrameRateMonitor.TryDecodePresent(Dxgi, eventId,
            StartPayload(0x1234_5678_9ABCDEF0, 0), out var decoded));
        Assert.True(decoded.IsStart);
        Assert.Equal(Dxgi, decoded.Provider);
        Assert.Equal(0x1234_5678_9ABCDEF0UL, decoded.SwapChain);
        Assert.Equal(0u, decoded.FlagsOrResult);
        Assert.False(decoded.Ignore);
    }

    [Fact]
    public void D3d9StartDecodesSwapChainAndFlags()
    {
        Assert.True(FrameRateMonitor.TryDecodePresent(D3d9, 1,
            StartPayload(0xABCD, 2, length: 12), out var decoded));
        Assert.True(decoded.IsStart);
        Assert.Equal(D3d9, decoded.Provider);
        Assert.Equal(0xABCDUL, decoded.SwapChain);
        Assert.Equal(2u, decoded.FlagsOrResult);
        Assert.False(decoded.Ignore); // bit 2 is not D3DPRESENT_DONOTFLIP (bit 4)
    }

    [Fact]
    public void DxgiPresentTestFlagIsIgnored()
    {
        Assert.True(FrameRateMonitor.TryDecodePresent(Dxgi, 42, StartPayload(0x10, 1), out var d));
        Assert.True(d.Ignore);
    }

    [Fact]
    public void D3d9DoNotFlipFlagIsIgnored()
    {
        Assert.True(FrameRateMonitor.TryDecodePresent(D3d9, 1, StartPayload(0x10, 4), out var d));
        Assert.True(d.Ignore);
    }

    [Fact]
    public void ZeroSwapChainIsIgnored()
    {
        Assert.True(FrameRateMonitor.TryDecodePresent(Dxgi, 42, StartPayload(0, 0), out var d));
        Assert.True(d.Ignore);
    }

    [Theory]
    [InlineData(43)]
    [InlineData(56)]
    public void DxgiStopDecodesResult(int eventId)
    {
        Assert.True(FrameRateMonitor.TryDecodePresent(Dxgi, eventId, StopPayload(0), out var d));
        Assert.False(d.IsStart);
        Assert.Equal(0u, d.FlagsOrResult);
        Assert.True(d.IsSuccessfulResult);
    }

    [Fact]
    public void D3d9StopNonSuccessResultIsNotSuccessful()
    {
        Assert.True(FrameRateMonitor.TryDecodePresent(D3d9, 2, StopPayload(0x8876086A), out var d));
        Assert.False(d.IsStart);
        Assert.Equal(0x8876086Au, d.FlagsOrResult);
        Assert.False(d.IsSuccessfulResult);
    }

    [Fact]
    public void TruncatedPayloadsAreRejected()
    {
        Assert.False(FrameRateMonitor.TryDecodePresent(Dxgi, 42, StartPayload(1, 0, 8), out _));
        Assert.False(FrameRateMonitor.TryDecodePresent(Dxgi, 42, StartPayload(1, 0, 11), out _));
        Assert.False(FrameRateMonitor.TryDecodePresent(D3d9, 1, StartPayload(1, 0, 11), out _));
        Assert.False(FrameRateMonitor.TryDecodePresent(Dxgi, 43, StopPayload(0, 3), out _));
        Assert.False(FrameRateMonitor.TryDecodePresent(D3d9, 2, StopPayload(0, 0), out _));
        Assert.False(FrameRateMonitor.TryDecodePresent(Dxgi, 42, [], out _));
    }

    [Fact]
    public void UnknownProviderAndEventIdsAreRejected()
    {
        var other = new Guid("11111111-2222-3333-4444-555555555555");
        Assert.False(FrameRateMonitor.TryDecodePresent(other, 42, StartPayload(1, 0), out _));
        Assert.False(FrameRateMonitor.TryDecodePresent(Dxgi, 44, StartPayload(1, 0), out _));
        Assert.False(FrameRateMonitor.TryDecodePresent(Dxgi, 1, StartPayload(1, 0), out _));
        Assert.False(FrameRateMonitor.TryDecodePresent(D3d9, 3, StopPayload(0), out _));
        Assert.False(FrameRateMonitor.TryDecodePresent(D3d9, 42, StartPayload(1, 0), out _));
    }

    [Fact]
    public void Dxgi32BitStartDecodesSwapChainAndFlags()
    {
        Assert.True(FrameRateMonitor.TryDecodePresent(Dxgi, 42,
            Start32Payload(0x12345678, 0), out var decoded, is32Bit: true));
        Assert.True(decoded.IsStart);
        Assert.Equal(Dxgi, decoded.Provider);
        Assert.Equal(0x12345678UL, decoded.SwapChain);
        Assert.Equal(0u, decoded.FlagsOrResult);
        Assert.False(decoded.Ignore);
    }

    [Fact]
    public void Dxgi32BitPresentTestFlagIsIgnored()
    {
        Assert.True(FrameRateMonitor.TryDecodePresent(Dxgi, 42,
            Start32Payload(0x12345678, 1), out var d, is32Bit: true));
        Assert.True(d.Ignore);
    }

    [Fact]
    public void D3d9_32BitDoNotFlipFlagIsIgnored()
    {
        Assert.True(FrameRateMonitor.TryDecodePresent(D3d9, 1,
            Start32Payload(0x12345678, 4), out var d, is32Bit: true));
        Assert.True(d.Ignore);
    }

    [Fact]
    public void D3d9_32BitNonDoNotFlipFlagsAreNotIgnored()
    {
        Assert.True(FrameRateMonitor.TryDecodePresent(D3d9, 1,
            Start32Payload(0x12345678, 2), out var d, is32Bit: true));
        Assert.False(d.Ignore);
    }

    [Fact]
    public void Truncated32BitPayloadsAreRejected()
    {
        Assert.False(FrameRateMonitor.TryDecodePresent(Dxgi, 42,
            Start32Payload(0x12345678, 0, 7), out _, is32Bit: true));
        Assert.False(FrameRateMonitor.TryDecodePresent(D3d9, 1,
            Start32Payload(0x12345678, 0, 7), out _, is32Bit: true));
    }

    [Fact]
    public void DisableAndDisposeWithoutSessionDoNotThrow()
    {
        var monitor = new FrameRateMonitor();
        monitor.SetEnabled(false);
        ((IDisposable)monitor).Dispose();
        ((IDisposable)monitor).Dispose();
    }

    [Fact]
    public void X64StructSizesMatchNativeLayouts()
    {
        Assert.Equal(80, Marshal.SizeOf<FrameRateMonitor.EventHeader>());
        Assert.Equal(112, Marshal.SizeOf<FrameRateMonitor.EventRecord>());
        Assert.Equal(120, Marshal.SizeOf<FrameRateMonitor.EventTraceProperties>());
        Assert.Equal(48, Marshal.SizeOf<FrameRateMonitor.EventTraceHeader>());
        Assert.Equal(88, Marshal.SizeOf<FrameRateMonitor.EventTrace>());
        Assert.Equal(448, Marshal.SizeOf<FrameRateMonitor.EventTraceLogfileW>());
        Assert.Equal(48, Marshal.SizeOf<FrameRateMonitor.EnableTraceParameters>());
    }

    [Theory]
    [InlineData("Nitrous", "custom-build", true)]
    [InlineData("NITROUS-0.25.2-test.3", "custom-build", true)]
    [InlineData("custom-build", "custom-build", true)]
    [InlineData("explorer", "custom-build", true)]
    [InlineData("dwm", "custom-build", true)]
    [InlineData("Game.exe", "custom-build", false)]
    [InlineData(null, "custom-build", true)]
    public void ExcludesNitrousDashboardAndShellButNotGames(string? name, string ownName, bool excluded)
    {
        Assert.Equal(excluded, FrameRateMonitor.IsExcludedProcess(name, ownName));
    }
}
