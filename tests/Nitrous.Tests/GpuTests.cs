using System.Collections.Generic;
using Nitrous.Localization;
using Nitrous.Managers;
using Nitrous.Ui;
using Xunit;

namespace Nitrous.Tests;

public sealed class GpuTests
{
    private static readonly GpuThermalTarget.Limits ThermalLimits = new(50, 85, 70);

    // --- GPU MUX / Advanced Optimus ---

    [Theory]
    [InlineData(7, 3, null, true)]
    [InlineData(7, 3, true, true)]
    [InlineData(7, 3, false, false)]
    [InlineData(3, 1, null, false)]
    [InlineData(3, 1, false, false)]
    [InlineData(3, 1, true, true)]
    [InlineData(3, 0xFF, null, false)]
    public void AdvancedOptimusControls_MatchesTruthTable(
        byte supportedMask, byte currentState, bool? ddsSupported, bool expected)
    {
        Assert.Equal(expected, GpuMux.AdvancedOptimusControls(
            new GpuMuxState(supportedMask, currentState), ddsSupported));
    }

    // --- Power draw plausibility ---

    [Theory]
    [InlineData(0, 100, true, 0)]
    [InlineData(45.2, 100, true, 45.2)]
    [InlineData(150, 100, true, 150)]
    [InlineData(15823.8, 100, false, 0)]
    [InlineData(250, 100, false, 0)]
    [InlineData(1200, 0, false, 0)]
    [InlineData(-1, 100, false, 0)]
    public void Sanitize_AndPlausibility(double watts, double reference, bool plausible, double expected)
    {
        Assert.Equal(plausible, NvidiaGpuManager.IsPlausiblePowerDrawW(watts, reference));
        Assert.Equal(expected, NvidiaGpuManager.SanitizePowerDrawW(watts, reference));
    }

    [Fact]
    public void NonFinite_IsImplausible()
    {
        foreach (var watts in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            Assert.False(NvidiaGpuManager.IsPlausiblePowerDrawW(watts, 100));
            Assert.Equal(0, NvidiaGpuManager.SanitizePowerDrawW(watts, 100));
        }
    }

    // --- Thermal target clamping ---

    [Theory]
    [InlineData(40, 50)] // below Min rises to Min (Math.Min would have kept 40)
    [InlineData(50, 50)]
    [InlineData(65, 65)]
    [InlineData(85, 85)]
    [InlineData(95, 85)] // above Default falls to Default
    public void ClampTarget_ClampsSavedIntoDriverRange(int saved, int expected) =>
        Assert.Equal(expected, GpuThermalTarget.ClampTarget(saved, ThermalLimits));

    // --- Offset clamping & formatting ---

    [Fact]
    public void ClampOffsets_NegativesClampedToZeroWhenNotAllowed()
    {
        using var _ = SettingsManager.UseOverlay(new Dictionary<string, object?>
        {
            [NvidiaGpuManager.NegativeOffsetsKey] = 0
        });
        var core = NvidiaGpuManager.ClampOffsets(-50, -200, out var memory);
        Assert.Equal(0, core);
        Assert.Equal(0, memory);
    }

    [Fact]
    public void ClampOffsets_NegativesPreservedWhenAllowed()
    {
        using var _ = SettingsManager.UseOverlay(new Dictionary<string, object?>
        {
            [NvidiaGpuManager.NegativeOffsetsKey] = 1
        });
        var core = NvidiaGpuManager.ClampOffsets(-50, -200, out var memory);
        Assert.Equal(-50, core);
        Assert.Equal(-200, memory);
    }

    [Fact]
    public void ClampOffsets_ClampsToCeilingsAndFormats()
    {
        var core = NvidiaGpuManager.ClampOffsets(9999, 9999, out var memory);
        Assert.Equal(NvidiaGpuManager.MaxCoreOffset, core);
        Assert.Equal(NvidiaGpuManager.MaxMemoryOffset, memory);
        Assert.Equal("+100", NvidiaGpuManager.FormatOffset(100));
        Assert.Equal("0", NvidiaGpuManager.FormatOffset(0));
    }

    // --- Clock limit text parsing ---

    [Fact]
    public void TryParseClockLimitText_LocalizedNoCap()
    {
        try
        {
            Loc.UseLanguage("de");
            var localized = Loc.T("No cap");
            Assert.Equal("Kein Limit", localized);

            Assert.True(DashboardViewModel.TryParseClockLimitText(localized, 300, 3090, out var cap));
            Assert.Equal(3090, cap);

            Assert.True(DashboardViewModel.TryParseClockLimitText("  kein limit  ", 300, 3090, out cap));
            Assert.Equal(3090, cap);
        }
        finally
        {
            Loc.UseLanguage("en");
        }
    }

    [Theory]
    [InlineData("No cap")]
    [InlineData("nocap")]
    [InlineData("none")]
    [InlineData("off")]
    [InlineData("max")]
    public void TryParseClockLimitText_EnglishAliasesMeanNoCap(string text)
    {
        Assert.True(DashboardViewModel.TryParseClockLimitText(text, 300, 3090, out var cap));
        Assert.Equal(3090, cap);
    }

    [Theory]
    [InlineData("2000", 2000)]
    [InlineData("2000 MHz", 2000)]
    [InlineData("+2500", 2500)]
    [InlineData("100", 300)]
    [InlineData("0", 3090)]
    [InlineData("-5", 3090)]
    [InlineData("99999", 3090)]
    public void TryParseClockLimitText_NumericClampsToRange(string text, int expected)
    {
        Assert.True(DashboardViewModel.TryParseClockLimitText(text, 300, 3090, out var cap));
        Assert.Equal(expected, cap);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("12.5")]
    public void TryParseClockLimitText_InvalidRejected(string? text)
    {
        Assert.False(DashboardViewModel.TryParseClockLimitText(text, 300, 3090, out _));
    }

    [Fact]
    public void TryParseClockLimitText_NoMaximumRejected()
    {
        Assert.False(DashboardViewModel.TryParseClockLimitText("2000", 300, 0, out _));
    }
}
