using System.Collections.Generic;
using System.Windows;
using Nitrous.Localization;
using Nitrous.Managers;
using Nitrous.Ui;
using Nitrous.Ui.Controls;
using Nitrous.Ui.Desktop.Pages;
using Xunit;

using Button = System.Windows.Controls.Button;
using Size = System.Windows.Size;
using TextBox = System.Windows.Controls.TextBox;

namespace Nitrous.Tests;

public sealed class HardwareSandboxSiliconUiTests
{
    private static T Named<T>(FrameworkElement page, string name) where T : class =>
        Assert.IsType<T>(page.FindName(name));

    [Theory]
    [InlineData("anv15-52")]
    [InlineData("an16s-61")]
    public void SiliconPage_ConstructsAndBindsUnifiedTuningInputs(string profile)
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use(profile, new Dictionary<string, object?>
            {
                ["ManageGpuClocks"] = 1,
                ["ManageCpuPower"] = 1
            });

            using var vm = new DashboardViewModel();
            Assert.Equal(Loc.T("Apply"), vm.DesktopApplyBtnText);

            var page = new SiliconPage { DataContext = vm, Visibility = Visibility.Visible };
            page.Measure(new Size(1240, 900));
            page.Arrange(new Rect(0, 0, 1240, 900));
            page.UpdateLayout();

            _ = Named<TextBox>(page, "CpuPowerCapInput");
            _ = Named<TextBox>(page, "CpuPowerCapBurstInput");
            _ = Named<TextBox>(page, "CpuPowerCapTdcInput");
            _ = Named<SmoothTimePlot>(page, "CpuClockSmoothPlot");
            var coreInput = Named<TextBox>(page, "GpuCoreInput");
            var memInput = Named<TextBox>(page, "GpuMemoryInput");
            var clockInput = Named<TextBox>(page, "GpuClockInput");
            var applyBtn = Named<Button>(page, "CpuPowerCapApplyButton");
            var resetBtn = Named<Button>(page, "CpuPowerCapResetButton");

            // Runtime ManageCpuPower gating (replaces raw XAML string scraping).
            vm.ManageCpuPower = false;
            Assert.False(applyBtn.IsEnabled);
            Assert.False(resetBtn.IsEnabled);
            vm.ManageCpuPower = true;
            Assert.True(applyBtn.IsEnabled);
            Assert.True(resetBtn.IsEnabled);

            vm.GpuCoreOffset = 100;
            Assert.Equal("+100", coreInput.Text);
            coreInput.Text = "999";
            coreInput.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert.Equal(300, vm.GpuCoreOffset);
            Assert.Equal("+300", coreInput.Text);

            memInput.Text = "250";
            memInput.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert.Equal(250, vm.GpuMemoryOffset);

            vm.GpuClockMinimum = 300;
            vm.GpuClockMaximum = 3090;
            Assert.Equal(Loc.F("{0} MHz", vm.GpuClockMaximum), vm.GpuClockMaximumText);
            clockInput.Text = "not-a-number";
            clockInput.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert.Equal(vm.GpuClockLimitText, clockInput.Text);
        });
    }
}
