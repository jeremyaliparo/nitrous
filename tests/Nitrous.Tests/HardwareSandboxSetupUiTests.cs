using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Nitrous.Localization;
using Nitrous.Managers;
using Nitrous.Ui;
using Nitrous.Ui.Desktop.Pages;
using Xunit;

using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Size = System.Windows.Size;
using TextBox = System.Windows.Controls.TextBox;

namespace Nitrous.Tests;

public sealed class HardwareSandboxSetupUiTests
{
    private static T Named<T>(FrameworkElement page, string name) where T : class =>
        Assert.IsType<T>(page.FindName(name));

    [Fact]
    public void SetupPage_Anv1552_StaleRefusalCleared_AndFullTimeoutListShown()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52", new Dictionary<string, object?>
            {
                ["KbBacklightTimeout"] = 60,
                ["KbTimeoutRefused"] = 1,
                ["KbBrightLevel"] = 50
            });

            var page = new SetupPage();
            using var unload = StaUi.AutoUnload(page);
            page.SelectCategory("keys");

            var box = Named<ComboBox>(page, "KeyboardTimeoutBox");
            StaUi.PumpUntil(() => !page.IsKeyboardRefreshInFlight, 3000);

            Assert.Equal(4, box.Items.Count);
            Assert.True(box.IsEnabled);
            Assert.Equal(2, box.SelectedIndex);
            Assert.False(SettingsManager.TryGet<int>("KbTimeoutRefused", out _));

            var firmwareCard = Named<Border>(page, "KeyboardFirmwareCard");
            Assert.Equal(Visibility.Visible, firmwareCard.Visibility);
            Assert.IsType<CheckBox>(page.FindName("TogBrightnessAtStartup"));
        });
    }

    [Fact]
    public void SetupPage_Anv1552_FiveMinutesMismatch_RevertsAndKeepsEnabled_ThenOneMinuteSaves()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52", new Dictionary<string, object?>
            {
                ["KbBacklightTimeout"] = 60,
                ["KbBrightLevel"] = 50
            });

            var page = new SetupPage();
            using var unload = StaUi.AutoUnload(page);
            page.SelectCategory("keys");

            var box = Named<ComboBox>(page, "KeyboardTimeoutBox");
            var status = Named<TextBlock>(page, "KeyboardTimeoutStatus");
            StaUi.PumpUntil(() => !page.IsKeyboardRefreshInFlight, 3000);
            Assert.Equal(2, box.SelectedIndex);

            box.SelectedIndex = 3;
            StaUi.PumpUntil(() => status.Visibility == Visibility.Visible && !string.IsNullOrEmpty(status.Text), 3000);

            Assert.Contains(Loc.T("This controller did not store the value."), status.Text);
            Assert.True(box.IsEnabled);
            Assert.Equal(4, box.Items.Count);
            Assert.Equal(2, box.SelectedIndex);
            Assert.Equal(60, SettingsManager.Get("KbBacklightTimeout", 0));
            Assert.False(SettingsManager.TryGet<int>("KbTimeoutRefused", out _));
            Assert.Equal(60, HardwareSandbox.Laptop.ReadKeyboardTimeout()!.Value.TimeoutSeconds);

            box.SelectedIndex = 1;
            StaUi.PumpUntil(() => SettingsManager.Get("KbBacklightTimeout", 0) == 30, 3000);

            Assert.Equal(Visibility.Collapsed, status.Visibility);
            Assert.Equal(1, box.SelectedIndex);
            Assert.Equal(30, HardwareSandbox.Laptop.ReadKeyboardTimeout()!.Value.TimeoutSeconds);

            box.SelectedIndex = 2;
            StaUi.PumpUntil(() => SettingsManager.Get("KbBacklightTimeout", 0) == 60, 3000);

            Assert.Equal(60, HardwareSandbox.Laptop.ReadKeyboardTimeout()!.Value.TimeoutSeconds);
            Assert.True(box.IsEnabled);
        });
    }

    [Theory]
    [InlineData("anv15-52", Visibility.Visible)]
    [InlineData("anv16-41", Visibility.Visible)]
    [InlineData("anv15-41", Visibility.Collapsed)]
    [InlineData("an16s-61", Visibility.Collapsed)]
    public void SetupPage_KeyboardFirmwareCard_ProfileGating(string profile, Visibility expected)
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use(profile, new Dictionary<string, object?>
            {
                ["KbBacklightTimeout"] = 60,
                ["KbBrightLevel"] = 50
            });

            var page = new SetupPage();
            using var unload = StaUi.AutoUnload(page);
            page.SelectCategory("keys");

            var firmwareCard = Named<Border>(page, "KeyboardFirmwareCard");
            StaUi.PumpUntil(() => !page.IsKeyboardRefreshInFlight, 3000);
            page.UpdateLayout();
            Assert.Equal(expected, firmwareCard.Visibility);
        });
    }

    [Fact]
    public void SetupPage_Theme_TickSyncsMonitorOverlayToggleFromSettings()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52", new Dictionary<string, object?>
            {
                ["MonitorOverlayEnabled"] = 0
            });
            var page = new SetupPage();
            using var unload = StaUi.AutoUnload(page);
            page.SelectCategory("theme");
            page.Tick();

            var toggle = Named<CheckBox>(page, "TogMonitorOverlay");
            var hudControls = Named<StackPanel>(page, "HudControlsWrap");
            Assert.False(toggle.IsChecked == true);

            SettingsManager.Save(MonitorOverlayPreferences.EnabledKey, 1);
            page.Tick();
            Assert.True(toggle.IsChecked == true);
            Assert.True(hudControls.IsEnabled);

            SettingsManager.Save(MonitorOverlayPreferences.EnabledKey, 0);
            page.Tick();
            Assert.False(toggle.IsChecked == true);
            Assert.False(hudControls.IsEnabled);
        });
    }

    [Fact]
    public void SetupPage_Search_SectionsAndKeyboardNavigation()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52");
            var page = new SetupPage();
            using var unload = StaUi.AutoUnload(page);
            page.Measure(new Size(1200, 800));
            page.Arrange(new Rect(0, 0, 1200, 800));

            var box = Named<TextBox>(page, "SetupSearchBox");
            var hitsPanel = Named<System.Windows.Controls.Primitives.UniformGrid>(page, "SetupSearchHits");
            var searchPanel = Named<Border>(page, "SetupSearchPanel");
            var themeTab = Named<System.Windows.Controls.RadioButton>(page, "SetupThemeTab");
            var lookTab = Named<System.Windows.Controls.RadioButton>(page, "ThemeLookTab");

            box.Text = "sections";
            Assert.Equal(Visibility.Visible, searchPanel.Visibility);
            Assert.True(hitsPanel.Children.Count >= 2);
            var firstCard = Assert.IsType<Border>(hitsPanel.Children[0]);
            Assert.Equal("theme_surfaces", firstCard.Tag);

            void SendKey(System.Windows.Input.Key key)
            {
                var args = new System.Windows.Input.KeyEventArgs(
                    System.Windows.Input.Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(box) ?? new DummyPresentationSource(),
                    0,
                    key)
                {
                    RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent
                };
                box.RaiseEvent(args);
            }

            SendKey(System.Windows.Input.Key.Down);
            SendKey(System.Windows.Input.Key.Up);
            SendKey(System.Windows.Input.Key.Enter);

            Assert.Equal(string.Empty, box.Text);
            Assert.Equal(Visibility.Collapsed, searchPanel.Visibility);
            Assert.True(themeTab.IsChecked == true);
            Assert.True(lookTab.IsChecked == true);
        });
    }

    private sealed class DummyPresentationSource : PresentationSource
    {
        protected override CompositionTarget GetCompositionTargetCore() => null!;
        public override Visual RootVisual { get; set; } = null!;
        public override bool IsDisposed => false;
    }

    [Fact]
    public void SetupPage_Search_EmptyStateShowsSuggestionsAndClickingChipSearches()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52");
            var page = new SetupPage();
            using var unload = StaUi.AutoUnload(page);
            var box = Named<TextBox>(page, "SetupSearchBox");
            var hitsPanel = Named<System.Windows.Controls.Primitives.UniformGrid>(page, "SetupSearchHits");
            var emptyPanel = Named<StackPanel>(page, "SetupSearchEmpty");
            var emptyTitle = Named<TextBlock>(page, "SetupSearchEmptyTitle");
            var suggestions = Named<WrapPanel>(page, "SetupSearchSuggestions");

            box.Text = "zzzznotasetting";
            Assert.Equal(Visibility.Collapsed, hitsPanel.Visibility);
            Assert.Equal(Visibility.Visible, emptyPanel.Visibility);
            Assert.Contains("zzzznotasetting", emptyTitle.Text);
            Assert.NotEmpty(suggestions.Children);

            var chip = Assert.IsType<System.Windows.Controls.Button>(suggestions.Children[0]);
            var expectedTerm = Assert.IsType<string>(chip.Content);
            chip.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

            Assert.Equal(expectedTerm, box.Text);
            Assert.Equal(Visibility.Collapsed, emptyPanel.Visibility);
            Assert.Equal(Visibility.Visible, hitsPanel.Visibility);
            Assert.NotEmpty(hitsPanel.Children);
        });
    }

    [Theory]
    [InlineData("an16s-61", false)]
    [InlineData("anv15-52", true)]
    public void SetupPage_Search_HardwareGatingHidesUnsupportedFirmwareBacklightImmediately(string profile, bool expectPresent)
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use(profile, new Dictionary<string, object?>
            {
                ["KbBacklightTimeout"] = 60,
                ["KbBrightLevel"] = 50
            });
            var page = new SetupPage();
            using var unload = StaUi.AutoUnload(page);
            var box = Named<TextBox>(page, "SetupSearchBox");
            var hitsPanel = Named<System.Windows.Controls.Primitives.UniformGrid>(page, "SetupSearchHits");

            box.Text = "pulse with sound";
            var ids = new List<string>();
            foreach (var child in hitsPanel.Children)
                if (child is Border { Tag: string id })
                    ids.Add(id);

            if (expectPresent)
                Assert.Contains("pulse_with_sound", ids);
            else
                Assert.DoesNotContain("pulse_with_sound", ids);

            box.Text = "backlight";
            ids.Clear();
            foreach (var child in hitsPanel.Children)
                if (child is Border { Tag: string id })
                    ids.Add(id);

            if (expectPresent)
                Assert.Contains("backlight_brightness", ids);
            else
                Assert.DoesNotContain("backlight_brightness", ids);
        });
    }

    [Fact]
    public void SetupPage_HudPreview_RendersRealOverlayAndReactsToSettings()
    {
        StaUi.Run(() =>
        {
            using (HardwareSandbox.Use("anv15-52", new Dictionary<string, object?>
            {
                [MonitorOverlayPreferences.EnabledKey] = 1,
                [MonitorOverlayPreferences.DesignKey] = "Pill",
                [MonitorOverlayPreferences.LayoutKey] = "Horizontal",
                [MonitorOverlayPreferences.PositionKey] = "Top left",
                [MonitorOverlayPreferences.SizeKey] = 90,
                [MonitorOverlayPreferences.OpacityKey] = 100,
                [MonitorOverlayPreferences.ThermalColorKey] = 1,
                [MonitorOverlayPreferences.MetricsKey] = MonitorOverlayPreferences.DefaultMetricsString
            }))
            {
                var page = new SetupPage();
                using var unload = StaUi.AutoUnload(page);
                page.SelectCategory("theme");
                Named<System.Windows.Controls.RadioButton>(page, "ThemeHudTab").IsChecked = true;
                page.Measure(new Size(1200, 820));
                page.Arrange(new Rect(0, 0, 1200, 820));
                page.UpdateLayout();

                var image = Named<System.Windows.Controls.Image>(page, "HudPreviewImage");
                var meta = Named<TextBlock>(page, "HudPreviewMetaText");
                var backdropBtn = Named<System.Windows.Controls.Button>(page, "HudPreviewBackdropBtn");
                var backdropText = Named<TextBlock>(page, "HudPreviewBackdropText");
                var designBox = Named<ComboBox>(page, "MonitorDesignBox");
                var layoutBox = Named<ComboBox>(page, "MonitorLayoutBox");
                var posBox = Named<ComboBox>(page, "MonitorPositionBox");
                var sizeBox = Named<ComboBox>(page, "MonitorSizeBox");
                var thermalTog = Named<CheckBox>(page, "TogMonitorThermalColor");
                var metricsPanel = Named<StackPanel>(page, "MonitorMetricsGrid");

                var initial = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(image.Source);
                Assert.True(initial.IsFrozen);
                Assert.True(initial.PixelWidth > 0 && initial.PixelHeight > 0);
                Assert.Contains(Loc.T("Top left"), meta.Text);

                designBox.SelectedIndex = 4; // Meters
                var metersSource = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(image.Source);
                Assert.NotSame(initial, metersSource);
                designBox.SelectedIndex = 3; // Minimal
                var minimalSource = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(image.Source);
                Assert.NotSame(metersSource, minimalSource);
                designBox.SelectedIndex = 2; // Pill

                sizeBox.SelectedIndex = 0; // 80%
                var small = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(image.Source);
                sizeBox.SelectedIndex = MonitorOverlayPreferences.Sizes.Length - 1; // 150%
                var large = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(image.Source);
                Assert.True(large.PixelWidth > small.PixelWidth);
                Assert.True(large.PixelHeight > small.PixelHeight);

                posBox.SelectedIndex = 5; // Bottom right
                Assert.Contains(Loc.T("Bottom right"), meta.Text);

                var thermalBefore = image.Source;
                thermalTog.IsChecked = false;
                Assert.NotSame(thermalBefore, image.Source);

                // Toggling one unchecked metric checkbox re-renders the preview without 18x churn.
                var metricBefore = image.Source;
                var uncheckedMetric = FindCheckBoxes(metricsPanel).First(cb => cb.IsChecked != true);
                uncheckedMetric.IsChecked = true;
                Assert.NotSame(metricBefore, image.Source);

                var horizSource = image.Source;
                layoutBox.SelectedIndex = 1; // Vertical
                Assert.NotSame(horizSource, image.Source);
                Assert.True(Named<Grid>(page, "HudPreviewViewport").Height >= 132.0);

                var beforeBackdrop = backdropText.Text;
                backdropBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.NotEqual(beforeBackdrop, backdropText.Text);
            }

            // Separate seeded scope with all 18 metrics: overflow shows Fit/1:1 button cleanly in one render.
            var allMetrics = Enum.GetValues<MonitorMetric>()
                .Aggregate(MonitorMetric.None, (acc, flag) => acc | flag);
            using (HardwareSandbox.Use("anv15-52", new Dictionary<string, object?>
            {
                [MonitorOverlayPreferences.EnabledKey] = 1,
                [MonitorOverlayPreferences.DesignKey] = "Pill",
                [MonitorOverlayPreferences.LayoutKey] = "Horizontal",
                [MonitorOverlayPreferences.SizeKey] = 150,
                [MonitorOverlayPreferences.OpacityKey] = 100,
                [MonitorOverlayPreferences.MetricsKey] = MonitorOverlayPreferences.SerializeMetrics(allMetrics)
            }))
            {
                var page = new SetupPage();
                using var unload = StaUi.AutoUnload(page);
                page.SelectCategory("theme");
                Named<System.Windows.Controls.RadioButton>(page, "ThemeHudTab").IsChecked = true;
                page.Measure(new Size(1200, 820));
                page.Arrange(new Rect(0, 0, 1200, 820));
                page.UpdateLayout();

                var zoomBtn = Named<System.Windows.Controls.Button>(page, "HudPreviewZoomBtn");
                var meta = Named<TextBlock>(page, "HudPreviewMetaText");
                Assert.Equal(Visibility.Visible, zoomBtn.Visibility);
                Assert.Equal("1:1", zoomBtn.Content);
                zoomBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal(Loc.T("Fit"), zoomBtn.Content);
                Assert.Contains("1:1", meta.Text);
                zoomBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal("1:1", zoomBtn.Content);
            }
        });
    }

    private static IEnumerable<CheckBox> FindCheckBoxes(DependencyObject root)
    {
        if (root is not System.Windows.Controls.Panel panel) yield break;
        foreach (var child in panel.Children)
        {
            if (child is CheckBox cb)
                yield return cb;
            else if (child is DependencyObject nested)
                foreach (var inner in FindCheckBoxes(nested))
                    yield return inner;
        }
    }

    [Fact]
    public void SetupPage_ToastPreview_RendersRealToastAndTrayIcons()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52", new Dictionary<string, object?>
            {
                ["OsdDesign"] = "Card",
                ["OsdPosition"] = "Bottom centre",
                ["OsdDuration"] = 2,
                ["OsdSize"] = 100,
                ["TrayIconStyle"] = "logo"
            });

            var page = new SetupPage();
            using var unload = StaUi.AutoUnload(page);
            page.SelectCategory("theme");
            Named<System.Windows.Controls.RadioButton>(page, "ThemeHudTab").IsChecked = true;
            page.Measure(new Size(1200, 820));
            page.Arrange(new Rect(0, 0, 1200, 820));
            page.UpdateLayout();

            var toastImage = Named<System.Windows.Controls.Image>(page, "ToastPreviewImage");
            var tray1 = Named<System.Windows.Controls.Image>(page, "TrayPreviewIcon1");
            var tray2 = Named<System.Windows.Controls.Image>(page, "TrayPreviewIcon2");
            var meta = Named<TextBlock>(page, "ToastPreviewMetaText");
            var backdropBtn = Named<System.Windows.Controls.Button>(page, "ToastPreviewBackdropBtn");
            var backdropText = Named<TextBlock>(page, "ToastPreviewBackdropText");
            var designBox = Named<ComboBox>(page, "OsdDesignBox");
            var posBox = Named<ComboBox>(page, "OsdPositionBox");
            var durationBox = Named<ComboBox>(page, "OsdDurationBox");
            var sizeBox = Named<ComboBox>(page, "OsdSizeBox");
            var trayBox = Named<ComboBox>(page, "TrayIconBox");

            var initialToast = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(toastImage.Source);
            var initialTray = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(tray1.Source);
            Assert.True(initialToast.IsFrozen && initialToast.PixelWidth > 0 && initialToast.PixelHeight > 0);
            Assert.True(initialTray.IsFrozen && initialTray.PixelWidth > 0 && initialTray.PixelHeight > 0);
            Assert.Equal(Visibility.Collapsed, tray2.Visibility);

            designBox.SelectedIndex = 1;
            var compactToast = toastImage.Source;
            Assert.NotSame(initialToast, compactToast);
            designBox.SelectedIndex = 2;
            Assert.NotSame(compactToast, toastImage.Source);
            designBox.SelectedIndex = 3;
            Assert.NotSame(compactToast, toastImage.Source);
            designBox.SelectedIndex = 0;

            sizeBox.SelectedIndex = 0;
            var small = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(toastImage.Source);
            sizeBox.SelectedIndex = UiPreferences.OsdSizes.Length - 1;
            var large = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(toastImage.Source);
            Assert.True(large.PixelWidth > small.PixelWidth);
            Assert.True(large.PixelHeight > small.PixelHeight);

            posBox.SelectedIndex = 1;
            Assert.Equal(VerticalAlignment.Top, toastImage.VerticalAlignment);
            Assert.Contains(Loc.T("Top centre"), meta.Text);
            posBox.SelectedIndex = 3;
            Assert.Equal(System.Windows.HorizontalAlignment.Left, toastImage.HorizontalAlignment);
            Assert.Equal(VerticalAlignment.Bottom, toastImage.VerticalAlignment);
            posBox.SelectedIndex = 2;
            Assert.Equal(System.Windows.HorizontalAlignment.Right, toastImage.HorizontalAlignment);

            durationBox.SelectedIndex = UiPreferences.OsdDurations.Length - 1;
            Assert.Contains(Loc.F("{0} seconds", 4), meta.Text);

            var lastTray = tray1.Source;
            for (var i = 1; i < UiPreferences.TrayIconStyles.Length; i++)
            {
                trayBox.SelectedIndex = i;
                var currentTray = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(tray1.Source);
                Assert.True(currentTray.IsFrozen);
                Assert.NotSame(lastTray, currentTray);
                lastTray = currentTray;

                if (UiPreferences.TrayIconStyles[i] == "temperature")
                {
                    Assert.Equal(Visibility.Visible, tray2.Visibility);
                    var gpuTray = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(tray2.Source);
                    Assert.True(gpuTray.IsFrozen && gpuTray.PixelWidth > 0);
                }
                else
                {
                    Assert.Equal(Visibility.Collapsed, tray2.Visibility);
                }
            }

            trayBox.SelectedIndex = 1;
            var monoBefore = tray1.Source;
            var labelBefore = backdropText.Text;
            backdropBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.NotEqual(labelBefore, backdropText.Text);
            Assert.NotSame(monoBefore, tray1.Source);
        });
    }

    [Fact]
    public void SetupPage_SystemCategory_SlidesHorizontally()
    {
        StaUi.Run(() =>
        {
            var previousOverride = UiTransitionSettings.ClientAreaAnimationOverride;
            var previousForceOff = UiTransitionSettings.ForceOff;
            try
            {
                UiTransitionSettings.ClientAreaAnimationOverride = true;

                using var sandbox = HardwareSandbox.Use("anv15-52", new Dictionary<string, object?>
                {
                    ["PageTransitions"] = 1
                });

                UiTransitionSettings.ForceOff = false;
                UiTransitionSettings.Reload();
                Assert.True(UiTransitionSettings.EffectiveEnabled);

                var page = new SetupPage();
                using var unload = StaUi.AutoUnload(page);
                page.SelectCategory("system");

                var panel = Assert.IsAssignableFrom<FrameworkElement>(page.FindName("SetupSystemPanel"));
                var shift = Assert.IsType<TranslateTransform>(panel.RenderTransform);

                Assert.Equal(0, shift.Y);
                Assert.NotEqual(0, shift.X);
            }
            finally
            {
                UiTransitionSettings.ForceOff = previousForceOff;
                UiTransitionSettings.ClientAreaAnimationOverride = previousOverride;
                UiTransitionSettings.Reload();
            }
        });
    }
}
