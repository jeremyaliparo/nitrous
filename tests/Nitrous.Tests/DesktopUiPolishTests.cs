using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Nitrous.Ui.Controls;
using Nitrous.Ui.Theme;
using Xunit;

using Color = System.Windows.Media.Color;
using Size = System.Windows.Size;

namespace Nitrous.Tests;

public sealed class DesktopUiPolishTests
{
    [Fact]
    public void ThemePalette_BlueprintDrift_IsNull()
    {
        Assert.Null(ThemePalette.BlueprintDrift());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThemePalette_Build_IncludesDesktopPolishBrushesAndDistinctHover(bool light)
    {
        var surface = light ? ThemePalette.ThemeSurface.Paper : ThemePalette.ThemeSurface.Midnight;
        var dict = ThemePalette.Build(
            ThemePalette.DefaultAccent,
            surface,
            ThemePalette.ThemeCard.Default,
            light);

        Assert.True(dict.Contains("QuietModeBrush"));
        Assert.True(dict.Contains("SeriesGpuSoftBrush"));
        Assert.True(dict.Contains("CyanSoftBrush"));
        Assert.True(dict.Contains("GridHatchBrush"));
        Assert.True(dict.Contains("GridLineOverlayBrush"));
        Assert.True(dict.Contains("DesktopBgBrush"));
        Assert.True(dict.Contains("DesktopPanelBrush"));
        Assert.True(dict.Contains("DesktopPanelInnerBrush"));
        Assert.True(dict.Contains("DesktopLineBrush"));
        Assert.True(dict.Contains("DesktopLine2Brush"));
        Assert.True(dict.Contains("AccentActiveBgBrush"));
        Assert.True(dict.Contains("GpuSleepBgBrush"));
        Assert.True(dict.Contains("GpuSleepBorderBrush"));
        Assert.True(dict.Contains("WarnBannerBgBrush"));
        Assert.True(dict.Contains("DangerBannerBgBrush"));

        var card = Assert.IsType<LinearGradientBrush>(dict["CardGradBrush"]);
        var hover = Assert.IsType<LinearGradientBrush>(dict["CardHoverGradBrush"]);

        Assert.NotEmpty(card.GradientStops);
        Assert.Equal(card.GradientStops.Count, hover.GradientStops.Count);
        Assert.NotEqual(card.GradientStops[0].Color, hover.GradientStops[0].Color);

        var quietBrush = Assert.IsType<SolidColorBrush>(dict["QuietModeBrush"]);
        if (light)
            Assert.NotEqual(Colors.White, quietBrush.Color);
    }

    [Fact]
    public void ChamferedBorder_ClipPreservesOuterBorderRing()
    {
        Rect? clipBounds = null;
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                var border = new ChamferedBorder
                {
                    CutSize = 10,
                    BorderThickness = 1,
                    Width = 120,
                    Height = 40,
                    Child = new Border()
                };

                border.Measure(new Size(120, 40));
                border.Arrange(new Rect(0, 0, 120, 40));

                clipBounds = border.Clip?.Bounds;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
        Assert.NotNull(clipBounds);
        Assert.Equal(0, clipBounds!.Value.Left, 3);
        Assert.Equal(0, clipBounds.Value.Top, 3);
        Assert.Equal(120, clipBounds.Value.Width, 3);
        Assert.Equal(40, clipBounds.Value.Height, 3);
    }

    [Theory]
    [InlineData("Nitrous.Tests.DesktopDashboard.xaml")]
    [InlineData("Nitrous.Tests.DesktopSetupPage.xaml")]
    public void BatteryHealthProgressBar_UsesOneWayBinding(string resource)
    {
        using var stream = typeof(DesktopUiPolishTests).Assembly.GetManifestResourceStream(resource);
        Assert.NotNull(stream);
        using var reader = new System.IO.StreamReader(stream!);
        var xaml = reader.ReadToEnd();
        Assert.Contains("Value=\"{Binding BatteryHealthPercent, Mode=OneWay}\"", xaml);
    }

    [Fact]
    public void ResolveSyncedPowerProfile_PreservesPendingModeWhileSwitching()
    {
        Assert.Equal(
            Nitrous.Enums.PowerProfile.Balanced,
            Nitrous.Ui.DashboardViewModel.ResolveSyncedPowerProfile(
                savedMode: Nitrous.Enums.PowerProfile.Performance,
                activeMode: Nitrous.Enums.PowerProfile.Balanced,
                isSwitching: true));

        Assert.Equal(
            Nitrous.Enums.PowerProfile.Performance,
            Nitrous.Ui.DashboardViewModel.ResolveSyncedPowerProfile(
                savedMode: Nitrous.Enums.PowerProfile.Performance,
                activeMode: Nitrous.Enums.PowerProfile.Balanced,
                isSwitching: false));
    }
}
