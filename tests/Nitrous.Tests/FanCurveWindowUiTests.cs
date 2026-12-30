using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Nitrous.Enums;
using Nitrous.Helpers;
using Nitrous.Managers;
using Nitrous.Ui;
using Nitrous.Ui.Theme;
using Xunit;

using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using RadioButton = System.Windows.Controls.RadioButton;
using ToggleButton = System.Windows.Controls.Primitives.ToggleButton;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;
using TextBox = System.Windows.Controls.TextBox;
using Size = System.Windows.Size;

namespace Nitrous.Tests;

public sealed class FanCurveWindowUiTests
{
    private static T Named<T>(FrameworkElement element, string name) where T : class =>
        Assert.IsType<T>(element.FindName(name));

    private static void Click(Button button) =>
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [Fact]
    public void FanCurveWindow_ConstructsAndLayouts_UnderSandbox()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52");
            using var vm = new DashboardViewModel();
            var win = new FanCurveWindow(vm) { SuppressPrompts = true };
            win.Measure(new Size(960, 710));
            win.Arrange(new Rect(0, 0, 960, 710));

            Assert.NotNull(win.FindName("GraphCanvas"));
            Assert.NotNull(win.FindName("LiveTelemetryText"));
            Assert.NotNull(win.FindName("WaypointStripPanel"));
            Assert.True(Named<RadioButton>(win, "RampBalanced").IsChecked);
            Assert.True(Named<RadioButton>(win, "RespInstant").IsChecked);
            Assert.False(win.IsDirty);
            win.Close();
        });
    }

    [Fact]
    public void ProfileSwitchPreservesDrafts_SyncMirrors_UndoRedoWorks()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52", new Dictionary<string, object?>
            {
                ["LastPowerMode"] = (int)PowerProfile.Balanced
            });
            using var vm = new DashboardViewModel { ActivePowerProfile = PowerProfile.Balanced };
            var win = new FanCurveWindow(vm) { SuppressPrompts = true };

            var sync = Named<CheckBox>(win, "TogSync");
            var addBtn = Named<Button>(win, "BtnAddPoint");
            var undoBtn = Named<Button>(win, "BtnUndo");
            var redoBtn = Named<Button>(win, "BtnRedo");
            var turboTab = Named<RadioButton>(win, "ProfileTurboBtn");
            var balancedTab = Named<RadioButton>(win, "ProfileBalancedBtn");

            var initialCount = win.GetDraftCurve(PowerProfile.Balanced, isCpu: true).Count;
            sync.IsChecked = true;
            Click(addBtn);

            Assert.Equal(initialCount + 1, win.GetDraftCurve(PowerProfile.Balanced, isCpu: true).Count);
            Assert.Equal(initialCount + 1, win.GetDraftCurve(PowerProfile.Balanced, isCpu: false).Count);
            Assert.True(win.IsDirty);

            // Switch to Turbo and back — Balanced draft stays intact.
            turboTab.IsChecked = true;
            balancedTab.IsChecked = true;
            Assert.Equal(initialCount + 1, win.GetDraftCurve(PowerProfile.Balanced, isCpu: true).Count);

            // Undo & Redo
            Click(undoBtn);
            Assert.Equal(initialCount, win.GetDraftCurve(PowerProfile.Balanced, isCpu: true).Count);
            Click(redoBtn);
            Assert.Equal(initialCount + 1, win.GetDraftCurve(PowerProfile.Balanced, isCpu: true).Count);

            win.Close();
        });
    }

    [Fact]
    public void CancelDiscardsDrafts_SavePersistsAndEnablesCurveMode()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52", new Dictionary<string, object?>
            {
                ["LastPowerMode"] = (int)PowerProfile.Balanced,
                ["IsCurveModeEnabled"] = 0,
                ["FanRampDown"] = FanRamp.Balanced,
                [FanCurveResponse.SettingKey] = FanCurveResponse.Instant
            });
            using var vm = new DashboardViewModel { ActivePowerProfile = PowerProfile.Balanced };

            // Cancel discards everything transactionally.
            var canceled = new FanCurveWindow(vm) { SuppressPrompts = true };
            Named<CheckBox>(canceled, "TogEnableCurve").IsChecked = true;
            Named<RadioButton>(canceled, "RampFast").IsChecked = true;
            Named<RadioButton>(canceled, "Resp5s").IsChecked = true;
            Click(Named<Button>(canceled, "BtnCancel"));

            Assert.Equal(0, SettingsManager.Get("IsCurveModeEnabled", 0));
            Assert.Equal(FanRamp.Balanced, vm.FanRampDown);
            Assert.Equal(FanCurveResponse.Instant, vm.FanCurveResponse);

            // Save commits everything AND enables curve mode.
            var saved = new FanCurveWindow(vm) { SuppressPrompts = true };
            Named<CheckBox>(saved, "TogEnableCurve").IsChecked = true;
            Named<RadioButton>(saved, "RampFast").IsChecked = true;
            Named<RadioButton>(saved, "Resp5s").IsChecked = true;
            Click(Named<Button>(saved, "BtnSave"));

            Assert.Equal(1, SettingsManager.Get("IsCurveModeEnabled", 0));
            Assert.Equal(FanRamp.Fast, vm.FanRampDown);
            Assert.Equal(FanCurveResponse.Smooth5s, vm.FanCurveResponse);
            Assert.True(vm.IsCurveModeEnabled);
            Assert.Equal("Medium", SettingsManager.Get("LastFanMode", ""));
        });
    }

    [Fact]
    public void HotZoneWarning_And_GpuSleepBanner_UpdateLive()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52", new Dictionary<string, object?>
            {
                ["LastPowerMode"] = (int)PowerProfile.Balanced
            });
            using var vm = new DashboardViewModel
            {
                ActivePowerProfile = PowerProfile.Balanced,
                LiveCpuTempC = 60,
                LiveGpuTempC = 0,
                GpuAsleep = true
            };
            var win = new FanCurveWindow(vm) { SuppressPrompts = true };
            var warning = Named<Border>(win, "HotZoneWarningBanner");
            Assert.Equal(Visibility.Collapsed, warning.Visibility);

            // Select Flat 50% preset -> below 60% above 90°C, so warning banner appears.
            var combo = Named<ComboBox>(win, "PresetComboBox");
            combo.SelectedIndex = 5; // 0=placeholder, 1=Silent, 2=Balanced, 3=Cool, 4=Aggressive, 5=Flat 50%
            Assert.Equal(Visibility.Visible, warning.Visibility);

            // Switch to GPU tab and verify sleeping dGPU D3 status + policy text.
            Named<RadioButton>(win, "TabGpu").IsChecked = true;
            Named<RadioButton>(win, "SleepMinimum").IsChecked = true;
            var liveText = Named<TextBlock>(win, "LiveTelemetryText").Text;
            Assert.Contains("D3", liveText);
            Assert.Contains("Minimum", liveText);

            win.Close();
        });
    }

    [Fact]
    public void AuditionTestButton_StartsLeaseWritesSandboxAndClearsOnClose()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52", new Dictionary<string, object?>
            {
                ["LastPowerMode"] = (int)PowerProfile.Balanced
            });
            using var vm = new DashboardViewModel
            {
                ActivePowerProfile = PowerProfile.Balanced,
                LiveCpuTempC = 55,
                LiveGpuTempC = 45
            };
            var win = new FanCurveWindow(vm) { SuppressPrompts = true };
            var testBtn = Named<Button>(win, "BtnTest");

            Click(testBtn);
            Assert.True(FanCurveAudition.IsActive(DateTime.UtcNow));
            Assert.Contains(HardwareSandbox.Laptop.Writes, w => w.StartsWith("SetCustomFans(", StringComparison.Ordinal));

            win.Close();
            Assert.False(FanCurveAudition.IsActive(DateTime.UtcNow));
        });
    }

    [Fact]
    public void ThemeChanges_UpdateBackgroundSectionsCornersAndOpacityLive()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52");
            var app = Application.Current!;
            var prevSurface = ThemeManager.Surface;
            var prevCard = ThemeManager.Card;
            var prevChoice = ThemeManager.Choice;
            var prevCorner = CornerStyles.Current;

            try
            {
                using var vm = new DashboardViewModel();
                var win = new FanCurveWindow(vm) { SuppressPrompts = true };
                var mainCard = Named<Border>(win, "MainCardBorder");
                var graphCard = Named<Border>(win, "GraphCardBorder");

                ThemeManager.SetBackground(app, ThemePalette.ThemeSurface.Black);
                ThemeManager.SetSections(app, ThemePalette.ThemeCard.Graphite);
                CornerStyles.Save(CornerStyle.Square);
                ThemeManager.Set(app, ThemeManager.Choice);
                win.ApplyWindowOpacity(92);

                var expectedBg = Assert.IsType<SolidColorBrush>(app.FindResource("DesktopBgBrush")).Color;
                var expectedPanel = Assert.IsType<SolidColorBrush>(app.FindResource("DesktopPanelBrush")).Color;
                var actualBg = Assert.IsType<SolidColorBrush>(mainCard.Background).Color;
                var actualPanel = Assert.IsType<SolidColorBrush>(graphCard.Background).Color;

                Assert.Equal(expectedBg, actualBg);
                Assert.Equal(expectedPanel, actualPanel);
                Assert.NotEqual(actualBg, actualPanel);
                Assert.Equal(new CornerRadius(0), mainCard.CornerRadius);
                Assert.Equal(0.92, win.Opacity, 3);

                win.Close();
            }
            finally
            {
                CornerStyles.Save(prevCorner);
                ThemeManager.SetPreset(app, prevChoice, prevSurface, prevCard);
            }
        });
    }

    [Fact]
    public void CompactProfile_UsesCompactSurfaceHexes()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52");
            var app = Application.Current!;
            var prevPrefix = SettingsProfile.Prefix;
            var prevSurface = ThemeManager.Surface;
            var prevCard = ThemeManager.Card;
            var prevChoice = ThemeManager.Choice;

            try
            {
                SettingsProfile.Use(string.Empty);
                ThemeManager.SetPreset(app, prevChoice, ThemePalette.ThemeSurface.Midnight, ThemePalette.ThemeCard.Default);

                using var vm = new DashboardViewModel();
                var win = new FanCurveWindow(vm) { SuppressPrompts = true };
                var mainCard = Named<Border>(win, "MainCardBorder");
                var graphCard = Named<Border>(win, "GraphCardBorder");

                var expectedBg = Assert.IsType<SolidColorBrush>(app.FindResource("WindowBgBrush")).Color;
                var expectedSection = Assert.IsType<SolidColorBrush>(app.FindResource("CardBgBrush")).Color;
                var actualBg = Assert.IsType<SolidColorBrush>(mainCard.Background).Color;
                var actualSection = Assert.IsType<SolidColorBrush>(graphCard.Background).Color;

                Assert.Equal(expectedBg, actualBg);
                Assert.Equal(expectedSection, actualSection);
                Assert.NotEqual(actualBg, actualSection);

                win.Close();
            }
            finally
            {
                SettingsProfile.Use(prevPrefix);
                ThemeManager.SetPreset(app, prevChoice, prevSurface, prevCard);
            }
        });
    }

    [Fact]
    public void CopyAll_ThenUndo_RestoresEveryProfile()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52", new Dictionary<string, object?>
            {
                ["LastPowerMode"] = (int)PowerProfile.Balanced
            });
            using var vm = new DashboardViewModel { ActivePowerProfile = PowerProfile.Balanced };
            var win = new FanCurveWindow(vm) { SuppressPrompts = true };

            var before = win.GetDraftCurve(PowerProfile.Performance, isCpu: true);
            Click(Named<Button>(win, "BtnCopyAll"));
            Assert.False(FanCurveHelper.CurvesEqual(before, win.GetDraftCurve(PowerProfile.Performance, isCpu: true)));
            Click(Named<Button>(win, "BtnUndo"));
            Assert.True(FanCurveHelper.CurvesEqual(before, win.GetDraftCurve(PowerProfile.Performance, isCpu: true)));

            win.Close();
        });
    }

    [Fact]
    public void OptionDraftChanges_AreUndoable()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52", new Dictionary<string, object?>
            {
                ["LastPowerMode"] = (int)PowerProfile.Balanced
            });
            using var vm = new DashboardViewModel { ActivePowerProfile = PowerProfile.Balanced };
            var win = new FanCurveWindow(vm) { SuppressPrompts = true };
            var undo = Named<Button>(win, "BtnUndo");

            var rampBalanced = Named<RadioButton>(win, "RampBalanced");
            Assert.True(rampBalanced.IsChecked);
            Named<RadioButton>(win, "RampFast").IsChecked = true;
            Click(undo);
            Assert.True(rampBalanced.IsChecked);

            var enable = Named<CheckBox>(win, "TogEnableCurve");
            enable.IsChecked = true;
            Click(undo);
            Assert.False(enable.IsChecked);

            var monotonic = Named<CheckBox>(win, "TogMonotonic");
            monotonic.IsChecked = false;
            Click(undo);
            Assert.True(monotonic.IsChecked);
            Assert.False(win.IsDirty);

            win.Close();
        });
    }

    [Fact]
    public void PresetCombo_MarksModifiedOnEdit_ResetsOnProfileSwitch()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52", new Dictionary<string, object?>
            {
                ["LastPowerMode"] = (int)PowerProfile.Balanced
            });
            using var vm = new DashboardViewModel { ActivePowerProfile = PowerProfile.Balanced };
            var win = new FanCurveWindow(vm) { SuppressPrompts = true };
            var combo = Named<ComboBox>(win, "PresetComboBox");

            combo.SelectedIndex = 1; // Silent
            Assert.Equal(1, combo.SelectedIndex);
            Click(Named<Button>(win, "BtnAddPoint"));
            Assert.Equal(1, combo.SelectedIndex);
            Assert.EndsWith("(modified)", combo.SelectedItem!.ToString()!);

            Click(Named<Button>(win, "BtnUndo"));
            Assert.Equal(1, combo.SelectedIndex);
            Assert.False(combo.SelectedItem!.ToString()!.EndsWith("(modified)"));

            combo.SelectedIndex = 1;
            Named<RadioButton>(win, "ProfileTurboBtn").IsChecked = true;
            Assert.Equal(0, combo.SelectedIndex);

            win.Close();
        });
    }

    [Fact]
    public void SnapAndGhost_TogglesPersist()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52", new Dictionary<string, object?>
            {
                ["LastPowerMode"] = (int)PowerProfile.Balanced,
                [FanCurveHelper.SnapToGridSettingKey] = 0,
                [FanCurveHelper.ShowGhostSettingKey] = 0
            });
            using var vm = new DashboardViewModel { ActivePowerProfile = PowerProfile.Balanced };
            var win = new FanCurveWindow(vm) { SuppressPrompts = true };
            var snap = Named<CheckBox>(win, "TogSnapToGrid");
            var ghost = Named<ToggleButton>(win, "TogShowGhost");

            Assert.False(snap.IsChecked);
            Assert.False(ghost.IsChecked);

            snap.IsChecked = true;
            ghost.IsChecked = true;

            Assert.Equal(1, SettingsManager.Get(FanCurveHelper.SnapToGridSettingKey, 0));
            Assert.Equal(1, SettingsManager.Get(FanCurveHelper.ShowGhostSettingKey, 0));

            win.Close();

            var win2 = new FanCurveWindow(vm) { SuppressPrompts = true };
            Assert.True(Named<CheckBox>(win2, "TogSnapToGrid").IsChecked);
            Assert.True(Named<ToggleButton>(win2, "TogShowGhost").IsChecked);
            win2.Close();
        });
    }

    [Fact]
    public void HotZoneWarning_MarksProfilePill()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52", new Dictionary<string, object?>
            {
                ["LastPowerMode"] = (int)PowerProfile.Balanced
            });
            using var vm = new DashboardViewModel { ActivePowerProfile = PowerProfile.Balanced };
            var win = new FanCurveWindow(vm) { SuppressPrompts = true };
            var balanced = Named<RadioButton>(win, "ProfileBalancedBtn");
            var turbo = Named<RadioButton>(win, "ProfileTurboBtn");

            Assert.Equal(Visibility.Collapsed, FanCurveWindow.GetProfileWarning(balanced));
            Assert.Equal(Visibility.Collapsed, FanCurveWindow.GetProfileWarning(turbo));

            Named<ComboBox>(win, "PresetComboBox").SelectedIndex = 5; // Flat 50%

            Assert.Equal(Visibility.Visible, FanCurveWindow.GetProfileWarning(balanced));
            Assert.Equal(Visibility.Collapsed, FanCurveWindow.GetProfileWarning(turbo));

            var pill = Named<RadioButton>(win, "ProfileBalancedBtn");
            pill.ApplyTemplate();
            win.UpdateLayout();
            win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            var warnDot = pill.Template.FindName("WarnDot", pill) as System.Windows.Shapes.Ellipse;
            Assert.NotNull(warnDot);
            Assert.Equal(Visibility.Visible, warnDot.Visibility);

            // Reset CPU only: GPU still Flat 50%, so the pill still warns.
            Click(Named<Button>(win, "BtnReset"));
            Assert.Equal(Visibility.Visible, FanCurveWindow.GetProfileWarning(balanced));

            Named<RadioButton>(win, "TabGpu").IsChecked = true;
            Click(Named<Button>(win, "BtnReset"));
            Assert.Equal(Visibility.Collapsed, FanCurveWindow.GetProfileWarning(balanced));

            win.Close();
        });
    }

    [Fact]
    public void PlotHoverReadout_ShowsInterpolatedSpeed()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52", new Dictionary<string, object?>
            {
                ["LastPowerMode"] = (int)PowerProfile.Balanced
            });
            using var vm = new DashboardViewModel { ActivePowerProfile = PowerProfile.Balanced };
            var win = new FanCurveWindow(vm) { SuppressPrompts = true };
            win.Measure(new Size(960, 710));
            win.Arrange(new Rect(0, 0, 960, 710));
            // An unshown Window does not arrange its content, so size the plot canvas directly.
            var gc = Named<Canvas>(win, "GraphCanvas");
            gc.Measure(new Size(800, 400));
            gc.Arrange(new Rect(0, 0, 800, 400));
            win.ShowPlotReadout(60);
            Assert.Equal(Visibility.Visible, Named<Border>(win, "NodeTooltip").Visibility);
            var text = Named<TextBlock>(win, "TooltipText").Text;
            Assert.Contains("60", text);
            Assert.Contains("50%", text);
            win.Close();
        });
    }

    [Fact]
    public void UnsavedPrompt_AppearsOnCloseCancelAndDiscard()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52", new Dictionary<string, object?>
            {
                ["LastPowerMode"] = (int)PowerProfile.Balanced
            });
            using var vm = new DashboardViewModel { ActivePowerProfile = PowerProfile.Balanced };
            var win = new FanCurveWindow(vm);
            Named<CheckBox>(win, "TogEnableCurve").IsChecked = true;
            win.Close();
            Assert.Equal(Visibility.Visible, Named<Border>(win, "UnsavedPrompt").Visibility);
            Click(Named<Button>(win, "BtnPromptCancel"));
            Assert.Equal(Visibility.Collapsed, Named<Border>(win, "UnsavedPrompt").Visibility);
            win.Close();
            Assert.Equal(Visibility.Visible, Named<Border>(win, "UnsavedPrompt").Visibility);
            var closed = false;
            win.Closed += (_, _) => closed = true;
            Click(Named<Button>(win, "BtnPromptDiscard"));
            Assert.True(closed);
            Assert.Equal(0, SettingsManager.Get("IsCurveModeEnabled", 0));
        });
    }

    [Fact]
    public void ToolbarButtons_HaveTooltips_AndCopyTooltipTracksActiveTab()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52");
            using var vm = new DashboardViewModel();
            var win = new FanCurveWindow(vm) { SuppressPrompts = true };

            foreach (var name in new[] { "BtnSavePreset", "BtnDeletePreset", "BtnCopyOther", "BtnCopyAll", "BtnExport", "BtnImport" })
            {
                var tip = Assert.IsType<string>(Named<Button>(win, name).ToolTip);
                Assert.False(string.IsNullOrWhiteSpace(tip), $"{name} should have a non-empty tooltip");
            }

            var copyBtn = Named<Button>(win, "BtnCopyOther");
            var cpuTip = Assert.IsType<string>(copyBtn.ToolTip);
            Assert.Contains("CPU", cpuTip);
            Assert.Contains("GPU", cpuTip);
            Assert.True(cpuTip.IndexOf("CPU", StringComparison.Ordinal) < cpuTip.IndexOf("GPU", StringComparison.Ordinal));

            Named<RadioButton>(win, "TabGpu").IsChecked = true;
            var gpuTip = Assert.IsType<string>(copyBtn.ToolTip);
            Assert.NotEqual(cpuTip, gpuTip);
            Assert.True(gpuTip.IndexOf("GPU", StringComparison.Ordinal) < gpuTip.IndexOf("CPU", StringComparison.Ordinal));

            var monotonicTip = Assert.IsType<string>(Named<CheckBox>(win, "TogMonotonic").ToolTip);
            Assert.False(string.IsNullOrWhiteSpace(monotonicTip), "TogMonotonic should have a non-empty tooltip");

            win.Close();
        });
    }

}
