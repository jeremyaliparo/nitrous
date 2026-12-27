using Nitrous.Helpers;
using Nitrous.Localization;
using Nitrous.Ui;
using Xunit;

namespace Nitrous.Tests;

public sealed class ClockLimitTextTests
{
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

            // Case- and whitespace-tolerant, as typed into the widened input box.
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

    [Fact]
    public void TemperatureDisplayShort85_UsesCurrentUnit()
    {
        var text = TemperatureDisplay.Short(85);
        Assert.Equal($"{TemperatureDisplay.Convert(85)}{TemperatureDisplay.Unit}", text);
        Assert.EndsWith(TemperatureDisplay.Unit, text);
    }

    [Fact]
    public void NoCapText_FitsWidenedGpuClockInput_InAllLocales()
    {
        try
        {
            foreach (var code in new[] { "en", "de", "es", "fr", "id", "pt", "ru", "tr", "uk" })
            {
                Loc.UseLanguage(code);
                Assert.True(Loc.T("No cap").Length <= 16, $"{code}: '{Loc.T("No cap")}' exceeds MaxLength=16");
            }
        }
        finally
        {
            Loc.UseLanguage("en");
        }
    }
}
