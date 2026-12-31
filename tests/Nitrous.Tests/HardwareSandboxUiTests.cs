using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using Nitrous.Localization;
using Nitrous.Managers;
using Nitrous.Ui;
using Nitrous.Ui.Desktop.Pages;
using Xunit;

using Size = System.Windows.Size;
using ComboBox = System.Windows.Controls.ComboBox;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Nitrous.Tests;

/// <summary>
/// Constructs the real desktop pages under sandbox profiles and replays the two field bugs:
/// the Intel parse-time crash on the Scenes page, and the stale auto-off refusal that locked
/// the keyboard timeout box (and the 5-minute write the controller silently drops).
/// </summary>
public sealed class HardwareSandboxUiTests
{
    private static T Named<T>(FrameworkElement page, string name) where T : class =>
        Assert.IsType<T>(page.FindName(name));

    [Theory]
    [InlineData("anv15-52")]
    [InlineData("an16s-61")]
    [InlineData("anv15-41")]
    [InlineData("anv16-41")]
    public void ScenesPage_Constructs_UnderEveryProfile(string profile)
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use(profile);
            var page = new ScenesPage();
            page.Measure(new Size(1200, 800));
            page.Arrange(new Rect(0, 0, 1200, 800));
            Assert.NotNull(page.FindName("ScenesScroller"));
        });
    }

    [Fact]
    public void SetupPage_ChargeOnceButtonExistsUnderProfile()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52", new Dictionary<string, object?>
            {
                ["ChargeLimit"] = 1
            });
            var page = new SetupPage();
            page.Measure(new Size(1200, 800));
            page.Arrange(new Rect(0, 0, 1200, 800));
            var button = Named<System.Windows.Controls.Button>(page, "ChargeOnceButton");
            Assert.NotNull(button);
        });
    }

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
            page.SelectCategory("keys");

            var box = Named<ComboBox>(page, "KeyboardTimeoutBox");
            StaUi.PumpUntil(() => !page.IsKeyboardRefreshInFlight, 3000);

            Assert.Equal(4, box.Items.Count);
            Assert.True(box.IsEnabled);
            Assert.Equal(2, box.SelectedIndex); // 1 minute, as the controller reports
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
            page.SelectCategory("keys");

            var box = Named<ComboBox>(page, "KeyboardTimeoutBox");
            var status = Named<TextBlock>(page, "KeyboardTimeoutStatus");
            StaUi.PumpUntil(() => !page.IsKeyboardRefreshInFlight, 3000);
            Assert.Equal(2, box.SelectedIndex);

            // 5 minutes: the controller answers "done" but keeps reporting 60s, so the page must
            // say so, revert to the reported value, and stay enabled (the original lock-out bug).
            box.SelectedIndex = 3;
            StaUi.PumpUntil(() => status.Visibility == Visibility.Visible && !string.IsNullOrEmpty(status.Text), 3000);

            Assert.Contains(Loc.T("This controller did not store the value."), status.Text);
            Assert.True(box.IsEnabled);
            Assert.Equal(4, box.Items.Count);
            Assert.Equal(2, box.SelectedIndex); // controller-reported 60s
            Assert.Equal(60, SettingsManager.Get("KbBacklightTimeout", 0));
            Assert.False(SettingsManager.TryGet<int>("KbTimeoutRefused", out _));
            Assert.Equal(60, HardwareSandbox.Laptop.ReadKeyboardTimeout()!.Value.TimeoutSeconds);

            // 30 seconds stores on this controller. The handler collapses the status without
            // clearing its text, so assert visibility, not emptiness.
            box.SelectedIndex = 1;
            StaUi.PumpUntil(() => SettingsManager.Get("KbBacklightTimeout", 0) == 30, 3000);

            Assert.Equal(Visibility.Collapsed, status.Visibility);
            Assert.Equal(1, box.SelectedIndex);
            Assert.Equal(30, HardwareSandbox.Laptop.ReadKeyboardTimeout()!.Value.TimeoutSeconds);

            // And back to 1 minute.
            box.SelectedIndex = 2;
            StaUi.PumpUntil(() => SettingsManager.Get("KbBacklightTimeout", 0) == 60, 3000);

            Assert.Equal(60, HardwareSandbox.Laptop.ReadKeyboardTimeout()!.Value.TimeoutSeconds);
            Assert.True(box.IsEnabled);
        });
    }

    [Theory]
    [InlineData("anv15-52", Visibility.Visible)]    // EC HID, five brightness levels
    [InlineData("anv16-41", Visibility.Visible)]    // WMI brightness, five levels
    [InlineData("anv15-41", Visibility.Collapsed)]  // WMI reduced levels [0,50,100]: control hidden
    [InlineData("an16s-61", Visibility.Collapsed)]  // lighting controller present: card stays hidden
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
            page.SelectCategory("keys");

            var firmwareCard = Named<Border>(page, "KeyboardFirmwareCard");
            StaUi.PumpUntil(() => !page.IsKeyboardRefreshInFlight, 3000);
            page.UpdateLayout();
            Assert.Equal(expected, firmwareCard.Visibility);
        });
    }

    [Fact]
    public void ScenesPage_DescriptionBoxContentFitsOnFirstRender()
    {
        StaUi.Run(() =>
        {
            var scene = new Scene { Id = "daily-occasion", Name = "Daily", Description = "Balanced profile for everyday tasks" };
            var options = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };
            var seed = new Dictionary<string, object?>
            {
                [SceneStore.ScenesKey] = JsonSerializer.Serialize(new List<Scene> { scene }, options),
                ["ScenesSeeded"] = 1
            };
            using var sandbox = HardwareSandbox.Use("an16s-61", seed);

            var page = new ScenesPage();
            page.Visibility = Visibility.Visible;
            page.OnShown(); // Reload -> OpenEditor assigns the description, as on dashboard open
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var desc = Named<TextBox>(page, "SceneDescriptionBox");
            Assert.Equal(scene.Description, desc.Text);
            Assert.False(desc.IsKeyboardFocused);
            desc.ApplyTemplate();
            var host = Assert.IsType<ScrollViewer>(desc.Template!.FindName("PART_ContentHost", desc));
            Assert.True(host.ViewportHeight > 0, "Description content host has no viewport height.");
            Assert.True(host.ViewportHeight >= host.ExtentHeight - 0.01,
                $"Description text is clipped: viewport {host.ViewportHeight:F2} < extent {host.ExtentHeight:F2}.");
        });
    }

    [Fact]
    public void LightPage_An16s61_OnShownLoadsAsync_AndEnablesContent()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("an16s-61");

            var page = new LightPage();
            page.OnShown();
            StaUi.PumpUntil(() => !page.IsLoading, 3000);

            Assert.True(Named<Grid>(page, "LightContent").IsEnabled);
            Assert.Equal(Loc.T("Controller ready"), Named<TextBlock>(page, "LightStatusTag").Text);
            Assert.NotEmpty(Named<ComboBox>(page, "KbEffectBox").Items);
        });
    }

    private static bool ContainsText(DependencyObject node, string text)
    {
        if (node is TextBlock tb && tb.Text == text) return true;
        foreach (var child in LogicalTreeHelper.GetChildren(node))
            if (child is DependencyObject dep && ContainsText(dep, text)) return true;
        return false;
    }

    [Fact]
    public void ScenesPage_ExternalActiveChange_RefreshesIndicatorsAndPreservesEditor()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52", new Dictionary<string, object?> { ["ManageCpuPower"] = 0 });
            SceneStore.Save(SceneStore.Defaults());
            SettingsManager.Save(SceneStore.ActiveKey, "daily-occasion");

            var page = new ScenesPage();
            page.ShowEditorForCapture(); // opens Quiet (first default), not active
            Assert.Equal(Loc.T("Not active"), Named<TextBlock>(page, "EditorActiveText").Text);

            // Tray Auto-switch changes the active id directly, without SetActive/Request.
            SettingsManager.Save(SceneStore.ActiveKey, "quiet-occasion");

            Assert.True(page.RefreshActiveSceneState());
            Assert.Equal("Quiet occasion", Named<TextBlock>(page, "ActiveSceneNameText").Text);
            Assert.Equal(Loc.T("Active"), Named<TextBlock>(page, "EditorActiveText").Text);
            Assert.Equal("Quiet occasion", Named<TextBox>(page, "SceneNameBox").Text);

            var cards = Named<StackPanel>(page, "SceneCards");
            Assert.NotEmpty(cards.Children);
            Assert.True(ContainsText((DependencyObject)cards.Children[0], Loc.T("Active")));

            Assert.False(page.RefreshActiveSceneState());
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
            page.SelectCategory("theme");
            page.Tick();

            var toggle = Named<CheckBox>(page, "TogMonitorOverlay");
            Assert.False(toggle.IsChecked == true);

            // Tray/hotkey flips the setting directly; the open page must follow on its next tick.
            SettingsManager.Save(MonitorOverlayPreferences.EnabledKey, 1);
            page.Tick();
            Assert.True(toggle.IsChecked == true);
            if (page.FindName("HudControlsWrap") is FrameworkElement hudControls)
                Assert.True(hudControls.IsEnabled);

            SettingsManager.Save(MonitorOverlayPreferences.EnabledKey, 0);
            page.Tick();
            Assert.False(toggle.IsChecked == true);
            if (page.FindName("HudControlsWrap") is FrameworkElement hudControlsOff)
                Assert.False(hudControlsOff.IsEnabled);
        });
    }

    [Fact]
    public void SetupPage_Search_SectionsAndKeyboardNavigation()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52");
            var page = new SetupPage();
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

            // Navigate Down, then Up back to index 0, then Enter to activate theme_surfaces.
            void SendKey(System.Windows.Input.Key key)
            {
                var args = new System.Windows.Input.KeyEventArgs(
                    System.Windows.Input.Keyboard.PrimaryDevice,
                    System.Windows.PresentationSource.FromVisual(box) ?? new DummyPresentationSource(),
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
        protected override System.Windows.Media.CompositionTarget GetCompositionTargetCore() => null!;
        public override System.Windows.Media.Visual RootVisual { get; set; } = null!;
        public override bool IsDisposed => false;
    }

    [Fact]
    public void SetupPage_Search_EmptyStateShowsSuggestionsAndClickingChipSearches()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52");
            var page = new SetupPage();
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
    [InlineData("an16s-61", false)] // RGB lighting controller present: hidden immediately without visiting Keyboard tab
    [InlineData("anv15-52", true)]  // Non-RGB EC HID backlight: firmware sound pulse available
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
            var box = Named<TextBox>(page, "SetupSearchBox");
            var hitsPanel = Named<System.Windows.Controls.Primitives.UniformGrid>(page, "SetupSearchHits");

            box.Text = "pulse with sound";
            var ids = new List<string>();
            foreach (var child in hitsPanel.Children)
            {
                if (child is Border { Tag: string id })
                    ids.Add(id);
            }

            if (expectPresent)
                Assert.Contains("pulse_with_sound", ids);
            else
                Assert.DoesNotContain("pulse_with_sound", ids);

            box.Text = "backlight";
            ids.Clear();
            foreach (var child in hitsPanel.Children)
            {
                if (child is Border { Tag: string id })
                    ids.Add(id);
            }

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
            using var sandbox = HardwareSandbox.Use("anv15-52", new Dictionary<string, object?>
            {
                [MonitorOverlayPreferences.EnabledKey] = 1,
                [MonitorOverlayPreferences.DesignKey] = "Pill",
                [MonitorOverlayPreferences.LayoutKey] = "Horizontal",
                [MonitorOverlayPreferences.PositionKey] = "Top left",
                [MonitorOverlayPreferences.SizeKey] = 90,
                [MonitorOverlayPreferences.OpacityKey] = 100,
                [MonitorOverlayPreferences.ThermalColorKey] = 1,
                [MonitorOverlayPreferences.MetricsKey] = MonitorOverlayPreferences.DefaultMetricsString
            });

            var page = new SetupPage();
            page.SelectCategory("theme");
            Named<System.Windows.Controls.RadioButton>(page, "ThemeHudTab").IsChecked = true;
            page.Measure(new Size(1200, 820));
            page.Arrange(new Rect(0, 0, 1200, 820));
            page.UpdateLayout();

            var image = Named<System.Windows.Controls.Image>(page, "HudPreviewImage");
            var meta = Named<TextBlock>(page, "HudPreviewMetaText");
            var zoomBtn = Named<System.Windows.Controls.Button>(page, "HudPreviewZoomBtn");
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

            // Switch design to Meters, then Minimal.
            designBox.SelectedIndex = 4;
            var metersSource = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(image.Source);
            Assert.NotSame(initial, metersSource);
            designBox.SelectedIndex = 3;
            var minimalSource = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(image.Source);
            Assert.NotSame(metersSource, minimalSource);
            designBox.SelectedIndex = 2; // Pill

            // Size 80% -> 150% updates pixel dimensions upward.
            sizeBox.SelectedIndex = 0; // 80%
            var small = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(image.Source);
            sizeBox.SelectedIndex = MonitorOverlayPreferences.Sizes.Length - 1; // 150%
            var large = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(image.Source);
            Assert.True(large.PixelWidth > small.PixelWidth);
            Assert.True(large.PixelHeight > small.PixelHeight);

            // Position changes metadata text and alignment.
            posBox.SelectedIndex = 5; // Bottom right
            Assert.Contains(Loc.T("Bottom right"), meta.Text);

            // Thermal toggle re-renders.
            var thermalBefore = image.Source;
            thermalTog.IsChecked = false;
            Assert.NotSame(thermalBefore, image.Source);
            thermalTog.IsChecked = true;

            // Enabling all 18 metrics overflows horizontally -> Fit/1:1 button appears & toggles.
            foreach (var cb in FindCheckBoxes(metricsPanel))
                cb.IsChecked = true;
            page.UpdateLayout();
            Assert.Equal(Visibility.Visible, zoomBtn.Visibility);
            Assert.Equal("1:1", zoomBtn.Content);
            zoomBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal(Loc.T("Fit"), zoomBtn.Content);
            Assert.Contains("1:1", meta.Text);
            zoomBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal("1:1", zoomBtn.Content);

            // Switching to Vertical updates the bitmap and layout height.
            var horizSource = image.Source;
            layoutBox.SelectedIndex = 1;
            Assert.NotSame(horizSource, image.Source);
            Assert.True(Named<Grid>(page, "HudPreviewViewport").Height >= 132.0);

            // Backdrop toggle switches Dark <-> Light.
            var beforeBackdrop = backdropText.Text;
            backdropBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.NotEqual(beforeBackdrop, backdropText.Text);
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

            // Switch designs.
            designBox.SelectedIndex = 1; // Compact
            var compactToast = toastImage.Source;
            Assert.NotSame(initialToast, compactToast);
            designBox.SelectedIndex = 2; // Minimal
            Assert.NotSame(compactToast, toastImage.Source);
            designBox.SelectedIndex = 3; // Nitro
            Assert.NotSame(compactToast, toastImage.Source);
            designBox.SelectedIndex = 0; // Card

            // Size 80% -> 120% grows pixel dimensions.
            sizeBox.SelectedIndex = 0; // 80%
            var small = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(toastImage.Source);
            sizeBox.SelectedIndex = UiPreferences.OsdSizes.Length - 1; // 120%
            var large = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(toastImage.Source);
            Assert.True(large.PixelWidth > small.PixelWidth);
            Assert.True(large.PixelHeight > small.PixelHeight);

            // Position & duration update alignment and metadata footer.
            posBox.SelectedIndex = 1; // Top centre
            Assert.Equal(VerticalAlignment.Top, toastImage.VerticalAlignment);
            Assert.Contains(Loc.T("Top centre"), meta.Text);
            posBox.SelectedIndex = 3; // Bottom left
            Assert.Equal(System.Windows.HorizontalAlignment.Left, toastImage.HorizontalAlignment);
            Assert.Equal(VerticalAlignment.Bottom, toastImage.VerticalAlignment);
            posBox.SelectedIndex = 2; // Bottom right
            Assert.Equal(System.Windows.HorizontalAlignment.Right, toastImage.HorizontalAlignment);

            durationBox.SelectedIndex = UiPreferences.OsdDurations.Length - 1; // 4 seconds
            Assert.Contains(Loc.F("{0} seconds", 4), meta.Text);

            // Cycle through all 5 tray icon styles.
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

            // On monochrome icon, toggling backdrop flips Dark <-> Light and re-renders ink.
            trayBox.SelectedIndex = 1; // nitrous-mono
            var monoBefore = tray1.Source;
            var labelBefore = backdropText.Text;
            backdropBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.NotEqual(labelBefore, backdropText.Text);
            Assert.NotSame(monoBefore, tray1.Source);
        });
    }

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

            var vm = new DashboardViewModel();
            Assert.Equal(Loc.T("Apply"), vm.DesktopApplyBtnText);

            var page = new SiliconPage { DataContext = vm, Visibility = Visibility.Visible };
            page.Measure(new Size(1240, 900));
            page.Arrange(new Rect(0, 0, 1240, 900));
            page.UpdateLayout();

            _ = Named<TextBox>(page, "CpuPowerCapInput");
            _ = Named<TextBox>(page, "CpuPowerCapBurstInput");
            _ = Named<TextBox>(page, "CpuPowerCapTdcInput");
            var coreInput = Named<TextBox>(page, "GpuCoreInput");
            var memInput = Named<TextBox>(page, "GpuMemoryInput");
            var clockInput = Named<TextBox>(page, "GpuClockInput");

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
            Assert.Equal(Loc.F("{0} MHz", 300), vm.GpuClockMinimumText);
            Assert.Equal(Loc.F("{0} MHz", vm.GpuClockMaximum), vm.GpuClockMaximumText);
            clockInput.Text = "not-a-number";
            clockInput.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert.Equal(vm.GpuClockLimitText, clockInput.Text);
        });
    }
}
