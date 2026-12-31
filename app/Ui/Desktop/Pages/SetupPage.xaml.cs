using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using Nitrous.Diagnostics;
using Nitrous.Enums;
using Nitrous.Helpers;
using Nitrous.Localization;
using Nitrous.Managers;
using Nitrous.Ui.Charts;
using Nitrous.Ui.Theme;

using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using Brushes = System.Windows.Media.Brushes;
using Size = System.Windows.Size;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;
using CheckBox = System.Windows.Controls.CheckBox;
using MessageBox = System.Windows.MessageBox;
using UserControl = System.Windows.Controls.UserControl;

namespace Nitrous.Ui.Desktop.Pages;

/// <summary>The SETUP page: the five categories, including this window's own theme surface.</summary>
public sealed partial class SetupPage : UserControl
{
    public SetupPage()
    {
        InitializeComponent();

        // The toast/tray lists never change while the app runs; only their selection does.
        BuildOverlayChoices();
        InitializeStickyKeys();
        InitializeWindowsKeyLock();
        _windowsKeyLockSignal = WindowsKeyLockChangeSignal.CreateReceiver();
        _windowsKeyLockWait = ThreadPool.RegisterWaitForSingleObject(_windowsKeyLockSignal, (_, _) =>
        {
            try { Dispatcher.BeginInvoke(new Action(RefreshWindowsKeyLock)); }
            catch (InvalidOperationException) { }
            catch (TaskCanceledException) { }
        }, null, Timeout.Infinite, executeOnlyOnce: false);

        SetupScroller.VerticalScrollBarVisibility = SettingsProfile.Get("ShowScrollbars", 1) == 1
            ? ScrollBarVisibility.Auto
            : ScrollBarVisibility.Hidden;

        SetupChargeLimitRun.Text = Loc.T("Off");
        AboutVersionText.Text = Loc.F("Nitrous {0}", UpdateManager.CurrentVersion);
        AboutBuildText.Text = string.IsNullOrEmpty(AppVersion.Commit) ? string.Empty : Loc.F("Build {0}", AppVersion.Commit);
        Unloaded += (_, _) =>
        {
            ClearActiveHighlight();
            _overlayOpacityDebouncer.Flush();
            _overlayOpacityDebouncer.Dispose();
            foreach (var debouncer in _micPinDebouncers.Values)
            {
                debouncer.Flush();
                debouncer.Dispose();
            }
            _micPinDebouncers.Clear();
            _windowsKeyLockWait?.Unregister(null);
            _windowsKeyLockWait = null;
            _windowsKeyLockSignal?.Dispose();
            _windowsKeyLockSignal = null;
        };
    }

    private void OpenLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string url }) AppLinks.Open(url);
    }

    private DashboardViewModel? Vm => DataContext as DashboardViewModel;

    /// <summary>The window this page is part of, for the settings that belong to the window itself.</summary>
    internal DesktopDashboard? Shell => Window.GetWindow(this) as DesktopDashboard;

    internal void SetScrollbars(ScrollBarVisibility mode) => SetupScroller.VerticalScrollBarVisibility = mode;

    /// <summary>The DASH footer row repeats the charge limit, which the window refreshes each tick.</summary>
    internal void SetChargeLimitText(string text) => SetupChargeLimitRun.Text = text;

    /// <summary>The categories that need a periodic read while they are open.</summary>
    internal void Tick()
    {
        if (SetupThemeTab.IsChecked == true) SyncMonitorOverlayToggle();
        if (SetupSoundTab.IsChecked == true) RefreshMicrophones();
        if (SetupPowerTab.IsChecked == true)
        {
            UpdateAppProfileActiveText();
            if (++_calibrationTick >= 10)
            {
                _calibrationTick = 0;
                RefreshBatteryCalibration();
            }
        }
    }

    /// <summary>Opens a category by name, for the capture path.</summary>
    internal void SelectCategory(string name)
    {
        if (name == "about") SetupAboutTab.IsChecked = true;
        else if (name == "theme") SetupThemeTab.IsChecked = true;
        else if (name == "sound") SetupSoundTab.IsChecked = true;
        else if (name == "keys") SetupKeysTab.IsChecked = true;
        else if (name == "system") SetupSystemTab.IsChecked = true;
        else SetupPowerTab.IsChecked = true;
    }

    internal void ScrollToOverlayForCapture()
    {
        if (ThemeHudTab is not null) ThemeHudTab.IsChecked = true;
        UpdateLayout();
        if (SetupScroller.Content is FrameworkElement content && HardwareOverlayCard is not null)
        {
            var top = HardwareOverlayCard.TransformToAncestor(content)
                .Transform(new System.Windows.Point(0, 0)).Y;
            SetupScroller.ScrollToVerticalOffset(Math.Max(0, top - 8));
        }
    }

    private void ThemeSubTab_Checked(object sender, RoutedEventArgs e)
    {
        if (ThemeLookPanel is null || ThemeHudPanel is null) return;
        var look = ThemeLookTab.IsChecked == true;
        ThemeLookPanel.Visibility = look ? Visibility.Visible : Visibility.Collapsed;
        ThemeHudPanel.Visibility = look ? Visibility.Collapsed : Visibility.Visible;
        if (!look)
        {
            UpdateHudPreview();
            UpdateToastPreview();
        }
    }

    private void CalibrationTurnOffLimit_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) vm.ChargeLimit = false;
    }

    private async void ChargeOnce_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is DashboardViewModel vm) await vm.ToggleChargeOnceAsync();
    }

    private static IEnumerable<CheckBox> MetricCheckBoxes(DependencyObject root)
    {
        if (root is not System.Windows.Controls.Panel panel) yield break;
        foreach (var child in panel.Children)
        {
            if (child is CheckBox cb && cb.Tag is string)
                yield return cb;
            else if (child is DependencyObject nested)
                foreach (var inner in MetricCheckBoxes(nested))
                    yield return inner;
        }
    }

    private void UpdateHudPreview(bool snapScroll = false)
    {
        if (HudPreviewImage is null || MonitorMetricsGrid is null) return;
        var on = TogMonitorOverlay.IsChecked == true;
        if (HudControlsWrap is not null)
        {
            HudControlsWrap.IsEnabled = on;
            HudControlsWrap.Opacity = on ? 1.0 : 0.4;
        }

        if (HudPreviewViewport is not null)
            HudPreviewViewport.Opacity = on ? 1.0 : 0.4;
        if (HudPreviewFooter is not null)
            HudPreviewFooter.Opacity = on ? 1.0 : 0.55;

        var config = ReadHudPreviewConfig();
        var dpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var renderScale = (float)Math.Clamp(double.IsFinite(dpiScale) ? Math.Max(2.0, dpiScale) : 2.0, 2.0, 4.0);
        var profile = _toastPreviewProfile;
        var modeColorArgb = ModeColors.For(profile).ToArgb();
        var palette = MonitorOverlayPreferences.ResolveThemePalette(config.ThemeMode, config.OpacityPercent);
        var (labelFont, valueFont) = MonitorOverlayPreferences.ResolveFontFamilies(config.FontChoice);

        var signature = $"{(int)config.Design}|{(int)config.Layout}|{config.SizePercent}|{config.OpacityPercent}|" +
                        $"{(int)config.ThemeMode}|{palette.IsLight}|{palette.Background.ToArgb()}|{palette.Accent.ToArgb()}|" +
                        $"{labelFont}|{valueFont}|{config.ThermalColor}|{(int)config.Metrics}|" +
                        $"{TemperatureDisplay.UseFahrenheit}|{(int)profile}|{modeColorArgb}|{Loc.Code}|{renderScale:0.##}";

        if (HudPreviewImage.Source is null || !string.Equals(signature, _hudPreviewRenderSignature, StringComparison.Ordinal))
        {
            using var rendered = HardwareOverlayForm.RenderPreviewResult(
                in config,
                renderScale,
                HardwareOverlayForm.CreatePreviewSnapshot(profile));
            HudPreviewImage.Source = BitmapToFrozenSource(rendered.Bitmap, renderScale);
            _hudPreviewLogicalW = rendered.LogicalWidth;
            _hudPreviewLogicalH = rendered.LogicalHeight;
            _hudPreviewPaletteIsLight = rendered.Palette.IsLight;
            _hudPreviewRenderSignature = signature;
        }

        _hudPreviewLayout = config.Layout;
        _hudPreviewPosition = config.Position;
        _hudPreviewHasMetrics = config.Metrics != MonitorMetric.None;

        ApplyHudPreviewBackdrop();
        ApplyHudPreviewLayout(snapScroll);
    }

    private MonitorOverlayConfig ReadHudPreviewConfig()
    {
        var design = MonitorDesignBox?.SelectedIndex is >= 0
            ? (OverlayDesign)Math.Clamp(MonitorDesignBox.SelectedIndex, 0, MonitorOverlayPreferences.Designs.Length - 1)
            : MonitorOverlayPreferences.Design;
        var layout = MonitorLayoutBox?.SelectedIndex is >= 0
            ? (OverlayLayout)Math.Clamp(MonitorLayoutBox.SelectedIndex, 0, MonitorOverlayPreferences.Layouts.Length - 1)
            : MonitorOverlayPreferences.Layout;
        var position = MonitorPositionBox?.SelectedIndex is >= 0
            ? MonitorOverlayPreferences.Positions[Math.Min(MonitorPositionBox.SelectedIndex, MonitorOverlayPreferences.Positions.Length - 1)]
            : MonitorOverlayPreferences.Position;
        var sizePercent = MonitorSizeBox?.SelectedIndex is >= 0
            ? MonitorOverlayPreferences.Sizes[Math.Min(MonitorSizeBox.SelectedIndex, MonitorOverlayPreferences.Sizes.Length - 1)]
            : MonitorOverlayPreferences.SizePercent;
        var opacityPercent = MonitorOpacitySlider is not null
            ? Math.Clamp((int)Math.Round(MonitorOpacitySlider.Value), 0, 100)
            : MonitorOverlayPreferences.OpacityPercent;
        var themeMode = MonitorThemeBox?.SelectedIndex is >= 0
            ? (OverlayThemeMode)Math.Clamp(MonitorThemeBox.SelectedIndex, 0, MonitorOverlayPreferences.ThemeModes.Length - 1)
            : MonitorOverlayPreferences.ThemeMode;
        var fontChoice = MonitorFontBox?.SelectedItem is ComboBoxItem { Tag: string fontTag }
            ? fontTag
            : MonitorOverlayPreferences.FontChoice;
        var thermalOn = TogMonitorThermalColor is not null
            ? TogMonitorThermalColor.IsChecked == true
            : MonitorOverlayPreferences.ThermalColor;

        var metrics = MonitorMetric.None;
        foreach (var cb in MetricCheckBoxes(MonitorMetricsGrid))
        {
            if (cb.IsChecked == true && cb.Tag is string id)
                metrics |= MonitorOverlayPreferences.ParseMetrics(id);
        }

        return new MonitorOverlayConfig(
            Enabled: TogMonitorOverlay.IsChecked == true,
            Design: design,
            Layout: layout,
            Position: position,
            SizePercent: sizePercent,
            OpacityPercent: opacityPercent,
            ThemeMode: themeMode,
            FontChoice: fontChoice,
            IntervalMs: MonitorOverlayPreferences.IntervalMs,
            ThermalColor: thermalOn,
            Metrics: metrics);
    }

    internal readonly record struct HudPreviewLayoutResult(
        double ViewportHeight,
        double DisplayWidth,
        double DisplayHeight,
        double ScaleFactor,
        bool Overflows,
        bool NeedsHScroll,
        bool NeedsVScroll,
        System.Windows.HorizontalAlignment HorizontalAlign,
        VerticalAlignment VerticalAlign);

    private double PreviewHostScale() => Shell is not null
        ? Math.Clamp(SettingsProfile.Get("UiScale", 100), 50, 200) / 100.0 * DesktopDashboard.DesktopScaleBase
        : 1.0;

    /// <summary>
    /// Computes preview viewport height, Fit/1:1 scaling, alignment, and scrollbar state.
    /// Compensates for <paramref name="hostScale"/> so 1:1 matches actual on-screen DIPs.
    /// </summary>
    internal static HudPreviewLayoutResult ComputeHudPreviewLayout(
        double logicalW,
        double logicalH,
        double viewportWidth,
        OverlayLayout layout,
        string position,
        bool actualSizeMode,
        double hostScale = 1.0)
    {
        const double padX = 20.0; // Scroller left + right margin (10 + 10)
        const double padY = 20.0; // Scroller top + bottom margin (8 + 12)

        var scaleDiv = hostScale > 0.01 ? hostScale : 1.0;
        var targetW = Math.Max(1.0, logicalW) / scaleDiv;
        var targetH = Math.Max(1.0, logicalH) / scaleDiv;

        var hAlign = position.EndsWith("centre", StringComparison.OrdinalIgnoreCase)
            ? System.Windows.HorizontalAlignment.Center
            : position.EndsWith("right", StringComparison.OrdinalIgnoreCase)
                ? System.Windows.HorizontalAlignment.Right
                : System.Windows.HorizontalAlignment.Left;
        var vAlign = position.StartsWith("Bottom", StringComparison.OrdinalIgnoreCase)
            ? VerticalAlignment.Bottom
            : VerticalAlignment.Top;

        var viewportHeight = layout == OverlayLayout.Vertical
            ? Math.Clamp(Math.Ceiling(targetH) + padY, 132.0, 232.0)
            : Math.Max(84.0, Math.Ceiling(targetH) + padY);

        var availW = Math.Max(120.0, (viewportWidth > 0 ? viewportWidth : 580.0) - padX);
        var availH = Math.Max(60.0, viewportHeight - padY);

        var overflows = targetW > availW + 0.5 || targetH > availH + 0.5;
        if (!overflows)
        {
            return new HudPreviewLayoutResult(
                viewportHeight, targetW, targetH, 1.0, false, false, false, hAlign, vAlign);
        }

        if (!actualSizeMode)
        {
            var scale = Math.Min(1.0, Math.Min(availW / targetW, availH / targetH));
            return new HudPreviewLayoutResult(
                viewportHeight,
                Math.Max(1.0, targetW * scale),
                Math.Max(1.0, targetH * scale),
                scale,
                true,
                false,
                false,
                hAlign,
                vAlign);
        }

        var needsH = targetW > availW + 0.5;
        var needsV = targetH > availH + 0.5;
        return new HudPreviewLayoutResult(
            viewportHeight,
            targetW,
            targetH,
            1.0,
            true,
            needsH,
            needsV,
            needsH ? System.Windows.HorizontalAlignment.Left : hAlign,
            needsV ? VerticalAlignment.Top : vAlign);
    }

    private void ApplyHudPreviewLayout(bool snapScroll = false)
    {
        if (HudPreviewViewport is null || HudPreviewImage is null || HudPreviewScroller is null) return;

        var viewportWidth = HudPreviewViewport.ActualWidth > 0
            ? HudPreviewViewport.ActualWidth
            : HudPreviewFrame?.ActualWidth > 0
                ? Math.Max(120.0, HudPreviewFrame.ActualWidth - 2.0)
                : 580.0;

        var result = ComputeHudPreviewLayout(
            _hudPreviewLogicalW,
            _hudPreviewLogicalH,
            viewportWidth,
            _hudPreviewLayout,
            _hudPreviewPosition,
            _hudPreviewActualSize,
            PreviewHostScale());

        _hudPreviewOverflows = result.Overflows;
        HudPreviewViewport.Height = result.ViewportHeight;
        HudPreviewImage.Width = result.DisplayWidth;
        HudPreviewImage.Height = result.DisplayHeight;
        HudPreviewImage.HorizontalAlignment = result.HorizontalAlign;
        HudPreviewImage.VerticalAlignment = result.VerticalAlign;

        HudPreviewScroller.HorizontalScrollBarVisibility = result.NeedsHScroll
            ? ScrollBarVisibility.Auto
            : ScrollBarVisibility.Disabled;
        HudPreviewScroller.VerticalScrollBarVisibility = result.NeedsVScroll
            ? ScrollBarVisibility.Auto
            : ScrollBarVisibility.Disabled;
        HudPreviewScroller.Cursor = result.NeedsHScroll || result.NeedsVScroll
            ? System.Windows.Input.Cursors.Hand
            : System.Windows.Input.Cursors.Arrow;

        if (HudPreviewZoomBtn is not null)
        {
            HudPreviewZoomBtn.Visibility = result.Overflows ? Visibility.Visible : Visibility.Collapsed;
            HudPreviewZoomBtn.Content = _hudPreviewActualSize ? Loc.T("Fit") : "1:1";
            HudPreviewZoomBtn.ToolTip = Loc.T(_hudPreviewActualSize
                ? "Scale to fit the entire overlay in the preview"
                : "Inspect at actual 1:1 size (drag to pan)");
        }

        if (HudPreviewMetaText is not null)
        {
            if (!_hudPreviewHasMetrics)
            {
                HudPreviewMetaText.Text = Loc.T("Pick a sensor below");
            }
            else if (result.Overflows && !_hudPreviewActualSize)
            {
                HudPreviewMetaText.Text =
                    $"{Loc.T(_hudPreviewPosition)} · {_hudPreviewLogicalW} × {_hudPreviewLogicalH} px · {(int)Math.Round(result.ScaleFactor * 100)}%";
            }
            else if (result.Overflows && _hudPreviewActualSize)
            {
                HudPreviewMetaText.Text =
                    $"{Loc.T(_hudPreviewPosition)} · {_hudPreviewLogicalW} × {_hudPreviewLogicalH} px · 1:1";
            }
            else
            {
                HudPreviewMetaText.Text =
                    $"{Loc.T(_hudPreviewPosition)} · {_hudPreviewLogicalW} × {_hudPreviewLogicalH} px";
            }
        }

        if (snapScroll && _hudPreviewActualSize && (result.NeedsHScroll || result.NeedsVScroll))
        {
            if (HudPreviewScroller.ActualWidth > 0)
            {
                HudPreviewScroller.UpdateLayout();
                ApplyHudSnapScroll();
            }
            else
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(ApplyHudSnapScroll));
            }
        }
        else if (!result.NeedsHScroll && HudPreviewScroller.HorizontalOffset != 0)
        {
            HudPreviewScroller.ScrollToHorizontalOffset(0);
        }
        else if (!result.NeedsVScroll && HudPreviewScroller.VerticalOffset != 0)
        {
            HudPreviewScroller.ScrollToVerticalOffset(0);
        }
    }

    private void ApplyHudSnapScroll()
    {
        if (HudPreviewScroller is null) return;

        if (HudPreviewScroller.ScrollableWidth > 0)
        {
            var hTarget = _hudPreviewPosition.EndsWith("right", StringComparison.OrdinalIgnoreCase)
                ? HudPreviewScroller.ScrollableWidth
                : _hudPreviewPosition.EndsWith("centre", StringComparison.OrdinalIgnoreCase)
                    ? HudPreviewScroller.ScrollableWidth * 0.5
                    : 0.0;
            HudPreviewScroller.ScrollToHorizontalOffset(hTarget);
        }

        if (HudPreviewScroller.ScrollableHeight > 0)
        {
            var vTarget = _hudPreviewPosition.StartsWith("Bottom", StringComparison.OrdinalIgnoreCase)
                ? HudPreviewScroller.ScrollableHeight
                : 0.0;
            HudPreviewScroller.ScrollToVerticalOffset(vTarget);
        }
    }

    private void ApplyHudPreviewBackdrop()
    {
        if (HudPreviewSceneBase is null || HudPreviewSceneGlow is null ||
            HudPreviewSceneGrid is null || HudPreviewTaskbar is null || HudPreviewTaskbarPill is null)
            return;

        var lightScene = _hudPreviewBackdropOverride ?? _hudPreviewPaletteIsLight;
        var set = lightScene ? LightBackdrop : DarkBackdrop;

        HudPreviewSceneBase.Background = set.Base;
        HudPreviewSceneGlow.Background = set.Glow;
        HudPreviewSceneGrid.Background = set.Grid;
        HudPreviewTaskbar.Background = set.Taskbar;
        HudPreviewTaskbarPill.Background = set.TaskbarPill;

        if (HudPreviewBackdropDot is not null)
        {
            HudPreviewBackdropDot.Fill = set.DotFill;
            HudPreviewBackdropDot.Stroke = set.DotStroke;
        }
        if (HudPreviewBackdropText is not null)
            HudPreviewBackdropText.Text = Loc.T(lightScene ? "Light" : "Dark");
        if (HudPreviewBackdropBtn is not null)
            HudPreviewBackdropBtn.ToolTip = Loc.T("Switch dark or light preview backdrop");
    }

    private void UpdateHudPreviewClip()
    {
        if (HudPreviewFrame is null || HudPreviewClipHost is null) return;
        var w = HudPreviewClipHost.ActualWidth;
        var h = HudPreviewClipHost.ActualHeight;
        if (w <= 0 || h <= 0) return;

        var radius = Math.Max(0.0, HudPreviewFrame.CornerRadius.TopLeft - 1.0);
        HudPreviewClipHost.Clip = new RectangleGeometry(new Rect(0, 0, w, h), radius, radius);
    }

    private static System.Windows.Media.Imaging.BitmapSource BitmapToFrozenSource(
        System.Drawing.Bitmap bitmap, float renderScale)
    {
        var isPremultiplied = bitmap.PixelFormat == System.Drawing.Imaging.PixelFormat.Format32bppPArgb;
        var gdiFormat = isPremultiplied
            ? System.Drawing.Imaging.PixelFormat.Format32bppPArgb
            : System.Drawing.Imaging.PixelFormat.Format32bppArgb;
        var wpfFormat = isPremultiplied ? PixelFormats.Pbgra32 : PixelFormats.Bgra32;

        var rect = new System.Drawing.Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(
            rect,
            System.Drawing.Imaging.ImageLockMode.ReadOnly,
            gdiFormat);
        try
        {
            var byteCount = data.Stride * bitmap.Height;
            var pixels = new byte[byteCount];
            Marshal.Copy(data.Scan0, pixels, 0, byteCount);
            var dpi = 96.0 * renderScale;
            var source = System.Windows.Media.Imaging.BitmapSource.Create(
                bitmap.Width,
                bitmap.Height,
                dpi,
                dpi,
                wpfFormat,
                null,
                pixels,
                data.Stride);
            source.Freeze();
            return source;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private void HudPreviewFrame_SizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateHudPreviewClip();

    private void HudPreviewViewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Math.Abs(e.NewSize.Width - _hudPreviewLastViewportWidth) <= 0.5)
            return;
        _hudPreviewLastViewportWidth = e.NewSize.Width;
        if (_hudPreviewLogicalW > 0)
            ApplyHudPreviewLayout();
    }

    private void HudPreviewZoom_Click(object sender, RoutedEventArgs e)
    {
        _hudPreviewActualSize = !_hudPreviewActualSize;
        ApplyHudPreviewLayout(snapScroll: true);
    }

    private void HudPreviewViewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || !_hudPreviewOverflows) return;
        _hudPreviewActualSize = !_hudPreviewActualSize;
        ApplyHudPreviewLayout(snapScroll: true);
        e.Handled = true;
    }

    private void HudPreviewBackdrop_Click(object sender, RoutedEventArgs e)
    {
        var current = _hudPreviewBackdropOverride ?? _hudPreviewPaletteIsLight;
        _hudPreviewBackdropOverride = !current;
        ApplyHudPreviewBackdrop();
    }

    private void HudPreviewScroller_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (HudPreviewScroller is null) return;

        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 && HudPreviewScroller.ScrollableWidth > 0)
        {
            var next = Math.Clamp(HudPreviewScroller.HorizontalOffset - e.Delta * 0.5, 0, HudPreviewScroller.ScrollableWidth);
            HudPreviewScroller.ScrollToHorizontalOffset(next);
            e.Handled = true;
            return;
        }

        if (HudPreviewScroller.ScrollableHeight > 0)
        {
            var scrollingUp = e.Delta > 0;
            var canScroll = scrollingUp
                ? HudPreviewScroller.VerticalOffset > 0.5
                : HudPreviewScroller.VerticalOffset < HudPreviewScroller.ScrollableHeight - 0.5;
            if (canScroll)
                return;
        }

        // Do not trap page scrolling when the preview has nothing left to scroll.
        e.Handled = true;
        if (SetupScroller is not null)
        {
            var forwarded = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = UIElement.MouseWheelEvent,
                Source = HudPreviewScroller
            };
            SetupScroller.RaiseEvent(forwarded);
        }
    }

    private void HudPreviewScroller_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (HudPreviewScroller is null || e.ClickCount >= 2) return;
        if (HudPreviewScroller.ScrollableWidth <= 0 && HudPreviewScroller.ScrollableHeight <= 0) return;
        if (IsInsideScrollBar(e.OriginalSource as DependencyObject)) return;

        _hudPanning = true;
        _hudPanOrigin = e.GetPosition(HudPreviewScroller);
        _hudPanOffset = new System.Windows.Point(HudPreviewScroller.HorizontalOffset, HudPreviewScroller.VerticalOffset);
        HudPreviewScroller.CaptureMouse();
        HudPreviewScroller.Cursor = System.Windows.Input.Cursors.SizeAll;
        e.Handled = true;
    }

    private void HudPreviewScroller_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_hudPanning || HudPreviewScroller is null) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndHudPan();
            return;
        }

        var pos = e.GetPosition(HudPreviewScroller);
        var dx = pos.X - _hudPanOrigin.X;
        var dy = pos.Y - _hudPanOrigin.Y;
        if (HudPreviewScroller.ScrollableWidth > 0)
            HudPreviewScroller.ScrollToHorizontalOffset(Math.Clamp(_hudPanOffset.X - dx, 0, HudPreviewScroller.ScrollableWidth));
        if (HudPreviewScroller.ScrollableHeight > 0)
            HudPreviewScroller.ScrollToVerticalOffset(Math.Clamp(_hudPanOffset.Y - dy, 0, HudPreviewScroller.ScrollableHeight));
        e.Handled = true;
    }

    private void HudPreviewScroller_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_hudPanning) return;
        EndHudPan();
        e.Handled = true;
    }

    private void HudPreviewScroller_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_hudPanning)
            EndHudPan();
    }

    private void EndHudPan()
    {
        _hudPanning = false;
        if (HudPreviewScroller is null) return;
        if (HudPreviewScroller.IsMouseCaptured)
            HudPreviewScroller.ReleaseMouseCapture();
        HudPreviewScroller.Cursor = HudPreviewScroller.ScrollableWidth > 0 || HudPreviewScroller.ScrollableHeight > 0
            ? System.Windows.Input.Cursors.Hand
            : System.Windows.Input.Cursors.Arrow;
    }

    private static bool IsInsideScrollBar(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is System.Windows.Controls.Primitives.ScrollBar)
                return true;
            source = source is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    private sealed record BackdropBrushSet(
        Brush Base,
        Brush Glow,
        Brush Grid,
        Brush Taskbar,
        Brush TaskbarPill,
        Brush DotFill,
        Brush DotStroke);

    private static readonly BackdropBrushSet DarkBackdrop = CreateBackdropBrushes(isLight: false);
    private static readonly BackdropBrushSet LightBackdrop = CreateBackdropBrushes(isLight: true);

    private static BackdropBrushSet CreateBackdropBrushes(bool isLight)
    {
        var baseGrad = isLight
            ? new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromRgb(0xE8, 0xEE, 0xF6), 0.0),
                    new(Color.FromRgb(0xDA, 0xE2, 0xEE), 0.55),
                    new(Color.FromRgb(0xEA, 0xF0, 0xF8), 1.0)
                },
                new System.Windows.Point(0, 0),
                new System.Windows.Point(1, 1))
            : new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromRgb(0x0E, 0x13, 0x20), 0.0),
                    new(Color.FromRgb(0x16, 0x1B, 0x2B), 0.55),
                    new(Color.FromRgb(0x0E, 0x14, 0x1F), 1.0)
                },
                new System.Windows.Point(0, 0),
                new System.Windows.Point(1, 1));
        baseGrad.Freeze();

        var glowGroup = new DrawingGroup();
        var glow1 = new RadialGradientBrush(
            isLight ? Color.FromArgb(0x32, 0x8B, 0x5C, 0xF6) : Color.FromArgb(0x2E, 0xB3, 0x88, 0xFF),
            Color.FromArgb(0x00, 0xB3, 0x88, 0xFF));
        glow1.Freeze();
        var glow2 = new RadialGradientBrush(
            isLight ? Color.FromArgb(0x28, 0x06, 0xB6, 0xD4) : Color.FromArgb(0x24, 0x2F, 0xD4, 0xE6),
            Color.FromArgb(0x00, 0x2F, 0xD4, 0xE6));
        glow2.Freeze();
        glowGroup.Children.Add(new GeometryDrawing(glow1, null, new EllipseGeometry(new System.Windows.Point(0.22, 0.25), 0.48, 0.72)));
        glowGroup.Children.Add(new GeometryDrawing(glow2, null, new EllipseGeometry(new System.Windows.Point(0.82, 0.78), 0.46, 0.70)));
        var glowBrush = new DrawingBrush(glowGroup)
        {
            Stretch = Stretch.Fill,
            Viewbox = new Rect(0, 0, 1, 1),
            ViewboxUnits = BrushMappingMode.Absolute
        };
        glowBrush.Freeze();

        var gridPen = new System.Windows.Media.Pen(
            new SolidColorBrush(isLight ? Color.FromArgb(0x15, 0x0F, 0x17, 0x2A) : Color.FromArgb(0x13, 0xFF, 0xFF, 0xFF)),
            1.0);
        gridPen.Freeze();
        var gridGeo = new GeometryGroup();
        gridGeo.Children.Add(new LineGeometry(new System.Windows.Point(0, 0), new System.Windows.Point(20, 0)));
        gridGeo.Children.Add(new LineGeometry(new System.Windows.Point(0, 0), new System.Windows.Point(0, 20)));
        var gridDrawing = new GeometryDrawing(null, gridPen, gridGeo);
        var gridBrush = new DrawingBrush(gridDrawing)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 20, 20),
            ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 20, 20),
            ViewboxUnits = BrushMappingMode.Absolute
        };
        gridBrush.Freeze();

        var taskbar = new SolidColorBrush(isLight ? Color.FromArgb(0x38, 0x0F, 0x17, 0x2A) : Color.FromArgb(0x8A, 0x07, 0x09, 0x0F));
        taskbar.Freeze();
        var taskbarPill = new SolidColorBrush(isLight ? Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
        taskbarPill.Freeze();
        var dotFill = new SolidColorBrush(isLight ? Color.FromRgb(0xE8, 0xEE, 0xF6) : Color.FromRgb(0x17, 0x1C, 0x2B));
        dotFill.Freeze();
        var dotStroke = new SolidColorBrush(isLight ? Color.FromRgb(0x64, 0x74, 0x8B) : Color.FromRgb(0x6E, 0x78, 0x94));
        dotStroke.Freeze();

        return new BackdropBrushSet(baseGrad, glowBrush, gridBrush, taskbar, taskbarPill, dotFill, dotStroke);
    }

    private string _hudPreviewRenderSignature = string.Empty;
    private int _hudPreviewLogicalW = 1;
    private int _hudPreviewLogicalH = 1;
    private OverlayLayout _hudPreviewLayout;
    private string _hudPreviewPosition = MonitorOverlayPreferences.Positions[0];
    private bool _hudPreviewPaletteIsLight;
    private bool _hudPreviewHasMetrics;
    private bool _hudPreviewActualSize;
    private bool _hudPreviewOverflows;
    private bool? _hudPreviewBackdropOverride;
    private double _hudPreviewLastViewportWidth;
    private bool _hudPanning;
    private System.Windows.Point _hudPanOrigin;
    private System.Windows.Point _hudPanOffset;

    /// <summary>A preview temperature in the chosen unit; storage stays Celsius.</summary>
    internal static string HudTempSample(int celsius, bool fahrenheit) =>
        fahrenheit ? $"{(int)Math.Round(celsius * 9.0 / 5.0 + 32.0)}\u00b0F" : $"{celsius}\u00b0C";

    /// <summary>Thermal-alert colour for a preview value, mirroring HardwareOverlayForm thresholds.</summary>
    internal static System.Drawing.Color HudValueColor(string id, OverlayPalette palette, bool thermalOn, int tempCelsius, int loadPercent)
    {
        if (!thermalOn) return palette.TextPrimary;
        return id switch
        {
            "cpu_temp" or "gpu_temp" => tempCelsius >= 85 ? palette.Danger : tempCelsius >= 78 ? palette.Warn : palette.TextPrimary,
            "cpu_load" or "gpu_load" or "ram" => loadPercent >= 95 ? palette.Danger : loadPercent >= 80 ? palette.Warn : palette.TextPrimary,
            _ => palette.TextPrimary
        };
    }

    internal readonly record struct ToastPreviewLayoutResult(
        double DisplayWidth,
        double DisplayHeight,
        System.Windows.HorizontalAlignment HorizontalAlign,
        VerticalAlignment VerticalAlign,
        bool SlideFromTop);

    /// <summary>
    /// Computes preview toast display size, alignment, and slide direction inside the miniature
    /// desktop stage, compensating for <paramref name="hostScale"/>.
    /// </summary>
    internal static ToastPreviewLayoutResult ComputeToastPreviewLayout(
        UiPreferences.ToastDesign design,
        int sizePercent,
        string position,
        double stageWidth,
        double stageHeight,
        double hostScale = 1.0)
    {
        const double previewRatio = 0.56;
        var scaleDiv = hostScale > 0.01 ? hostScale : 1.0;
        var (baseW, baseH) = UiPreferences.SizeOf(design);
        var sizeMul = Math.Clamp(sizePercent, 50, 200) / 100.0;
        var desiredW = baseW * sizeMul * previewRatio / scaleDiv;
        var desiredH = baseH * sizeMul * previewRatio / scaleDiv;

        var availW = Math.Max(48.0, stageWidth > 0 ? stageWidth : 320.0);
        var availH = Math.Max(24.0, stageHeight > 0 ? stageHeight : 74.0);
        var fit = Math.Min(1.0, Math.Min(availW / desiredW, availH / desiredH));

        var hAlign = position.EndsWith("left", StringComparison.OrdinalIgnoreCase)
            ? System.Windows.HorizontalAlignment.Left
            : position.EndsWith("right", StringComparison.OrdinalIgnoreCase)
                ? System.Windows.HorizontalAlignment.Right
                : System.Windows.HorizontalAlignment.Center;
        var slideFromTop = position.StartsWith("Top", StringComparison.OrdinalIgnoreCase);
        var vAlign = slideFromTop ? VerticalAlignment.Top : VerticalAlignment.Bottom;

        return new ToastPreviewLayoutResult(
            Math.Max(1.0, desiredW * fit),
            Math.Max(1.0, desiredH * fit),
            hAlign,
            vAlign,
            slideFromTop);
    }

    private sealed record TaskbarBrushSet(
        Brush Background,
        Brush Border,
        Brush AppIcon,
        Brush Chevron,
        Brush Divider,
        Brush Clock);

    private static readonly TaskbarBrushSet DarkTaskbar = CreateTaskbarBrushes(isLight: false);
    private static readonly TaskbarBrushSet LightTaskbar = CreateTaskbarBrushes(isLight: true);

    private static TaskbarBrushSet CreateTaskbarBrushes(bool isLight)
    {
        SolidColorBrush Frozen(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }

        return isLight
            ? new TaskbarBrushSet(
                Background: Frozen(0xD8, 0xEC, 0xF0, 0xF6),
                Border: Frozen(0x28, 0x0F, 0x17, 0x2A),
                AppIcon: Frozen(0x32, 0x33, 0x41, 0x55),
                Chevron: Frozen(0xA8, 0x33, 0x41, 0x55),
                Divider: Frozen(0x28, 0x0F, 0x17, 0x2A),
                Clock: Frozen(0x88, 0x33, 0x41, 0x55))
            : new TaskbarBrushSet(
                Background: Frozen(0xCC, 0x0C, 0x0F, 0x18),
                Border: Frozen(0x24, 0xFF, 0xFF, 0xFF),
                AppIcon: Frozen(0x26, 0xFF, 0xFF, 0xFF),
                Chevron: Frozen(0x88, 0xCB, 0xD5, 0xE1),
                Divider: Frozen(0x26, 0xFF, 0xFF, 0xFF),
                Clock: Frozen(0x66, 0xCB, 0xD5, 0xE1));
    }

    private PowerProfile _toastPreviewProfile = PowerProfile.Performance;
    private UiPreferences.ToastDesign _toastPreviewDesign = UiPreferences.ToastDesign.Card;
    private int _toastPreviewSizePercent = 100;
    private string _toastPreviewPosition = UiPreferences.OsdPositions[0];
    private int _toastPreviewDuration = 2;
    private bool _toastPreviewSlideFromTop;
    private bool? _toastPreviewBackdropOverride;
    private double _toastPreviewLastViewportWidth;
    private string _toastPreviewRenderSignature = string.Empty;
    private string _trayPreviewRenderSignature = string.Empty;

    private void UpdateToastPreview(bool animate = false)
    {
        if (ToastPreviewImage is null || OsdDesignBox is null) return;

        var design = OsdDesignBox.SelectedIndex >= 0
            ? (UiPreferences.ToastDesign)Math.Clamp(OsdDesignBox.SelectedIndex, 0, UiPreferences.OsdDesigns.Length - 1)
            : UiPreferences.OsdDesign;
        var position = OsdPositionBox?.SelectedIndex is >= 0
            ? UiPreferences.OsdPositions[Math.Min(OsdPositionBox.SelectedIndex, UiPreferences.OsdPositions.Length - 1)]
            : UiPreferences.OsdPosition;
        var duration = OsdDurationBox?.SelectedIndex is >= 0
            ? UiPreferences.OsdDurations[Math.Min(OsdDurationBox.SelectedIndex, UiPreferences.OsdDurations.Length - 1)]
            : UiPreferences.OsdDurationSeconds;
        var sizePercent = OsdSizeBox?.SelectedIndex is >= 0
            ? UiPreferences.OsdSizes[Math.Min(OsdSizeBox.SelectedIndex, UiPreferences.OsdSizes.Length - 1)]
            : UiPreferences.OsdSizePercent;
        var trayStyle = TrayIconBox?.SelectedIndex is >= 0
            ? UiPreferences.TrayIconStyles[Math.Min(TrayIconBox.SelectedIndex, UiPreferences.TrayIconStyles.Length - 1)]
            : UiPreferences.TrayIconStyle;

        var profile = _toastPreviewProfile;
        var accent = ModeColors.For(profile);
        var lightScene = _toastPreviewBackdropOverride ?? ThemeManager.IsLight;

        var dpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var renderScale = (float)Math.Clamp(double.IsFinite(dpiScale) ? Math.Max(2.0, dpiScale) : 2.0, 2.0, 4.0);

        var toastSig = $"{(int)design}|{(int)profile}|{accent.ToArgb()}|{sizePercent}|{Loc.Code}|{renderScale:0.##}";
        if (ToastPreviewImage.Source is null || !string.Equals(toastSig, _toastPreviewRenderSignature, StringComparison.Ordinal))
        {
            using var toastBmp = OsdForm.RenderPreview(design, profile, accent, sizePercent, renderScale);
            ToastPreviewImage.Source = BitmapToFrozenSource(toastBmp, renderScale);
            _toastPreviewRenderSignature = toastSig;
        }

        if (TrayPreviewIcon1 is not null && TrayPreviewIcon2 is not null)
        {
            var cpuAccent = ThemeManager.ResolveTrayAccent();
            var gpuAccent = ThemeManager.ResolveTrayGpuAccent();
            var taskbarInk = ThemeManager.TrayInk(lightScene);
            var cpuVal = TemperatureDisplay.Convert(82);
            var gpuVal = TemperatureDisplay.Convert(68);
            var traySig = $"{trayStyle}|{(int)profile}|{accent.ToArgb()}|{lightScene}|{cpuAccent.ToArgb()}|{gpuAccent.ToArgb()}|{cpuVal}|{gpuVal}";

            if (TrayPreviewIcon1.Source is null || !string.Equals(traySig, _trayPreviewRenderSignature, StringComparison.Ordinal))
            {
                if (string.Equals(trayStyle, "nitrous-mono", StringComparison.Ordinal))
                {
                    using var bmp = TrayIconRenderer.RenderMonochromeBitmap(TrayIconRenderer.NitrousMarkResource, taskbarInk, 32);
                    TrayPreviewIcon1.Source = bmp is not null ? BitmapToFrozenSource(bmp, 2f) : null;
                    TrayPreviewIcon1.ToolTip = "Nitrous";
                    TrayPreviewIcon2.Source = null;
                    TrayPreviewIcon2.Visibility = Visibility.Collapsed;
                }
                else if (string.Equals(trayStyle, "nitro-mono", StringComparison.Ordinal))
                {
                    using var bmp = TrayIconRenderer.RenderMonochromeBitmap(TrayIconRenderer.NitroMarkResource, taskbarInk, 32);
                    TrayPreviewIcon1.Source = bmp is not null ? BitmapToFrozenSource(bmp, 2f) : null;
                    TrayPreviewIcon1.ToolTip = "Nitrous";
                    TrayPreviewIcon2.Source = null;
                    TrayPreviewIcon2.Visibility = Visibility.Collapsed;
                }
                else if (string.Equals(trayStyle, "mode", StringComparison.Ordinal))
                {
                    using var bmp = TrayIconRenderer.RenderGlyphBitmap(profile.ToString()[..1], accent, ModeColors.InkFor(accent), square: false, size: 32);
                    TrayPreviewIcon1.Source = BitmapToFrozenSource(bmp, 2f);
                    TrayPreviewIcon1.ToolTip = Loc.F("Nitrous \u00b7 {0}", Loc.T(profile.ToString()));
                    TrayPreviewIcon2.Source = null;
                    TrayPreviewIcon2.Visibility = Visibility.Collapsed;
                }
                else if (string.Equals(trayStyle, "temperature", StringComparison.Ordinal))
                {
                    using var cpuBmp = TrayIconRenderer.RenderGlyphBitmap($"{cpuVal}", cpuAccent, ModeColors.InkFor(cpuAccent), square: true, size: 32);
                    using var gpuBmp = TrayIconRenderer.RenderGlyphBitmap($"{gpuVal}", gpuAccent, ModeColors.InkFor(gpuAccent), square: true, size: 32);
                    TrayPreviewIcon1.Source = BitmapToFrozenSource(cpuBmp, 2f);
                    TrayPreviewIcon1.ToolTip = Loc.F("Nitrous \u00b7 CPU {0}", TemperatureDisplay.Short(82));
                    TrayPreviewIcon2.Source = BitmapToFrozenSource(gpuBmp, 2f);
                    TrayPreviewIcon2.ToolTip = Loc.F("Nitrous \u00b7 GPU {0}", TemperatureDisplay.Short(68));
                    TrayPreviewIcon2.Visibility = Visibility.Visible;
                }
                else
                {
                    using var bmp = TrayIconRenderer.RenderLogoBitmap(32);
                    TrayPreviewIcon1.Source = bmp is not null ? BitmapToFrozenSource(bmp, 2f) : null;
                    TrayPreviewIcon1.ToolTip = "Nitrous";
                    TrayPreviewIcon2.Source = null;
                    TrayPreviewIcon2.Visibility = Visibility.Collapsed;
                }

                _trayPreviewRenderSignature = traySig;
            }
        }

        _toastPreviewDesign = design;
        _toastPreviewSizePercent = sizePercent;
        _toastPreviewPosition = position;
        _toastPreviewDuration = duration;

        ApplyToastPreviewBackdrop();
        ApplyToastPreviewLayout();
        if (animate)
            PlayToastPreviewEntrance(_toastPreviewSlideFromTop);
    }

    private void ApplyToastPreviewBackdrop()
    {
        if (ToastPreviewSceneBase is null || ToastPreviewSceneGlow is null || ToastPreviewSceneGrid is null)
            return;

        var lightScene = _toastPreviewBackdropOverride ?? ThemeManager.IsLight;
        var set = lightScene ? LightBackdrop : DarkBackdrop;
        var tb = lightScene ? LightTaskbar : DarkTaskbar;

        ToastPreviewSceneBase.Background = set.Base;
        ToastPreviewSceneGlow.Background = set.Glow;
        ToastPreviewSceneGrid.Background = set.Grid;

        if (ToastPreviewTaskbar is not null)
        {
            ToastPreviewTaskbar.Background = tb.Background;
            ToastPreviewTaskbar.BorderBrush = tb.Border;
        }
        if (ToastPreviewApp1 is not null) ToastPreviewApp1.Background = tb.AppIcon;
        if (ToastPreviewApp2 is not null) ToastPreviewApp2.Background = tb.AppIcon;
        if (ToastPreviewApp3 is not null) ToastPreviewApp3.Background = tb.AppIcon;
        if (ToastPreviewChevron is not null) ToastPreviewChevron.Stroke = tb.Chevron;
        if (ToastPreviewTrayDivider is not null) ToastPreviewTrayDivider.Background = tb.Divider;
        if (ToastPreviewClockTop is not null) ToastPreviewClockTop.Background = tb.Clock;
        if (ToastPreviewClockBottom is not null) ToastPreviewClockBottom.Background = tb.Clock;

        if (ToastPreviewBackdropDot is not null)
        {
            ToastPreviewBackdropDot.Fill = set.DotFill;
            ToastPreviewBackdropDot.Stroke = set.DotStroke;
        }
        if (ToastPreviewBackdropText is not null)
            ToastPreviewBackdropText.Text = Loc.T(lightScene ? "Light" : "Dark");
        if (ToastPreviewBackdropBtn is not null)
            ToastPreviewBackdropBtn.ToolTip = Loc.T("Switch dark or light preview backdrop");
    }

    private void ApplyToastPreviewLayout()
    {
        if (ToastPreviewImage is null) return;

        var stageW = ToastPreviewStage?.ActualWidth > 0
            ? ToastPreviewStage.ActualWidth
            : ToastPreviewViewport?.ActualWidth > 0
                ? Math.Max(48.0, ToastPreviewViewport.ActualWidth - 20.0)
                : 320.0;
        var stageH = ToastPreviewStage?.ActualHeight > 0
            ? ToastPreviewStage.ActualHeight
            : 74.0;

        var result = ComputeToastPreviewLayout(
            _toastPreviewDesign,
            _toastPreviewSizePercent,
            _toastPreviewPosition,
            stageW,
            stageH,
            PreviewHostScale());

        ToastPreviewImage.Width = result.DisplayWidth;
        ToastPreviewImage.Height = result.DisplayHeight;
        ToastPreviewImage.HorizontalAlignment = result.HorizontalAlign;
        ToastPreviewImage.VerticalAlignment = result.VerticalAlign;
        _toastPreviewSlideFromTop = result.SlideFromTop;

        if (ToastPreviewMetaText is not null)
        {
            var durationLabel = _toastPreviewDuration == 1
                ? Loc.T("1 second")
                : Loc.F("{0} seconds", _toastPreviewDuration);
            ToastPreviewMetaText.Text = $"{Loc.T(_toastPreviewPosition)} \u00b7 {_toastPreviewSizePercent}% \u00b7 {durationLabel}";
        }
    }

    private void PlayToastPreviewEntrance(bool slideFromTop)
    {
        if (ToastPreviewImage is null || ToastPreviewSlide is null) return;

        ToastPreviewImage.BeginAnimation(OpacityProperty, null);
        ToastPreviewSlide.BeginAnimation(TranslateTransform.YProperty, null);

        if (!UiTransitionSettings.EffectiveEnabled || !IsLoaded)
        {
            ToastPreviewImage.Opacity = 1.0;
            ToastPreviewSlide.Y = 0.0;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = new Duration(TimeSpan.FromMilliseconds(160));
        var fromY = slideFromTop ? -8.0 : 8.0;

        ToastPreviewSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, 0.0, duration) { EasingFunction = ease });
        ToastPreviewImage.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, duration) { EasingFunction = ease });
    }

    private void UpdateToastPreviewClip()
    {
        if (ToastPreviewFrame is null || ToastPreviewClipHost is null) return;
        var w = ToastPreviewClipHost.ActualWidth;
        var h = ToastPreviewClipHost.ActualHeight;
        if (w <= 0 || h <= 0) return;

        var radius = Math.Max(0.0, ToastPreviewFrame.CornerRadius.TopLeft - 1.0);
        ToastPreviewClipHost.Clip = new RectangleGeometry(new Rect(0, 0, w, h), radius, radius);
    }

    private void ToastPreviewFrame_SizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateToastPreviewClip();

    private void ToastPreviewViewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Math.Abs(e.NewSize.Width - _toastPreviewLastViewportWidth) <= 0.5)
            return;
        _toastPreviewLastViewportWidth = e.NewSize.Width;
        if (ToastPreviewImage?.Source is not null)
            ApplyToastPreviewLayout();
    }

    private void ToastPreviewViewport_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) =>
        PlayToastPreviewEntrance(_toastPreviewSlideFromTop);

    private void ToastPreviewBackdrop_Click(object sender, RoutedEventArgs e)
    {
        var current = _toastPreviewBackdropOverride ?? ThemeManager.IsLight;
        _toastPreviewBackdropOverride = !current;
        UpdateToastPreview();
    }

    private bool _clearingSearch;
    private bool _batteryCalibrationProbed;
    private volatile bool _bootLogoProbed;
    private volatile bool _bootLogoSupported;
    private bool _keyboardProbed;

    private readonly List<(SetupSearchHit Hit, Border Card)> _currentSearchCards = new();
    private int _selectedSearchIndex = -1;
    private System.Windows.Point? _lastSearchPointerPos;
    private int _searchJumpToken;
    private Border? _highlightedBorder;
    private bool _highlightedBorderFilled;
    private int _highlightToken;

    internal void FocusSearch()
    {
        if (SetupSearchBox is null) return;
        SetupSearchBox.Focus();
        SetupSearchBox.SelectAll();
    }

    private bool IsSearchEntryAvailable(SetupSearchEntry entry) => entry.Id switch
    {
        "win_key_lock" => _windowsKeyLockAvailable,
        "battery_calibration" => !_batteryCalibrationProbed || BatteryCalibrationCard.Visibility == Visibility.Visible,
        "boot_logo" => !_bootLogoProbed || _bootLogoSupported,
        "backlight_brightness" or "pulse_with_sound" =>
            !KeyboardLighting.IsAvailable() && (!_keyboardProbed || _brightnessAvailable),
        _ => true
    };

    private bool IsCategorySelected(string cat) => cat switch
    {
        "power" => SetupPowerTab.IsChecked == true,
        "system" => SetupSystemTab.IsChecked == true,
        "keys" => SetupKeysTab.IsChecked == true,
        "sound" => SetupSoundTab.IsChecked == true,
        "theme" => SetupThemeTab.IsChecked == true,
        "about" => SetupAboutTab.IsChecked == true,
        _ => false
    };

    private void SetupSearch_Changed(object sender, TextChangedEventArgs e)
    {
        if (SetupSearchPanel is null || SetupSearchHits is null) return;
        var q = (SetupSearchBox.Text ?? "").Trim();
        SetupClearSearchBtn.Visibility = q.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (q.Length == 0)
        {
            SetupSearchPanel.Visibility = Visibility.Collapsed;
            if (SetupSearchEmpty is not null) SetupSearchEmpty.Visibility = Visibility.Collapsed;
            _currentSearchCards.Clear();
            _selectedSearchIndex = -1;
            _lastSearchPointerPos = null;
            if (!_clearingSearch) ShowCategory();
            return;
        }

        SetupPowerPanel.Visibility = Visibility.Collapsed;
        SetupSystemPanel.Visibility = Visibility.Collapsed;
        SetupKeysPanel.Visibility = Visibility.Collapsed;
        SetupSoundPanel.Visibility = Visibility.Collapsed;
        SetupThemePanel.Visibility = Visibility.Collapsed;
        SetupAboutPanel.Visibility = Visibility.Collapsed;
        SetupSearchPanel.Visibility = Visibility.Visible;

        var hits = SetupSearchEngine.Search(q, IsSearchEntryAvailable);
        SetupSearchCount.Text = hits.Count == 1 ? Loc.T("1 match") : Loc.F("{0} matches", hits.Count);
        SetupSearchHits.Children.Clear();
        _currentSearchCards.Clear();
        _lastSearchPointerPos = null;

        if (hits.Count == 0)
        {
            SetupSearchHits.Visibility = Visibility.Collapsed;
            if (SetupSearchEmpty is not null)
            {
                SetupSearchEmpty.Visibility = Visibility.Visible;
                SetupSearchEmptyTitle.Text = Loc.F("No settings match \"{0}\".", q);
                SetupSearchEmptyHint.Text = Loc.T("Try a different term or pick a topic:");
                SetupSearchSuggestions.Children.Clear();
                var chipStyle = TryFindResource("SearchSuggestionChip") as Style;
                foreach (var suggestion in SetupSearchEngine.DefaultSuggestionQueries())
                {
                    var chip = new Button { Content = suggestion };
                    if (chipStyle is not null) chip.Style = chipStyle;
                    var term = suggestion;
                    chip.Click += (_, _) =>
                    {
                        SetupSearchBox.Text = term;
                        SetupSearchBox.Focus();
                        SetupSearchBox.CaretIndex = term.Length;
                    };
                    SetupSearchSuggestions.Children.Add(chip);
                }
            }
            _selectedSearchIndex = -1;
            return;
        }

        if (SetupSearchEmpty is not null) SetupSearchEmpty.Visibility = Visibility.Collapsed;
        SetupSearchHits.Visibility = Visibility.Visible;

        for (var i = 0; i < hits.Count; i++)
        {
            var hit = hits[i];
            var cardIndex = i;
            var card = new Border
            {
                BorderThickness = new Thickness(1),
                Padding = new Thickness(11, 8, 11, 8),
                Margin = new Thickness(0, 0, 8, 8),
                Cursor = System.Windows.Input.Cursors.Hand,
                Tag = hit.Entry.Id
            };
            card.SetResourceReference(Border.CornerRadiusProperty, "DesktopInnerRadius");
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var sp = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            Grid.SetColumn(sp, 0);

            var hitTitle = new TextBlock { FontSize = 9.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            hitTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            SetHighlightedText(hitTitle, Loc.T(hit.Entry.Title), q);
            sp.Children.Add(hitTitle);

            var hitDesc = new TextBlock { FontSize = 8, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) };
            hitDesc.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");
            SetHighlightedText(hitDesc, Loc.T(hit.Entry.Desc), q);
            sp.Children.Add(hitDesc);

            if (!string.IsNullOrEmpty(hit.MatchedDetail))
            {
                var detailTb = new TextBlock { FontSize = 7.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
                detailTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                SetHighlightedText(detailTb, Loc.F("Matched: {0}", hit.MatchedDetail), q);
                sp.Children.Add(detailTb);
            }

            g.Children.Add(sp);
            var tag = new Border
            {
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            tag.SetResourceReference(FrameworkElement.StyleProperty, "PillChip");
            var tagText = new TextBlock { Text = SetupSearchEngine.CategoryBreadcrumb(hit.Entry).ToUpperInvariant() + " →", FontSize = 8 };
            tagText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            tag.Child = tagText;
            Grid.SetColumn(tag, 1);
            g.Children.Add(tag);
            card.Child = g;

            card.MouseMove += (_, mouseArgs) =>
            {
                var pos = mouseArgs.GetPosition(SetupSearchHits);
                if (_lastSearchPointerPos is { } prev &&
                    Math.Abs(pos.X - prev.X) < 1 && Math.Abs(pos.Y - prev.Y) < 1)
                    return;
                _lastSearchPointerPos = pos;
                if (_selectedSearchIndex != cardIndex)
                {
                    _selectedSearchIndex = cardIndex;
                    UpdateSearchCardStates();
                }
            };
            card.MouseLeftButtonUp += (_, _) => ActivateSearchHit(hit);

            _currentSearchCards.Add((hit, card));
            SetupSearchHits.Children.Add(card);
        }

        _selectedSearchIndex = 0;
        _lastSearchPointerPos = PresentationSource.FromVisual(SetupSearchHits) is not null
            ? Mouse.GetPosition(SetupSearchHits)
            : null;
        UpdateSearchCardStates();
    }

    private static void SetHighlightedText(TextBlock tb, string text, string query)
    {
        tb.Inlines.Clear();
        var spans = SetupSearchEngine.FindHighlightSpans(text, query);
        if (spans.Count == 0)
        {
            tb.Text = text;
            return;
        }

        var pos = 0;
        foreach (var span in spans)
        {
            if (span.Start > pos)
                tb.Inlines.Add(new Run(text[pos..span.Start]));

            var matchRun = new Run(text.Substring(span.Start, span.Length))
            {
                FontWeight = FontWeights.Bold
            };
            matchRun.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush");
            tb.Inlines.Add(matchRun);
            pos = span.Start + span.Length;
        }

        if (pos < text.Length)
            tb.Inlines.Add(new Run(text[pos..]));
    }

    private void UpdateSearchCardStates()
    {
        for (var i = 0; i < _currentSearchCards.Count; i++)
        {
            var card = _currentSearchCards[i].Card;
            if (i == _selectedSearchIndex)
            {
                card.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
                card.SetResourceReference(Border.BackgroundProperty, "AccentActiveBgBrush");
            }
            else
            {
                card.SetResourceReference(Border.BorderBrushProperty, "DesktopLineBrush");
                card.SetResourceReference(Border.BackgroundProperty, "DesktopPanelInnerBrush");
            }
        }
    }

    private void BringSearchCardIntoView(int index)
    {
        if (index < 0 || index >= _currentSearchCards.Count) return;
        _currentSearchCards[index].Card.BringIntoView();
    }

    private void ActivateSearchHit(SetupSearchHit hit)
    {
        var targetCat = hit.Entry.Category;
        var targetSub = hit.Entry.SubTab;
        var targetName = hit.Entry.TargetName;
        var alreadyOnCat = IsCategorySelected(targetCat);

        _clearingSearch = true;
        try { SetupSearchBox.Text = ""; }
        finally { _clearingSearch = false; }

        SetupSearchPanel.Visibility = Visibility.Collapsed;
        if (SetupSearchEmpty is not null) SetupSearchEmpty.Visibility = Visibility.Collapsed;
        _currentSearchCards.Clear();
        _selectedSearchIndex = -1;
        _lastSearchPointerPos = null;

        if (alreadyOnCat) ShowCategory();
        else SelectCategory(targetCat);

        if (targetCat == "theme" && targetSub == "hud") ThemeHudTab.IsChecked = true;
        else if (targetCat == "theme" && targetSub == "look") ThemeLookTab.IsChecked = true;

        var token = ++_searchJumpToken;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => ScrollToAndHighlightTarget(targetName, token)));
    }

    internal static double ComputeTargetScrollOffset(double targetTop, double targetHeight, double viewportHeight, double currentOffset)
    {
        if (viewportHeight <= 0) return 0;
        if (targetTop + targetHeight + 16 <= viewportHeight) return 0;
        if (targetTop >= currentOffset + 16 && targetTop + targetHeight + 16 <= currentOffset + viewportHeight)
            return currentOffset;
        return Math.Max(0, targetTop - 80);
    }

    private void ScrollToAndHighlightTarget(string targetName, int token)
    {
        if (token != _searchJumpToken) return;
        if (FindName(targetName) is not Border target || target.Visibility != Visibility.Visible) return;

        if (SetupScroller.Content is FrameworkElement content)
        {
            try
            {
                target.UpdateLayout();
                var top = target.TransformToAncestor(content).Transform(new System.Windows.Point(0, 0)).Y;
                var nextOffset = ComputeTargetScrollOffset(top, target.ActualHeight, SetupScroller.ViewportHeight, SetupScroller.VerticalOffset);
                SetupScroller.ScrollToVerticalOffset(nextOffset);
            }
            catch (InvalidOperationException) { }
        }

        PulseHighlightBorder(target);
    }

    private void PulseHighlightBorder(Border target)
    {
        ClearActiveHighlight();
        if (!UiTransitionSettings.EffectiveEnabled) return;
        if (TryFindResource("AccentBrush") is not SolidColorBrush accentBrush) return;

        var accent = accentBrush.Color;
        var isTargetRow = ReferenceEquals(target.Style, TryFindResource("SearchTargetRow"));
        var restingBorder = isTargetRow
            ? Color.FromArgb(0, accent.R, accent.G, accent.B)
            : (TryFindResource("DesktopLineBrush") as SolidColorBrush)?.Color ?? Color.FromArgb(0, accent.R, accent.G, accent.B);

        var token = ++_highlightToken;
        _highlightedBorder = target;
        _highlightedBorderFilled = isTargetRow;

        var fadeEase = new PowerEase { Power = 2, EasingMode = EasingMode.EaseInOut };
        var peakBorder = Color.FromArgb(245, accent.R, accent.G, accent.B);
        var borderBrush = new SolidColorBrush(peakBorder);
        target.BorderBrush = borderBrush;
        var borderAnim = new ColorAnimationUsingKeyFrames();
        borderAnim.KeyFrames.Add(new DiscreteColorKeyFrame(peakBorder, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        borderAnim.KeyFrames.Add(new LinearColorKeyFrame(peakBorder, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(450))));
        borderAnim.KeyFrames.Add(new EasingColorKeyFrame(restingBorder, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1400)), fadeEase));
        borderAnim.Completed += (_, _) =>
        {
            if (token == _highlightToken) ClearActiveHighlight();
        };
        borderBrush.BeginAnimation(SolidColorBrush.ColorProperty, borderAnim);

        if (isTargetRow)
        {
            var startFill = Color.FromArgb(60, accent.R, accent.G, accent.B);
            var holdFill = Color.FromArgb(52, accent.R, accent.G, accent.B);
            var endFill = Color.FromArgb(0, accent.R, accent.G, accent.B);
            var fillBrush = new SolidColorBrush(startFill);
            target.Background = fillBrush;
            var fillAnim = new ColorAnimationUsingKeyFrames();
            fillAnim.KeyFrames.Add(new DiscreteColorKeyFrame(startFill, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            fillAnim.KeyFrames.Add(new LinearColorKeyFrame(holdFill, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(450))));
            fillAnim.KeyFrames.Add(new EasingColorKeyFrame(endFill, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1400)), fadeEase));
            fillBrush.BeginAnimation(SolidColorBrush.ColorProperty, fillAnim);
        }
    }

    private void ClearActiveHighlight()
    {
        _highlightToken++;
        if (_highlightedBorder is not { } target) return;

        if (target.BorderBrush is SolidColorBrush bb && !bb.IsFrozen)
            bb.BeginAnimation(SolidColorBrush.ColorProperty, null);
        target.ClearValue(Border.BorderBrushProperty);

        if (_highlightedBorderFilled)
        {
            if (target.Background is SolidColorBrush bg && !bg.IsFrozen)
                bg.BeginAnimation(SolidColorBrush.ColorProperty, null);
            target.ClearValue(Border.BackgroundProperty);
        }

        _highlightedBorder = null;
        _highlightedBorderFilled = false;
    }

    private void SetupClearSearch_Click(object sender, RoutedEventArgs e) => SetupSearchBox.Text = "";

    private void SetupSearchBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            SetupSearchBox.Text = "";
            e.Handled = true;
            return;
        }

        if (SetupSearchPanel?.Visibility != Visibility.Visible) return;

        if (e.Key == Key.Down)
        {
            if (_currentSearchCards.Count > 0)
            {
                _selectedSearchIndex = (_selectedSearchIndex + 1) % _currentSearchCards.Count;
                UpdateSearchCardStates();
                BringSearchCardIntoView(_selectedSearchIndex);
            }
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            if (_currentSearchCards.Count > 0)
            {
                _selectedSearchIndex = (_selectedSearchIndex - 1 + _currentSearchCards.Count) % _currentSearchCards.Count;
                UpdateSearchCardStates();
                BringSearchCardIntoView(_selectedSearchIndex);
            }
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            if (_selectedSearchIndex >= 0 && _selectedSearchIndex < _currentSearchCards.Count)
                ActivateSearchHit(_currentSearchCards[_selectedSearchIndex].Hit);
            e.Handled = true;
        }
    }
    // --- setup: system ------------------------------------------------------------------------

    private bool _isDiagnosticsExporting;
    private bool _isEcProbing;
    private readonly Nitrous.Mvvm.ActionDebouncer _overlayOpacityDebouncer = new();

    private void RefreshBootLogo(string? overrideStatus = null)
    {
        if (overrideStatus is not null)
            BootLogoStatus.Text = overrideStatus;

        _ = Task.Run(() =>
        {
            var supported = BootLogo.IsSupported;
            _bootLogoSupported = supported;
            _bootLogoProbed = true;
            if (!supported) return;
            var current = BootLogo.Read();
            var preview = current?.Data is { } data ? LoadLogoImage(data) : null;
            try
            {
                Dispatcher.InvokeAsync(() =>
                {
                    BootLogoCard.Visibility = Visibility.Visible;
                    BootLogoPreview.Source = preview;
                    if (BootLogoMonogram is not null)
                        BootLogoMonogram.Visibility = preview is null ? Visibility.Visible : Visibility.Collapsed;
                    BootLogoRemoveButton.IsEnabled = current is not null;
                    BootLogoStatus.Text = overrideStatus ?? (current is null
                        ? Loc.T("Acer's splash is showing. A change appears at the next power-on.")
                        : Loc.F("Custom picture in use ({0}); shown at the next power-on.", current.Value.Name));
                });
            }
            catch (InvalidOperationException) { }
        });
    }

    private static System.Windows.Media.Imaging.BitmapImage? LoadLogoImage(byte[] data)
    {
        try
        {
            using var stream = new System.IO.MemoryStream(data);
            var image = new System.Windows.Media.Imaging.BitmapImage();
            image.BeginInit();
            image.StreamSource = stream;
            image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is NotSupportedException or System.IO.IOException)
        {
            return null;
        }
    }

    private void BootLogoChoose_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Loc.T("Choose a boot logo"),
            Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif|All files|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

        var path = dialog.FileName;
        BootLogoChooseButton.IsEnabled = false;
        BootLogoStatus.Text = Loc.T("Writing the picture to the EFI partition...");

        _ = Task.Run(() =>
        {
            var written = BootLogo.Apply(path, out var error);
            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    BootLogoChooseButton.IsEnabled = true;
                    if (!written)
                    {
                        BootLogoStatus.Text = error;
                        return;
                    }

                    RefreshBootLogo(Loc.T("Written. Restart to see it at power-on."));
                }));
            }
            catch (InvalidOperationException)
            {
            }
        });
    }

    private void BootLogoRemove_Click(object sender, RoutedEventArgs e)
    {
        BootLogoRemoveButton.IsEnabled = false;
        BootLogoStatus.Text = Loc.T("Removing the picture...");

        _ = Task.Run(() =>
        {
            var restored = BootLogo.Restore(out var error);
            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    BootLogoRemoveButton.IsEnabled = true;
                    if (!restored)
                    {
                        BootLogoStatus.Text = error;
                        return;
                    }

                    RefreshBootLogo(Loc.T("Acer's logo is back. Restart to see it."));
                }));
            }
            catch (InvalidOperationException)
            {
            }
        });
    }

    private async void ExportDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        if (_isDiagnosticsExporting) return;

        _isDiagnosticsExporting = true;
        ExportDiagnosticsButton.IsEnabled = false;
        DiagnosticsStatus.Text = Loc.T("Collecting diagnostics...");

        try
        {
            var progress = new Progress<string>(message => DiagnosticsStatus.Text = message);
            var result = Vm is { } vm
                ? await DiagnosticsCollector.ExportAsync(vm.GetGpuDiagnosticsAsync, progress)
                : await DiagnosticsCollector.ExportAsync(progress: progress);

            DiagnosticsStatus.Text = result.ErrorCount == 0
                ? Loc.T("Diagnostics exported.")
                : Loc.F("Diagnostics exported with {0} section error(s); see errors.txt.", result.ErrorCount);

            DiagnosticsCollector.OpenInExplorer(result.ZipPath);
        }
        catch (Exception ex)
        {
            Logger.Warn("Diagnostics: export failed.", ex);
            DiagnosticsStatus.Text = Loc.T("Export failed. See the log for details.");
        }
        finally
        {
            _isDiagnosticsExporting = false;
            ExportDiagnosticsButton.IsEnabled = true;
        }
    }

    private async void EcProbe_Click(object sender, RoutedEventArgs e)
    {
        if (_isEcProbing) return;

        _isEcProbing = true;
        EcProbeButton.IsEnabled = false;
        DiagnosticsStatus.Text = Loc.T("Reading Acer firmware interface...");

        try
        {
            var result = await EcProbe.RunAsync();

            DiagnosticsStatus.Text = result.ErrorCount == 0
                ? Loc.T("EC probe written.")
                : Loc.F("EC probe written with {0} section error(s); see the report.", result.ErrorCount);

            DiagnosticsCollector.OpenInExplorer(result.SummaryPath);
        }
        catch (Exception ex)
        {
            Logger.Warn("EC probe: failed.", ex);
            DiagnosticsStatus.Text = Loc.T("EC probe failed. See the log for details.");
        }
        finally
        {
            _isEcProbing = false;
            EcProbeButton.IsEnabled = true;
        }
    }

    private void OpenLogFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Logger.LogDirectory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Logger.LogDirectory)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Logger.Warn("Diagnostics: could not open the log folder.", ex);
        }
    }

    // --- setup: theme -------------------------------------------------------------------------

    private bool _themeLoading = true;

    /// <summary>
    /// The desktop's own theme surface. Mode, accent, background, sections and font go through
    /// <see cref="ThemeManager"/>, which installs into the application resources; window size,
    /// scale and opacity are desktop-only keys, because the compact card keeps its own.
    /// </summary>
    private void OnThemeShown()
    {
        _themeLoading = true;

        // The pill caches the brushes it was built with; a theme change replaces them.
        Shell?.InvalidateDashPill();
        try
        {
            _hudPreviewBackdropOverride = null;
            _toastPreviewBackdropOverride = null;
            ThemeDarkTab.IsChecked = ThemeManager.Mode == AppTheme.Dark;
            ThemeLightTab.IsChecked = ThemeManager.Mode == AppTheme.Light;
            ThemeSystemTab.IsChecked = ThemeManager.Mode == AppTheme.System;

            DashDesktopTab.IsChecked = DashboardModes.IsDesktop;
            DashCompactTab.IsChecked = !DashboardModes.IsDesktop;

            LoadOverlayOptions();

            var presets = ThemeManager.IsLight ? LightPresets : DarkPresets;
            var presetItems = presets.Select(p => new ComboBoxItem { Content = Loc.T(p.Name) }).ToList();
            presetItems.Add(new ComboBoxItem { Content = Loc.T("Custom"), IsEnabled = false });
            ThemePresetBox.ItemsSource = presetItems;

            // The one that matches what is applied, or the trailing "Custom" entry for a hand-picked combination.
            var presetIndex = Array.FindIndex(presets, p =>
                string.Equals(p.Accent, ThemeManager.Choice, StringComparison.OrdinalIgnoreCase) &&
                p.Surface == ThemeManager.Surface &&
                p.Card == ThemeManager.Card);
            ThemePresetBox.SelectedIndex = presetIndex >= 0 ? presetIndex : presets.Length;

            BuildAccentSwatches();

            ThemeSurfaceBox.ItemsSource = ThemeManager.Surfaces.Select(s => Loc.T(s.Name)).ToList();
            ThemeSurfaceBox.SelectedIndex = Math.Max(0,
                Array.FindIndex(ThemeManager.Surfaces, s => s.Surface == ThemeManager.Surface));

            ThemeCardBox.ItemsSource = ThemeManager.Cards.Select(c => Loc.T(c.Name)).ToList();
            ThemeCardBox.SelectedIndex = Math.Max(0,
                Array.FindIndex(ThemeManager.Cards, c => c.Card == ThemeManager.Card));

            ThemeFontBox.ItemsSource = ThemeManager.FontFamilies.Select(f => Loc.T(f.Name)).ToList();
            ThemeFontBox.SelectedIndex = Math.Max(0,
                Array.FindIndex(ThemeManager.FontFamilies, f => f.Family == ThemeManager.FontChoice));

            ThemeCornersBox.SelectedIndex = (int)CornerStyles.Current;
            ThemeUnitBox.SelectedIndex = TemperatureDisplay.UseFahrenheit ? 1 : 0;
            ThemeChartAnimBox.ItemsSource = UiPreferences.ChartAnimationLabels;
            ThemeChartAnimBox.SelectedIndex = Math.Max(0,
                Array.IndexOf(UiPreferences.ChartAnimationModes, ChartMotionSettings.SavedMode));
            ThemeSmoothScrollBox.ItemsSource = UiPreferences.SmoothScrollLabels;
            ThemeSmoothScrollBox.SelectedIndex = Math.Max(0,
                Array.IndexOf(UiPreferences.SmoothScrollModes, SmoothScrollSettings.Reload()));
            TogThemeTransitions.IsChecked = UiTransitionSettings.Reload();
            TogThemeIconAnim.IsChecked = IconMotionSettings.Reload();
            TogThemeWindowTransitions.IsChecked = WindowTransitionSettings.Reload();
            ThemeLanguageBox.ItemsSource = Loc.Languages.Select(l => l.NativeName).ToList();
            var savedLanguage = SettingsManager.Get(Loc.SettingKey, "en");
            var languageCode = Loc.TryNormalize(savedLanguage, out var normalizedLanguage) ? normalizedLanguage : "en";
            ThemeLanguageBox.SelectedIndex = Math.Max(0, Loc.Languages.ToList().FindIndex(l => l.Code == languageCode));
            TogThemeScrollbars.IsChecked = SettingsProfile.Get("ShowScrollbars", 1) == 1;

            var scale = SettingsProfile.Get("UiScale", 100);
            ThemeScaleBox.SelectedIndex = scale switch { 90 => 0, 110 => 2, 125 => 3, _ => 1 };

            var opacity = Math.Clamp(SettingsProfile.Get("WindowOpacity", 100), 90, 100);
            ThemeOpacitySlider.Value = opacity;
            ThemeOpacityText.Text = $"{opacity}%";

            TogCardTemperature.IsChecked = SettingsProfile.Get("ShowTemperatureCard", 1) == 1;
            TogCardPower.IsChecked = SettingsProfile.Get("ShowPowerCard", 1) == 1;
            TogCardDisplay.IsChecked = SettingsProfile.Get("ShowDisplayCard", 1) == 1;
            TogCardFans.IsChecked = SettingsProfile.Get("ShowFansCard", 1) == 1;

            UpdateWindowSizeText();
        }
        finally
        {
            _themeLoading = false;
        }
    }

    private static readonly (string Name, string Accent, ThemePalette.ThemeSurface Surface, ThemePalette.ThemeCard Card)[] DarkPresets =
    [
        ("Nitrous", "#B388FF", ThemePalette.ThemeSurface.Midnight, ThemePalette.ThemeCard.Default),
        ("Ice", "#2FD4E6", ThemePalette.ThemeSurface.Slate, ThemePalette.ThemeCard.Default),
        ("Ember", "#FF8A3D", ThemePalette.ThemeSurface.Graphite, ThemePalette.ThemeCard.Default),
        ("Mono", "#C8C8D0", ThemePalette.ThemeSurface.Black, ThemePalette.ThemeCard.Default)
    ];

    private static readonly (string Name, string Accent, ThemePalette.ThemeSurface Surface, ThemePalette.ThemeCard Card)[] LightPresets =
    [
        ("Daylight", "#B388FF", ThemePalette.ThemeSurface.Paper, ThemePalette.ThemeCard.Default),
        ("Ice", "#2FD4E6", ThemePalette.ThemeSurface.Cool, ThemePalette.ThemeCard.White),
        ("Ember", "#FF8A3D", ThemePalette.ThemeSurface.Warm, ThemePalette.ThemeCard.Warm),
        ("Mono", "#5B6172", ThemePalette.ThemeSurface.White, ThemePalette.ThemeCard.White)
    ];

    private void BuildAccentSwatches()
    {
        AccentSwatches.Children.Clear();

        var choices = new List<(string Label, string Choice)> { ("Auto", ThemeManager.Auto) };
        foreach (var (name, hex) in ThemePalette.Choices)
            choices.Add((name, hex));

        foreach (var (label, choice) in choices)
        {
            var selected = string.Equals(ThemeManager.Choice, choice, StringComparison.OrdinalIgnoreCase);

            var swatch = new Border
            {
                Width = 26,
                Height = 22,
                CornerRadius = new CornerRadius(6),
                Margin = new Thickness(0, 0, 6, 4),
                Cursor = System.Windows.Input.Cursors.Hand,
                BorderThickness = new Thickness(selected ? 2 : 1),
                ToolTip = Loc.T(label)
            };
            swatch.SetResourceReference(Border.BorderBrushProperty, selected ? "TextPrimaryBrush" : "DesktopLine2Brush");
            if (choice == ThemeManager.Auto)
                swatch.SetResourceReference(Border.BackgroundProperty, "DesktopPanelInnerBrush");
            else
                swatch.Background = new SolidColorBrush(ThemeManager.DisplayAccent(choice));

            if (choice == ThemeManager.Auto)
            {
                var autoLabel = new TextBlock
                {
                    Text = "A",
                    FontSize = 9,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                autoLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                swatch.Child = autoLabel;
            }

            swatch.MouseLeftButtonUp += (_, _) =>
            {
                ThemeManager.Set(Application.Current, choice);
                OnThemeShown();
            };

            AccentSwatches.Children.Add(swatch);
        }

        // A fixed spectrum rather than the current choice: this swatch opens a picker.
        var customSelected = choices.All(c => !string.Equals(ThemeManager.Choice, c.Choice, StringComparison.OrdinalIgnoreCase));
        var custom = new Border
        {
            Width = 26,
            Height = 22,
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand,
            BorderThickness = new Thickness(customSelected ? 2 : 1),
            Background = new LinearGradientBrush
            {
                StartPoint = new System.Windows.Point(0, 0),
                EndPoint = new System.Windows.Point(1, 1),
                GradientStops =
                {
                    new GradientStop(Color.FromRgb(0xFF, 0x45, 0x3A), 0.0),
                    new GradientStop(Color.FromRgb(0xFF, 0x9F, 0x0A), 0.25),
                    new GradientStop(Color.FromRgb(0x34, 0xC7, 0x59), 0.5),
                    new GradientStop(Color.FromRgb(0x32, 0xAD, 0xE6), 0.75),
                    new GradientStop(Color.FromRgb(0xBF, 0x5A, 0xF5), 1.0)
                }
            },
            ToolTip = Loc.T("Pick any colour")
        };
        custom.SetResourceReference(Border.BorderBrushProperty, customSelected ? "TextPrimaryBrush" : "DesktopLine2Brush");

        custom.MouseLeftButtonUp += (_, _) =>
        {
            using var dialog = new System.Windows.Forms.ColorDialog
            {
                FullOpen = true,
                Color = System.Drawing.Color.FromArgb(ThemeManager.Accent.R, ThemeManager.Accent.G, ThemeManager.Accent.B)
            };

            var remembered = LoadCustomColours();
            if (remembered.Length > 0) dialog.CustomColors = remembered;

            try
            {
                if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

                var chosen = Color.FromRgb(dialog.Color.R, dialog.Color.G, dialog.Color.B);
                ThemeManager.Set(Application.Current, ThemePalette.Hex(chosen));
                OnThemeShown();
            }
            finally
            {
                RememberCustomColours(dialog);
            }
        };

        AccentSwatches.Children.Add(custom);
    }

    /// <summary>The colour dialog's recent slots, shared with the compact page under one key.</summary>
    private const string CustomColoursKey = "ColorCustoms";

    private static int[] LoadCustomColours()
    {
        var saved = SettingsManager.Get(CustomColoursKey, string.Empty);
        var values = new List<int>();

        foreach (var part in saved.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(part, System.Globalization.NumberStyles.HexNumber, null, out var value))
                values.Add(value);
        }

        return values.ToArray();
    }

    private static void RememberCustomColours(System.Windows.Forms.ColorDialog dialog)
    {
        var colours = dialog.CustomColors ?? [];
        SettingsManager.Save(CustomColoursKey, string.Join(",",
            colours.Take(16).Select(value => value.ToString("X8"))));
    }

    // --- theme: overlay and tray --------------------------------------------------------------

    /// <summary>
    /// The toast and the tray icon are drawn by the tray process, so these are machine-wide
    /// preferences rather than this window's theme; the page lists them for convenience.
    /// </summary>
    private void BuildOverlayChoices()
    {
        OsdDesignBox.ItemsSource = UiPreferences.OsdDesigns.Select(Loc.T).ToList();
        OsdPositionBox.ItemsSource = UiPreferences.OsdPositions.Select(Loc.T).ToList();
        OsdDurationBox.ItemsSource = UiPreferences.OsdDurations
            .Select(seconds => seconds == 1 ? Loc.T("1 second") : Loc.F("{0} seconds", seconds)).ToList();
        OsdSizeBox.ItemsSource = UiPreferences.OsdSizes.Select(percent => $"{percent}%").ToList();
        TrayIconBox.ItemsSource = UiPreferences.TrayIconLabels.Select(Loc.T).ToList();
        TrayRefreshBox.ItemsSource = UiPreferences.TrayRefreshLabels;

        MonitorDesignBox.ItemsSource = MonitorOverlayPreferences.Designs.Select(Loc.T).ToList();
        MonitorLayoutBox.ItemsSource = MonitorOverlayPreferences.Layouts.Select(Loc.T).ToList();
        MonitorPositionBox.ItemsSource = MonitorOverlayPreferences.Positions.Select(Loc.T).ToList();
        MonitorSizeBox.ItemsSource = MonitorOverlayPreferences.Sizes.Select(p => $"{p}%").ToList();
        MonitorThemeBox.ItemsSource = MonitorOverlayPreferences.ThemeModes.Select(Loc.T).ToList();
        MonitorRefreshBox.ItemsSource = MonitorOverlayPreferences.IntervalLabels.Select(Loc.T).ToList();

        MonitorFontBox.Items.Clear();
        MonitorFontBox.Items.Add(new ComboBoxItem
        {
            Content = Loc.T("Match theme"),
            Tag = MonitorOverlayPreferences.FontMatchTheme
        });
        foreach (var (name, family) in ThemeManager.FontFamilies)
        {
            var item = new ComboBoxItem { Content = Loc.T(name), Tag = family };
            if (family != ThemeManager.AutoFont)
                item.FontFamily = new System.Windows.Media.FontFamily(family);
            MonitorFontBox.Items.Add(item);
        }
    }

    private void LoadOverlayOptions()
    {
        OsdDesignBox.SelectedIndex = Math.Clamp((int)UiPreferences.OsdDesign, 0, UiPreferences.OsdDesigns.Length - 1);
        OsdPositionBox.SelectedIndex = Math.Max(0,
            Array.IndexOf(UiPreferences.OsdPositions, UiPreferences.OsdPosition));
        OsdDurationBox.SelectedIndex = Math.Max(0,
            Array.IndexOf(UiPreferences.OsdDurations, UiPreferences.OsdDurationSeconds));
        OsdSizeBox.SelectedIndex = Math.Max(0,
            Array.IndexOf(UiPreferences.OsdSizes, UiPreferences.OsdSizePercent));
        TrayIconBox.SelectedIndex = Math.Max(0,
            Array.IndexOf(UiPreferences.TrayIconStyles, UiPreferences.TrayIconStyle));
        TrayRefreshBox.SelectedIndex = Math.Max(0,
            Array.IndexOf(UiPreferences.TrayRefreshOptions, UiPreferences.TrayRefreshSeconds));

        TogMonitorOverlay.IsChecked = MonitorOverlayPreferences.Enabled;
        MonitorDesignBox.SelectedIndex = Math.Clamp((int)MonitorOverlayPreferences.Design, 0,
            MonitorOverlayPreferences.Designs.Length - 1);
        MonitorLayoutBox.SelectedIndex = Math.Clamp((int)MonitorOverlayPreferences.Layout, 0,
            MonitorOverlayPreferences.Layouts.Length - 1);
        MonitorPositionBox.SelectedIndex = Math.Max(0,
            Array.IndexOf(MonitorOverlayPreferences.Positions, MonitorOverlayPreferences.Position));
        MonitorSizeBox.SelectedIndex = Math.Max(0,
            Array.IndexOf(MonitorOverlayPreferences.Sizes, MonitorOverlayPreferences.SizePercent));

        var overlayOpacity = MonitorOverlayPreferences.OpacityPercent;
        MonitorOpacitySlider.Value = overlayOpacity;
        MonitorOpacityText.Text = $"{overlayOpacity}%";

        MonitorThemeBox.SelectedIndex = Math.Clamp((int)MonitorOverlayPreferences.ThemeMode, 0,
            MonitorOverlayPreferences.ThemeModes.Length - 1);

        var fontChoice = MonitorOverlayPreferences.FontChoice;
        var fontIndex = 0;
        for (var i = 0; i < MonitorFontBox.Items.Count; i++)
        {
            if (MonitorFontBox.Items[i] is ComboBoxItem { Tag: string tag } &&
                string.Equals(tag, fontChoice, StringComparison.OrdinalIgnoreCase))
            {
                fontIndex = i;
                break;
            }
        }
        MonitorFontBox.SelectedIndex = fontIndex;

        MonitorRefreshBox.SelectedIndex = Math.Max(0,
            Array.IndexOf(MonitorOverlayPreferences.IntervalsMs, MonitorOverlayPreferences.IntervalMs));
        TogMonitorThermalColor.IsChecked = MonitorOverlayPreferences.ThermalColor;

        var activeMetrics = MonitorOverlayPreferences.Metrics;
        foreach (var check in MetricCheckBoxes(MonitorMetricsGrid))
        {
            if (check.Tag is string id)
            {
                var flag = MonitorOverlayPreferences.ParseMetrics(id);
                check.IsChecked = flag != MonitorMetric.None && (activeMetrics & flag) != 0;
            }
        }

        BuildOsdColourSwatches();
        UpdateHudPreview(snapScroll: true);
        UpdateToastPreview();
    }

    private void OsdDesign_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || OsdDesignBox.SelectedIndex < 0) return;

        var design = (UiPreferences.ToastDesign)Math.Clamp(
            OsdDesignBox.SelectedIndex, 0, UiPreferences.OsdDesigns.Length - 1);
        SettingsManager.Save("OsdDesign", design.ToString());
        UpdateToastPreview(animate: true);
    }

    private void OsdPosition_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || OsdPositionBox.SelectedIndex < 0) return;

        SettingsManager.Save("OsdPosition",
            UiPreferences.OsdPositions[Math.Min(OsdPositionBox.SelectedIndex, UiPreferences.OsdPositions.Length - 1)]);
        UpdateToastPreview(animate: true);
    }

    private void OsdDuration_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || OsdDurationBox.SelectedIndex < 0) return;

        SettingsManager.Save("OsdDuration",
            UiPreferences.OsdDurations[Math.Min(OsdDurationBox.SelectedIndex, UiPreferences.OsdDurations.Length - 1)]);
        UpdateToastPreview();
    }

    private void OsdSize_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || OsdSizeBox.SelectedIndex < 0) return;

        SettingsManager.Save("OsdSize",
            UiPreferences.OsdSizes[Math.Min(OsdSizeBox.SelectedIndex, UiPreferences.OsdSizes.Length - 1)]);
        UpdateToastPreview(animate: true);
    }

    private void TrayIcon_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || TrayIconBox.SelectedIndex < 0) return;

        SettingsManager.Save("TrayIconStyle",
            UiPreferences.TrayIconStyles[Math.Min(TrayIconBox.SelectedIndex, UiPreferences.TrayIconStyles.Length - 1)]);
        UpdateToastPreview();

        // The tray redraws its icon from this; no need to wait for its poll.
        AppearanceChangeSignal.Notify();
    }

    private void TrayRefresh_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || TrayRefreshBox.SelectedIndex < 0) return;

        SettingsManager.Save("TrayRefreshSeconds",
            UiPreferences.TrayRefreshOptions[Math.Min(TrayRefreshBox.SelectedIndex, UiPreferences.TrayRefreshOptions.Length - 1)]);
        AppearanceChangeSignal.Notify();
    }

    private void SyncMonitorOverlayToggle()
    {
        var enabled = MonitorOverlayPreferences.Enabled;
        if (TogMonitorOverlay.IsChecked == enabled) return;
        var wasLoading = _themeLoading;
        _themeLoading = true;
        try { TogMonitorOverlay.IsChecked = enabled; }
        finally { _themeLoading = wasLoading; }
        UpdateHudPreview();
    }

    private void MonitorOverlay_Toggled(object sender, RoutedEventArgs e)
    {
        if (_themeLoading) return;

        SettingsManager.Save(MonitorOverlayPreferences.EnabledKey, TogMonitorOverlay.IsChecked == true ? 1 : 0);
        UpdateHudPreview();
        AppearanceChangeSignal.Notify();
    }

    private void MonitorDesign_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || MonitorDesignBox.SelectedIndex < 0) return;

        var design = (OverlayDesign)Math.Clamp(MonitorDesignBox.SelectedIndex, 0, MonitorOverlayPreferences.Designs.Length - 1);
        SettingsManager.Save(MonitorOverlayPreferences.DesignKey, design.ToString());
        UpdateHudPreview();
        AppearanceChangeSignal.Notify();
    }

    private void MonitorLayout_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || MonitorLayoutBox.SelectedIndex < 0) return;

        var layout = (OverlayLayout)Math.Clamp(MonitorLayoutBox.SelectedIndex, 0, MonitorOverlayPreferences.Layouts.Length - 1);
        SettingsManager.Save(MonitorOverlayPreferences.LayoutKey, layout.ToString());
        UpdateHudPreview(snapScroll: true);
        AppearanceChangeSignal.Notify();
    }

    private void MonitorPosition_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || MonitorPositionBox.SelectedIndex < 0) return;

        SettingsManager.Save(MonitorOverlayPreferences.PositionKey,
            MonitorOverlayPreferences.Positions[Math.Min(MonitorPositionBox.SelectedIndex, MonitorOverlayPreferences.Positions.Length - 1)]);
        UpdateHudPreview(snapScroll: true);
        AppearanceChangeSignal.Notify();
    }

    private void MonitorSize_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || MonitorSizeBox.SelectedIndex < 0) return;

        SettingsManager.Save(MonitorOverlayPreferences.SizeKey,
            MonitorOverlayPreferences.Sizes[Math.Min(MonitorSizeBox.SelectedIndex, MonitorOverlayPreferences.Sizes.Length - 1)]);
        UpdateHudPreview();
        AppearanceChangeSignal.Notify();
    }

    private void MonitorOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_themeLoading) return;

        var percent = Math.Clamp((int)Math.Round(e.NewValue), 0, 100);
        MonitorOpacityText.Text = $"{percent}%";
        UpdateHudPreview();
        _overlayOpacityDebouncer.Debounce(50, () =>
        {
            SettingsManager.Save(MonitorOverlayPreferences.OpacityKey, percent);
            AppearanceChangeSignal.Notify();
        });
    }

    private void MonitorTheme_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || MonitorThemeBox.SelectedIndex < 0) return;

        var mode = (OverlayThemeMode)Math.Clamp(MonitorThemeBox.SelectedIndex, 0, MonitorOverlayPreferences.ThemeModes.Length - 1);
        SettingsManager.Save(MonitorOverlayPreferences.ThemeKey, MonitorOverlayPreferences.ThemeModeLabel(mode));
        _hudPreviewBackdropOverride = null;
        UpdateHudPreview();
        AppearanceChangeSignal.Notify();
    }

    private void MonitorFont_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || MonitorFontBox.SelectedItem is not ComboBoxItem { Tag: string tag }) return;

        SettingsManager.Save(MonitorOverlayPreferences.FontKey, tag);
        UpdateHudPreview();
        AppearanceChangeSignal.Notify();
    }

    private void MonitorRefresh_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || MonitorRefreshBox.SelectedIndex < 0) return;

        SettingsManager.Save(MonitorOverlayPreferences.IntervalKey,
            MonitorOverlayPreferences.IntervalsMs[Math.Min(MonitorRefreshBox.SelectedIndex, MonitorOverlayPreferences.IntervalsMs.Length - 1)]);
        AppearanceChangeSignal.Notify();
    }

    private void MonitorThermalColor_Toggled(object sender, RoutedEventArgs e)
    {
        if (_themeLoading) return;

        SettingsManager.Save(MonitorOverlayPreferences.ThermalColorKey, TogMonitorThermalColor.IsChecked == true ? 1 : 0);
        UpdateHudPreview();
        AppearanceChangeSignal.Notify();
    }

    private void MonitorMetric_Changed(object sender, RoutedEventArgs e)
    {
        if (_themeLoading) return;

        var mask = MonitorMetric.None;
        foreach (var check in MetricCheckBoxes(MonitorMetricsGrid))
        {
            if (check.IsChecked == true && check.Tag is string id)
                mask |= MonitorOverlayPreferences.ParseMetrics(id);
        }

        SettingsManager.Save(MonitorOverlayPreferences.MetricsKey, MonitorOverlayPreferences.SerializeMetrics(mask));
        UpdateHudPreview();
        AppearanceChangeSignal.Notify();
    }

    /// <summary>One rounded pill per mode; clicking updates the live toast preview and opens the colour picker.</summary>
    private void BuildOsdColourSwatches()
    {
        if (OsdColourRow is null) return;
        OsdColourRow.Children.Clear();

        foreach (var (profile, name, _) in ModeColors.Choices)
        {
            var colour = ModeColors.For(profile);
            var modeBrush = new SolidColorBrush(Color.FromRgb(colour.R, colour.G, colour.B));
            var display = Loc.T(name);
            var isPreview = profile == _toastPreviewProfile;

            var inner = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            inner.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 8,
                Height = 8,
                Margin = new Thickness(0, 0, 6, 0),
                Fill = modeBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            var text = new TextBlock
            {
                Text = display,
                FontSize = 8.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            inner.Children.Add(text);

            var swatch = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 4, 9, 4),
                Margin = new Thickness(0, 0, 6, 5),
                Cursor = System.Windows.Input.Cursors.Hand,
                BorderThickness = new Thickness(1),
                Child = inner,
                ToolTip = Loc.F("{0}: the colour its toast and tray icon use", display)
            };
            if (isPreview)
                swatch.BorderBrush = modeBrush;
            else
                swatch.SetResourceReference(Border.BorderBrushProperty, "DesktopLine2Brush");
            swatch.SetResourceReference(Border.BackgroundProperty, "DesktopPanelInnerBrush");

            var picked = profile;
            var label = name;
            swatch.MouseLeftButtonUp += (_, _) =>
            {
                _toastPreviewProfile = picked;
                UpdateToastPreview();
                UpdateHudPreview();
                PickOsdColour(picked, label);
            };
            OsdColourRow.Children.Add(swatch);
        }
    }

    private void PickOsdColour(PowerProfile profile, string name)
    {
        using var dialog = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            Color = ModeColors.For(profile)
        };

        var remembered = LoadCustomColours();
        if (remembered.Length > 0) dialog.CustomColors = remembered;

        try
        {
            if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
            {
                BuildOsdColourSwatches();
                return;
            }

            ModeColors.Save(profile, dialog.Color);
            BuildOsdColourSwatches();
            UpdateToastPreview();
            UpdateHudPreview();
            AppearanceChangeSignal.Notify();
        }
        finally
        {
            RememberCustomColours(dialog);
        }

        Logger.Info($"Toast: {name} now uses {ModeColors.HexFor(profile)}.");
    }

    private void OsdColourReset_Click(object sender, RoutedEventArgs e)
    {
        ModeColors.Reset();
        BuildOsdColourSwatches();
        UpdateToastPreview();
        UpdateHudPreview();
        AppearanceChangeSignal.Notify();
    }

    private void ThemeMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_themeLoading) return;

        var mode = ThemeDarkTab.IsChecked == true ? AppTheme.Dark
            : ThemeLightTab.IsChecked == true ? AppTheme.Light
            : AppTheme.System;

        ThemeManager.SetMode(Application.Current, mode);
        OnThemeShown();
    }

    private void ThemePreset_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || ThemePresetBox.SelectedIndex < 0) return;

        var presets = ThemeManager.IsLight ? LightPresets : DarkPresets;
        if (ThemePresetBox.SelectedIndex >= presets.Length) return;
        var preset = presets[ThemePresetBox.SelectedIndex];

        ThemeManager.SetPreset(Application.Current, preset.Accent, preset.Surface, preset.Card);
        OnThemeShown();
    }

    private void ThemeSurface_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || ThemeSurfaceBox.SelectedIndex < 0) return;

        ThemeManager.SetBackground(Application.Current, ThemeManager.Surfaces[ThemeSurfaceBox.SelectedIndex].Surface);
        OnThemeShown();
    }

    private void ThemeCard_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || ThemeCardBox.SelectedIndex < 0) return;

        ThemeManager.SetSections(Application.Current, ThemeManager.Cards[ThemeCardBox.SelectedIndex].Card);
        OnThemeShown();
    }

    private void ThemeFont_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || ThemeFontBox.SelectedIndex < 0) return;

        ThemeManager.SetFont(Application.Current, ThemeManager.FontFamilies[ThemeFontBox.SelectedIndex].Family);
        OnThemeShown();
    }

    private void ThemeCorners_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || ThemeCornersBox.SelectedIndex < 0) return;

        var style = (CornerStyle)Math.Clamp(ThemeCornersBox.SelectedIndex, 0, 2);
        CornerStyles.Save(style);
        Shell?.ApplyWindowCorners(style);

        // The palette carries ChamferCutSize, so it has to be rebuilt for the new corners to show.
        ThemeManager.Set(Application.Current, ThemeManager.Choice);
        UpdateHudPreviewClip();
        UpdateToastPreviewClip();
    }

    private void ThemeUnit_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || ThemeUnitBox.SelectedIndex < 0) return;

        SettingsProfile.Save("TemperatureUnit", ThemeUnitBox.SelectedIndex == 1 ? 1 : 0);
        Vm?.RefreshTemperatureLabels();
        UpdateHudPreview();
        UpdateToastPreview();
        AppearanceChangeSignal.Notify();
    }

    private void ThemeChartAnim_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || ThemeChartAnimBox.SelectedIndex < 0) return;

        ChartMotionSettings.Save(UiPreferences.ChartAnimationModes[ThemeChartAnimBox.SelectedIndex]);
    }

    private void ThemeSmoothScroll_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || ThemeSmoothScrollBox.SelectedIndex < 0) return;

        SmoothScrollSettings.Save(UiPreferences.SmoothScrollModes[ThemeSmoothScrollBox.SelectedIndex]);
    }

    private void ThemeTransitions_Changed(object sender, RoutedEventArgs e)
    {
        if (_themeLoading) return;

        UiTransitionSettings.Save(TogThemeTransitions.IsChecked == true);
    }

    private void ThemeIconAnim_Changed(object sender, RoutedEventArgs e)
    {
        if (_themeLoading) return;

        IconMotionSettings.Save(TogThemeIconAnim.IsChecked == true);
    }

    private void ThemeWindowTransitions_Changed(object sender, RoutedEventArgs e)
    {
        if (_themeLoading) return;

        WindowTransitionSettings.Save(TogThemeWindowTransitions.IsChecked == true);
    }

    private void ThemeLanguage_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || ThemeLanguageBox.SelectedIndex < 0) return;

        SettingsManager.Save(Loc.SettingKey, Loc.Languages[ThemeLanguageBox.SelectedIndex].Code);
    }

    private void ThemeScrollbars_Changed(object sender, RoutedEventArgs e)
    {
        if (_themeLoading) return;

        var show = TogThemeScrollbars.IsChecked == true;
        SettingsProfile.Save("ShowScrollbars", show ? 1 : 0);
        SetScrollbars(show ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden);
        Shell?.ApplyScrollbars(show);
    }

    /// <summary>The UI scale multiplies the whole surface; the window layout is divided by it.</summary>
    private void ThemeScale_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || ThemeScaleBox.SelectedIndex < 0) return;

        var percent = ThemeScaleBox.SelectedIndex switch { 0 => 90, 2 => 110, 3 => 125, _ => 100 };
        SettingsProfile.Save("UiScale", percent);
        Shell?.ApplyDesktopScale(percent);
        ApplyHudPreviewLayout();
        ApplyToastPreviewLayout();
    }

    private void ThemeOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_themeLoading) return;

        var percent = (int)Math.Round(e.NewValue);
        ThemeOpacityText.Text = $"{percent}%";

        SettingsProfile.Save("WindowOpacity", percent);
        Shell?.ApplyWindowOpacity(percent);
    }

    private void ThemeCards_Changed(object sender, RoutedEventArgs e)
    {
        if (_themeLoading) return;

        SettingsProfile.Save("ShowTemperatureCard", TogCardTemperature.IsChecked == true ? 1 : 0);
        SettingsProfile.Save("ShowPowerCard", TogCardPower.IsChecked == true ? 1 : 0);
        SettingsProfile.Save("ShowDisplayCard", TogCardDisplay.IsChecked == true ? 1 : 0);
        SettingsProfile.Save("ShowFansCard", TogCardFans.IsChecked == true ? 1 : 0);

        Shell?.ApplyCardVisibility();
    }

    private void UpdateWindowSizeText()
    {
        if (ThemeWindowSizeText is null) return;

        var (width, height) = Shell?.LiveNormalSize()
            ?? (SettingsManager.Get("DesktopWidth", 1280), SettingsManager.Get("DesktopHeight", 820));
        ThemeWindowSizeText.Text = Shell?.WindowState == WindowState.Maximized
            ? Loc.F("{0} x {1} · full screen", width, height)
            : $"{width} x {height}";
    }

    private void ResetDesktopSize_Click(object sender, RoutedEventArgs e)
    {
        Shell?.ResetWindowSize();
        UpdateWindowSizeText();
    }

    /// <summary>
    /// Switching mode hands the session to the other process: the compact card and this window are
    /// separate windows, so the one that is not chosen closes.
    /// </summary>
    private void DashboardMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_themeLoading) return;

        var desktop = DashDesktopTab.IsChecked == true;
        if (desktop == DashboardModes.IsDesktop) return;

        Shell?.SwitchDashboardMode(desktop);
    }

    // --- setup: power: app profiles ------------------------------------------------------------

    private readonly List<AppProfileRule> _appRules = new();
    private bool _appLoading;

    private static readonly AppFanMode[] AppFanChoices =
        [AppFanMode.Leave, AppFanMode.Auto, AppFanMode.Max, AppFanMode.Custom];

    private sealed record RunningApp(string Executable, string Title);

    private bool _autoSwitchLoading;

    /// <summary>The AC/DC Auto-Switch pickers: every scene, with the source's default labelled.</summary>
    private void BuildAutoSwitchSceneChoices()
    {
        var scenes = SceneStore.Load();
        _autoSwitchLoading = true;
        try
        {
            FillAutoSwitchBox(AutoSwitchAcSceneBox, scenes, online: true);
            FillAutoSwitchBox(AutoSwitchDcSceneBox, scenes, online: false);
        }
        finally
        {
            _autoSwitchLoading = false;
        }
    }

    private static void FillAutoSwitchBox(ComboBox box, List<Scene> scenes, bool online)
    {
        var selected = SceneStore.AutoSwitchId(online);

        box.Items.Clear();
        foreach (var scene in scenes)
            box.Items.Add(new ComboBoxItem { Content = scene.Name, Tag = scene.Id });

        var index = scenes.FindIndex(scene => scene.Id == selected);
        box.SelectedIndex = index >= 0 ? index : (box.Items.Count > 0 ? 0 : -1);
    }

    private void AutoSwitchScene_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_autoSwitchLoading || sender is not ComboBox combo) return;
        if (combo.SelectedItem is not ComboBoxItem { Tag: string sceneId } || sceneId.Length == 0) return;

        // The markup Tag is the string "1"/"0", not an int: matching on int silently dropped every
        // save, which is why the picker came back on the default after a restart.
        var ac = combo.Tag?.ToString() == "1";
        SettingsManager.Save(ac ? SceneStore.AutoSwitchAcKey : SceneStore.AutoSwitchDcKey, sceneId);

        // Picking the scene for the source we are on should show up now, not at the next adapter
        // change: write the request and the tray applies it like a click.
        var isOnline = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus ==
                       System.Windows.Forms.PowerLineStatus.Online;

        if (SettingsManager.Get("AutoSwitch", 0) == 1 && ac == isOnline)
            SceneStore.SetActive(sceneId);
    }

    private void OnPowerShown()
    {
        // Both read the firmware, so they wait until this page is opened rather than running at
        // startup with the window still being built.
        InitializeUsbCharging();

        _appRules.Clear();
        _appRules.AddRange(AppProfileStore.Load());

        BuildNewAppChoices();
        BuildAppRuleList();
        UpdateAppProfileActiveText();
        BuildAutoSwitchSceneChoices();
        RefreshBatteryCalibration();
    }

    private int _calibrationTick;

    /// <summary>
    /// Shows the calibration card only where the controller reports the function, because a write
    /// to a model that does not implement it cannot be verified. The mode runs in the controller:
    /// it drains the pack to empty and charges it back to full, then clears the flag itself.
    /// </summary>
    private void RefreshBatteryCalibration(string? overrideStatus = null)
    {
        if (BatteryCalibrationCard is null) return;
        _batteryCalibrationProbed = true;

        if (AcerWmiManager.GetBatteryCalibration() is not { Supported: true } calibration)
        {
            BatteryCalibrationCard.Visibility = Visibility.Collapsed;
            return;
        }

        var onAc = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus ==
                   System.Windows.Forms.PowerLineStatus.Online;

        BatteryCalibrationCard.Visibility = Visibility.Visible;
        BatteryCalibrationButton.Content = calibration.Active ? Loc.T("Stop calibration") : Loc.T("Start calibration");
        BatteryCalibrationButton.IsEnabled = calibration.Active || onAc;
        if (BatteryCalibrationChip is not null)
        {
            BatteryCalibrationChip.Text = calibration.Active ? Loc.T("Running") : Loc.T("Not running");
            BatteryCalibrationChip.SetResourceReference(TextBlock.ForegroundProperty, calibration.Active ? "WarnBrush" : "TextMutedBrush");
        }
        BatteryCalibrationStatus.Text = overrideStatus ?? (calibration.Active
            ? Loc.T("Running. The controller stops on its own once the pack is full.")
            : onAc
                ? Loc.T("Not running. Start it when the machine can be left alone.")
                : Loc.T("Not running. Plug in the adapter to start a calibration."));
    }

    private async void BatteryCalibration_Click(object sender, RoutedEventArgs e)
    {
        if (AcerWmiManager.GetBatteryCalibration() is not { Supported: true } calibration) return;

        if (!calibration.Active)
        {
            var answer = MessageBox.Show(
                Loc.T("Calibration drains the battery to empty and charges it back to full, then stops on its own. It takes several hours, the adapter must stay connected and the machine should be left idle.\n\nStart the calibration now?"),
                Loc.T("Battery calibration"), MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;
        }

        BatteryCalibrationButton.IsEnabled = false;
        BatteryCalibrationStatus.Text = calibration.Active ? Loc.T("Stopping...") : Loc.T("Starting...");
        if (!await AcerWmiManager.SetBatteryCalibrationAsync(!calibration.Active))
            RefreshBatteryCalibration(Loc.T("The controller refused the request."));
        else
            RefreshBatteryCalibration();
    }
    /// <summary>Power modes the firmware exposes, in Acer's order; matches the mode buttons.</summary>
    private static PowerProfile[] AppProfileChoices() => AcerWmiManager.SupportedProfileChoices().ToArray();

    /// <summary>TrueHarmony presets a rule can ask for; "Leave" keeps whatever is playing.</summary>
    private static List<(string Key, string Label)> AppSoundChoices()
    {
        var choices = new List<(string Key, string Label)> { ("", Loc.T("Leave")) };
        foreach (var (key, label) in DtsTrueHarmony.Presets)
            choices.Add((key, label));
        return choices;
    }

    private void BuildNewAppChoices()
    {
        _appLoading = true;
        try
        {
            NewAppSceneBox.Items.Clear();
            NewAppSceneBox.Items.Add(new ComboBoxItem { Content = Loc.T("Choose a scene"), Tag = "" });
            foreach (var scene in SceneStore.Load())
                NewAppSceneBox.Items.Add(new ComboBoxItem { Content = scene.Name, Tag = scene.Id });
            NewAppSceneBox.SelectedIndex = NewAppSceneBox.Items.Count > 1 ? 1 : 0;

            if (AppRunningBox.Items.Count == 0)
            {
                AppRunningBox.Items.Add(new ComboBoxItem
                {
                    Content = Loc.T("Choose a running app"),
                    IsEnabled = false
                });
                AppRunningBox.SelectedIndex = 0;
            }

            AppEnabledToggle.IsChecked = AppProfileStore.Enabled;
        }
        finally
        {
            _appLoading = false;
        }
    }

    private void BuildAppRuleList()
    {
        _appLoading = true;
        try
        {
            AppProfileList.Children.Clear();

            if (_appRules.Count == 0)
            {
                var emptyText = new TextBlock
                {
                    Text = Loc.T("No rules yet. Add an app above."),
                    FontSize = 9,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center
                };
                emptyText.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");
                var emptyCard = new Border
                {
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(12, 12, 12, 12),
                    Child = emptyText
                };
                emptyCard.SetResourceReference(Border.CornerRadiusProperty, "DesktopInnerRadius");
                emptyCard.SetResourceReference(Border.BackgroundProperty, "DesktopBgBrush");
                emptyCard.SetResourceReference(Border.BorderBrushProperty, "DesktopLineBrush");
                AppProfileList.Children.Add(emptyCard);
                return;
            }

            for (var index = 0; index < _appRules.Count; index++)
            {
                AppProfileList.Children.Add(CreateAppRuleRow(_appRules[index], index));
            }
        }
        finally
        {
            _appLoading = false;
        }
    }

    private UIElement CreateAppRuleRow(AppProfileRule rule, int index)
    {
        // Rounded DesktopTextBox input so the name reads as editable.
        var name = new TextBox
        {
            Text = rule.DisplayName,
            FontSize = 9.5,
            FontWeight = FontWeights.SemiBold,
            Padding = new Thickness(7, 3, 7, 3),
            Tag = index,
            MinWidth = 140,
            MaxWidth = 240,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = Loc.T("Click to rename this rule; the executable stays the same.")
        };
        name.SetResourceReference(FrameworkElement.StyleProperty, "DesktopTextBox");
        name.LostFocus += AppRuleName_LostFocus;

        var executable = new TextBlock
        {
            Text = rule.Executable,
            FontSize = 8,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 2, 0, 0)
        };
        executable.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");
        executable.SetResourceReference(TextBlock.FontFamilyProperty, "NumFontFamily");

        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        left.Children.Add(name);
        left.Children.Add(executable);

        var sceneChoices = SceneChoices();
        var scene = new ComboBox
        {
            Width = 148,
            Tag = index,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 6, 0),
            ToolTip = Loc.T("Apply a scene while this app runs. The scene carries the mode, fans, sound and any CPU/GPU tuning; the rule itself has none.")
        };
        scene.SetResourceReference(FrameworkElement.StyleProperty, "DarkComboBox");
        foreach (var (id, label) in sceneChoices)
            scene.Items.Add(new ComboBoxItem { Content = label, Tag = id });
        scene.SelectedIndex = Math.Max(0, sceneChoices.FindIndex(c => c.Id == rule.SceneId));
        scene.SelectionChanged += AppRuleScene_Changed;

        var remove = new Button
        {
            Content = "\u00d7",
            Height = 24,
            Padding = new Thickness(8, 0, 8, 0),
            Tag = index,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = Loc.T("Remove this rule.")
        };
        remove.SetResourceReference(FrameworkElement.StyleProperty, "DangerButton");
        remove.Click += AppRuleRemove_Click;

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var column = 0; column < 2; column++)
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        row.Children.Add(left);
        Grid.SetColumn(scene, 1); row.Children.Add(scene);
        Grid.SetColumn(remove, 2); row.Children.Add(remove);

        var card = new Border
        {
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 6),
            Child = row
        };
        card.SetResourceReference(Border.CornerRadiusProperty, "DesktopInnerRadius");
        card.SetResourceReference(Border.BackgroundProperty, "DesktopPanelInnerBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "DesktopLineBrush");
        return card;
    }

    private void AppProfiles_Toggled(object sender, RoutedEventArgs e)
    {
        if (_appLoading) return;

        AppProfileStore.SetEnabled(AppEnabledToggle.IsChecked == true);
        AppProfileChangeSignal.Notify();
    }

    /// <summary>The rule list's scene picker: empty means the rule's own mode, fans and sound.</summary>
    private static List<(string Id, string Label)> SceneChoices()
    {
        var choices = new List<(string Id, string Label)> { ("", Loc.T("Choose a scene")) };
        foreach (var scene in SceneStore.Load())
            choices.Add((scene.Id, Loc.F("{0} · {1}", scene.Name, Loc.T(scene.Profile.ToString()))));
        return choices;
    }

    private void AppRuleScene_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_appLoading || sender is not ComboBox { Tag: int index } combo) return;
        if (index < 0 || index >= _appRules.Count) return;
        if (combo.SelectedItem is not ComboBoxItem { Tag: string sceneId }) return;

        _appRules[index].SceneId = sceneId;
        SaveAppRules();
        BuildAppRuleList();
    }

    private void AppRuleName_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox field) field.SetResourceReference(TextBox.BorderBrushProperty, "DesktopLine2Brush");
        if (_appLoading || sender is not TextBox { Tag: int index } box) return;
        if (index < 0 || index >= _appRules.Count) return;

        var name = (box.Text ?? "").Trim();
        if (name.Length == 0 || string.Equals(name, _appRules[index].DisplayName, StringComparison.Ordinal))
        {
            box.Text = _appRules[index].DisplayName;
            return;
        }

        _appRules[index].DisplayName = name;
        SaveAppRules();
    }





    private void AppRuleRemove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: int index }) return;
        if (index < 0 || index >= _appRules.Count) return;

        var removed = _appRules[index].Executable;
        _appRules.RemoveAt(index);
        SaveAppRules();
        BuildAppRuleList();
        UpdateAppProfileStatus(Loc.F("{0} removed.", removed));
    }

    private void AppBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Loc.T("Choose an app"),
            Filter = "Applications (*.exe)|*.exe",
            CheckFileExists = true
        };

        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

        var executable = System.IO.Path.GetFileName(dialog.FileName);
        string? display = null;
        try { display = System.Diagnostics.FileVersionInfo.GetVersionInfo(dialog.FileName).ProductName; }
        catch (System.IO.IOException) { }

        AddAppRule(executable, display);
    }

    private void AppRunningBox_DropDownOpened(object? sender, EventArgs e)
    {
        var previous = (AppRunningBox.SelectedItem as ComboBoxItem)?.Tag as RunningApp;
        AppRunningBox.Items.Clear();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var apps = new List<RunningApp>();

        foreach (var process in System.Diagnostics.Process.GetProcesses())
        {
            try
            {
                var title = process.MainWindowTitle;
                if (string.IsNullOrWhiteSpace(title)) continue;

                var executable = process.ProcessName + ".exe";
                if (string.Equals(process.ProcessName, "Nitrous", StringComparison.OrdinalIgnoreCase)) continue;
                if (!seen.Add(executable)) continue;

                apps.Add(new RunningApp(executable, title.Trim()));
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            finally
            {
                process.Dispose();
            }
        }

        foreach (var app in apps.OrderBy(a => a.Title, StringComparer.OrdinalIgnoreCase))
        {
            var item = new ComboBoxItem { Content = $"{app.Title} \u00b7 {app.Executable}", Tag = app };
            AppRunningBox.Items.Add(item);

            if (previous is not null &&
                string.Equals(previous.Executable, app.Executable, StringComparison.OrdinalIgnoreCase))
            {
                AppRunningBox.SelectedItem = item;
            }
        }

        if (AppRunningBox.Items.Count == 0)
            AppRunningBox.Items.Add(new ComboBoxItem { Content = Loc.T("No windowed apps found"), IsEnabled = false });
    }

    private void AppRunningAdd_Click(object sender, RoutedEventArgs e)
    {
        if (AppRunningBox.SelectedItem is not ComboBoxItem { Tag: RunningApp app })
        {
            UpdateAppProfileStatus(Loc.T("Pick a running app first."), warn: true);
            return;
        }

        AddAppRule(app.Executable, app.Title);
    }

    private void AddAppRule(string executable, string? displayName)
    {
        executable = System.IO.Path.GetFileName(executable);
        if (string.IsNullOrWhiteSpace(executable)) return;

        if (_appRules.Exists(rule => string.Equals(rule.Executable, executable, StringComparison.OrdinalIgnoreCase)))
        {
            UpdateAppProfileStatus(Loc.F("{0} is already in the list.", executable), warn: true);
            return;
        }

        var sceneId = NewAppSceneBox.SelectedItem is ComboBoxItem { Tag: string chosenScene } ? chosenScene : "";
        if (string.IsNullOrEmpty(sceneId))
        {
            UpdateAppProfileStatus(Loc.T("Pick a scene for the rule first."), warn: true);
            return;
        }

        _appRules.Add(new AppProfileRule
        {
            Executable = executable,
            DisplayName = string.IsNullOrWhiteSpace(displayName)
                ? System.IO.Path.GetFileNameWithoutExtension(executable)
                : displayName.Trim(),
            SceneId = sceneId,
            Enabled = true
        });

        SaveAppRules();
        BuildAppRuleList();
        UpdateAppProfileStatus(Loc.F("{0} added. It takes effect within a few seconds.", executable));
    }

    private void SaveAppRules()
    {
        AppProfileStore.Save(_appRules);
        AppProfileChangeSignal.Notify();
    }

    private void UpdateAppProfileStatus(string message, bool warn = false)
    {
        AppProfileStatus.Text = message;
        AppProfileStatus.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
        AppProfileStatus.SetResourceReference(TextBlock.ForegroundProperty, warn ? "WarnBrush" : "SuccessBrush");
    }

    /// <summary>Which rule is holding the mode right now; the tray writes it.</summary>
    private void UpdateAppProfileActiveText()
    {
        if (AppProfileActiveText is null) return;

        var active = SettingsManager.Get(AppProfileStore.ActiveKey, "");
        var text = string.IsNullOrWhiteSpace(active) ? Loc.T("No app rule active") : Loc.F("Active: {0}", active);

        if (AppProfileActiveText.Text != text) AppProfileActiveText.Text = text;
        AppProfileActiveText.SetResourceReference(
            TextBlock.ForegroundProperty, string.IsNullOrWhiteSpace(active) ? "TextDimBrush" : "AccentBrush");

        // The tray hotkey can flip the master switch; keep the page in step.
        var enabled = AppProfileStore.Enabled;
        if (!_appLoading && AppEnabledToggle.IsChecked != enabled)
        {
            _appLoading = true;
            AppEnabledToggle.IsChecked = enabled;
            _appLoading = false;
        }
    }

    // --- setup: sound -------------------------------------------------------------------------

    private sealed record MicRow(Slider Level, TextBlock Percent, CheckBox Mute, CheckBox Keep, TextBlock Status, Border Card, WrapPanel Chips);

    private readonly Dictionary<string, MicRow> _micRows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Nitrous.Mvvm.ActionDebouncer> _micPinDebouncers = new(StringComparer.OrdinalIgnoreCase);
    private bool _micLoading;
    private DateTime _micLastRefresh = DateTime.MinValue;

    private void OnSoundShown()
    {
        _micLastRefresh = DateTime.MinValue;
        RefreshMicrophones();
    }

    /// <summary>
    /// Every active input device with its level and its pin. The guard itself lives in the tray, so
    /// a level pinned here is put back even while this window is closed; this page only reads and
    /// writes the pins.
    /// </summary>
    private void RefreshMicrophones(bool force = false)
    {
        if (!force && (DateTime.UtcNow - _micLastRefresh).TotalMilliseconds < 2000) return;
        _micLastRefresh = DateTime.UtcNow;

        var devices = MicrophoneManager.Enumerate();
        var same = devices.Count == _micRows.Count && devices.All(device => _micRows.ContainsKey(device.Id));
        if (!same)
        {
            BuildMicrophoneList(devices);
            return;
        }

        var defaultId = MicrophoneManager.Read()?.Id ?? "";

        _micLoading = true;
        try
        {
            foreach (var device in devices)
            {
                if (!_micRows.TryGetValue(device.Id, out var row)) continue;

                row.Percent.Text = $"{device.Level * 100:0}%";
                if (!row.Level.IsMouseCaptureWithin)
                    row.Level.Value = Math.Round(device.Level * 100, 1);

                row.Mute.IsChecked = device.Muted;
                row.Keep.IsChecked = MicrophoneManager.PinLevel(device.Id) >= 0;
                row.Status.Text = MicrophoneStatus(device, defaultId);
                UpdateMicRowBadges(row, device, defaultId);
            }
        }
        finally
        {
            _micLoading = false;
        }
    }

    private void BuildMicrophoneList(List<MicrophoneManager.State> devices)
    {
        _micLoading = true;
        try
        {
            MicDeviceList.Children.Clear();
            _micRows.Clear();

            var defaultId = MicrophoneManager.Read()?.Id ?? "";

            for (var index = 0; index < devices.Count; index++)
            {
                MicDeviceList.Children.Add(CreateMicrophoneRow(devices[index], defaultId));
            }

            MicSummaryText.Text = devices.Count switch
            {
                0 => Loc.T("none"),
                1 => Loc.T("1 device"),
                _ => Loc.F("{0} devices", devices.Count)
            };
            MicEmptyText.Visibility = devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _micLoading = false;
        }
    }

    private UIElement CreateMicrophoneRow(MicrophoneManager.State device, string defaultId)
    {
        var isDefault = string.Equals(device.Id, defaultId, StringComparison.OrdinalIgnoreCase);
        var isPinned = MicrophoneManager.PinLevel(device.Id) >= 0;

        var name = new TextBlock
        {
            Text = device.Name,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

        var chips = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };

        var status = new TextBlock
        {
            Text = MicrophoneStatus(device, defaultId),
            FontSize = 8.5,
            Margin = new Thickness(0, 3, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };
        status.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        titleStack.Children.Add(name);
        titleStack.Children.Add(chips);
        titleStack.Children.Add(status);

        var percent = new TextBlock
        {
            Text = $"{device.Level * 100:0}%",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top
        };
        percent.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        percent.SetResourceReference(TextBlock.FontFamilyProperty, "NumFontFamily");

        var header = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(titleStack);
        Grid.SetColumn(percent, 1);
        header.Children.Add(percent);

        var level = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            Value = Math.Round(device.Level * 100, 1),
            Tag = device.Id,
            Margin = new Thickness(0, 0, 0, 8)
        };
        level.SetResourceReference(FrameworkElement.StyleProperty, "DiamondSlider");
        level.ValueChanged += MicrophoneLevel_Changed;

        var mute = new CheckBox
        {
            IsChecked = device.Muted,
            Tag = device.Id,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = Loc.T("Mutes this input at the Windows level.")
        };
        mute.SetResourceReference(FrameworkElement.StyleProperty, "ToggleSwitch");
        mute.Checked += MicrophoneMute_Toggled;
        mute.Unchecked += MicrophoneMute_Toggled;

        var keep = new CheckBox
        {
            IsChecked = isPinned,
            Tag = device.Id,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = Loc.T("Puts this level back if another program moves it, and logs the change.")
        };
        keep.SetResourceReference(FrameworkElement.StyleProperty, "ToggleSwitch");
        keep.Checked += MicrophoneKeep_Toggled;
        keep.Unchecked += MicrophoneKeep_Toggled;

        var inputLabel = new TextBlock
        {
            Text = Loc.T("Input level"),
            FontSize = 8.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        inputLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");

        var toggles = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        var muteLbl = new TextBlock { Text = Loc.T("Mute"), FontSize = 9, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        muteLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var keepLbl = new TextBlock { Text = Loc.T("Keep at this level"), FontSize = 9, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 6, 0) };
        keepLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        toggles.Children.Add(muteLbl);
        toggles.Children.Add(mute);
        toggles.Children.Add(keepLbl);
        toggles.Children.Add(keep);

        var footer = new Grid();
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.Children.Add(inputLabel);
        Grid.SetColumn(toggles, 1);
        footer.Children.Add(toggles);

        var body = new StackPanel();
        body.Children.Add(header);
        body.Children.Add(level);
        body.Children.Add(footer);

        var card = new Border
        {
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 8),
            Child = body
        };
        card.SetResourceReference(Border.CornerRadiusProperty, "DesktopInnerRadius");
        card.SetResourceReference(Border.BackgroundProperty, "DesktopPanelInnerBrush");
        card.SetResourceReference(Border.BorderBrushProperty, isPinned ? "AccentDeepBrush" : "DesktopLineBrush");

        var row = new MicRow(level, percent, mute, keep, status, card, chips);
        _micRows[device.Id] = row;
        UpdateMicRowBadges(row, device, defaultId);
        return card;
    }

    private void UpdateMicRowBadges(MicRow row, MicrophoneManager.State device, string defaultId)
    {
        var isDefault = string.Equals(device.Id, defaultId, StringComparison.OrdinalIgnoreCase);
        var isPinned = MicrophoneManager.PinLevel(device.Id) >= 0;
        row.Chips.Children.Clear();
        if (isDefault) row.Chips.Children.Add(BuildMicChip(Loc.T("Default"), "TextMutedBrush", "DesktopLineBrush"));
        if (isPinned) row.Chips.Children.Add(BuildMicChip(Loc.T("Pinned"), "AccentBrush", "AccentDeepBrush"));
        if (device.Muted) row.Chips.Children.Add(BuildMicChip(Loc.T("Muted"), "WarnBannerTextBrush", "WarnBannerBorderBrush"));
        row.Chips.Margin = row.Chips.Children.Count > 0 ? new Thickness(0, 4, 0, 0) : new Thickness(0);
        row.Card.SetResourceReference(Border.BorderBrushProperty, isPinned ? "AccentDeepBrush" : "DesktopLineBrush");
        row.Status.Text = MicrophoneStatus(device, defaultId);
    }

    private static Border BuildMicChip(string text, string fgKey, string borderKey)
    {
        var tb = new TextBlock { Text = text, FontSize = 7.5, FontWeight = FontWeights.SemiBold };
        tb.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
        var b = new Border
        {
            CornerRadius = new CornerRadius(99),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 1, 6, 1),
            Margin = new Thickness(0, 0, 5, 2),
            Child = tb
        };
        b.SetResourceReference(Border.BackgroundProperty, "DesktopBgBrush");
        b.SetResourceReference(Border.BorderBrushProperty, borderKey);
        return b;
    }

    private Grid ToggleRow(string label, CheckBox toggle)
    {
        var text = new TextBlock
        {
            Text = label,
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");

        toggle.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
        toggle.VerticalAlignment = VerticalAlignment.Center;

        var row = new Grid { Margin = new Thickness(0, 5, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(text);
        Grid.SetColumn(toggle, 1);
        row.Children.Add(toggle);
        return row;
    }

    private static string MicrophoneStatus(MicrophoneManager.State device, string defaultId)
    {
        var bits = new List<string>();

        if (string.Equals(device.Id, defaultId, StringComparison.OrdinalIgnoreCase))
            bits.Add(Loc.T("Default input"));

        var pinned = MicrophoneManager.PinLevel(device.Id);
        bits.Add(pinned >= 0 ? Loc.F("pinned at {0:0}%", pinned * 100) : Loc.T("not pinned"));
        return string.Join(" \u00b7 ", bits) + ".";
    }

    private void MicrophoneLevel_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_micLoading || sender is not Slider { Tag: string id } slider) return;
        if (!_micRows.TryGetValue(id, out var row)) return;

        if (!MicrophoneManager.SetLevel(id, slider.Value / 100.0)) return;

        row.Percent.Text = $"{slider.Value:0}%";
        if (MicrophoneManager.Read(id) is { } device)
            UpdateMicRowBadges(row, device, MicrophoneManager.Read()?.Id ?? "");

        // A moved slider on a pinned device is the new target: the pin follows the user, but
        // debounced per device so a drag does not rewrite the JSON pin on every pixel.
        if (MicrophoneManager.PinLevel(id) >= 0)
        {
            var level = slider.Value / 100.0;
            if (!_micPinDebouncers.TryGetValue(id, out var debouncer))
            {
                debouncer = new Nitrous.Mvvm.ActionDebouncer();
                _micPinDebouncers[id] = debouncer;
            }

            debouncer.Debounce(300, () =>
            {
                MicrophoneManager.SavePin(id, level);
                try
                {
                    slider.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_micRows.TryGetValue(id, out var pinnedRow) && MicrophoneManager.Read(id) is { } pinned)
                            UpdateMicRowBadges(pinnedRow, pinned, MicrophoneManager.Read()?.Id ?? "");
                    }));
                }
                catch (InvalidOperationException) { }
            });
        }
    }

    private void MicrophoneMute_Toggled(object sender, RoutedEventArgs e)
    {
        if (_micLoading || sender is not CheckBox { Tag: string id } check) return;
        if (!MicrophoneManager.SetMute(id, check.IsChecked == true))
        {
            Logger.Warn("Microphone: the mute switch did not take.");
            var actual = MicrophoneManager.Read(id);
            _micLoading = true;
            try { check.IsChecked = actual?.Muted == true; }
            finally { _micLoading = false; }
            if (actual is { } device && _micRows.TryGetValue(id, out var row))
                UpdateMicRowBadges(row, device, MicrophoneManager.Read()?.Id ?? "");
            return;
        }

        if (_micRows.TryGetValue(id, out var okRow) && MicrophoneManager.Read(id) is { } okDevice)
            UpdateMicRowBadges(okRow, okDevice, MicrophoneManager.Read()?.Id ?? "");
    }

    private void MicrophoneKeep_Toggled(object sender, RoutedEventArgs e)
    {
        if (_micLoading || sender is not CheckBox { Tag: string id } check) return;
        if (!_micRows.TryGetValue(id, out var row)) return;

        if (check.IsChecked == true)
        {
            MicrophoneManager.SavePin(id, row.Level.Value / 100.0);
            Logger.Info($"Microphone: keeping {MicrophoneManager.Read(id)?.Name ?? id} at {row.Level.Value:0}%.");
        }
        else
        {
            MicrophoneManager.RemovePin(id);
            Logger.Info("Microphone: the level guard was turned off for this device.");
        }

        if (MicrophoneManager.Read(id) is { } device)
            UpdateMicRowBadges(row, device, MicrophoneManager.Read()?.Id ?? "");
    }

    // --- setup: power -------------------------------------------------------------------------

    private bool _usbChargingLoading = true;
    private bool _usbChargingAvailable;
    private int _usbChargingFloor = 30;

    private void InitializeUsbCharging()
    {
        _usbChargingLoading = true;
        try
        {
            // Re-read every time the category opens (the tray can change it), so the list is rebuilt.
            UsbChargingFloorBox.Items.Clear();
            foreach (var floor in AcerWmiProtocol.UsbChargingFloors)
                UsbChargingFloorBox.Items.Add($"{floor}%");

            var state = AcerWmiManager.GetUsbCharging();
            _usbChargingAvailable = state.HasValue;

            TogUsbCharging.IsEnabled = _usbChargingAvailable;
            UsbChargingFloorBox.IsEnabled = _usbChargingAvailable;

            if (state is { } current)
            {
                _usbChargingFloor = current.Floor ?? 30;
                TogUsbCharging.IsChecked = current.On;
                UsbChargingFloorBox.SelectedIndex =
                    Math.Max(0, Array.IndexOf(AcerWmiProtocol.UsbChargingFloors, _usbChargingFloor));
            }
            else
            {
                UsbChargingFloorBox.SelectedIndex =
                    Math.Max(0, Array.IndexOf(AcerWmiProtocol.UsbChargingFloors, 30));
                TogUsbCharging.ToolTip =
                    Loc.T("Nitrous cannot reach this setting on this model; the OEM software may still offer it.");
            }

            if (UsbFloorWrap is not null)
            {
                var floorActive = _usbChargingAvailable && TogUsbCharging.IsChecked == true;
                UsbFloorWrap.Opacity = floorActive ? 1.0 : 0.38;
                UsbChargingFloorBox.IsEnabled = floorActive;
            }
        }
        finally
        {
            _usbChargingLoading = false;
        }
    }

    private void UsbCharging_Toggled(object sender, RoutedEventArgs e)
    {
        if (_usbChargingLoading || !_usbChargingAvailable) return;
        if (UsbFloorWrap is not null)
        {
            var floorActive = TogUsbCharging.IsChecked == true;
            UsbFloorWrap.Opacity = floorActive ? 1.0 : 0.38;
            UsbChargingFloorBox.IsEnabled = floorActive;
        }
        ApplyUsbCharging();
    }

    private void UsbChargingFloor_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (UsbChargingFloorBox.SelectedIndex >= 0)
            _usbChargingFloor = AcerWmiProtocol.UsbChargingFloors[UsbChargingFloorBox.SelectedIndex];

        if (_usbChargingLoading || !_usbChargingAvailable) return;
        ApplyUsbCharging();
    }

    private void ApplyUsbCharging()
    {
        try
        {
            var on = TogUsbCharging.IsChecked == true;
            if (!AcerWmiManager.SetUsbCharging(on, _usbChargingFloor))
                Logger.Warn($"USB charging: the firmware refused on={on} floor={_usbChargingFloor}.");
        }
        catch (Exception ex)
        {
            Logger.Warn("USB charging: the change could not be applied.", ex);
        }
    }

    // --- setup --------------------------------------------------------------------------------

    private bool _stickyKeysLoading = true;

    private void SetupNav_Checked(object sender, RoutedEventArgs e) => ShowCategory();

    // Clicking the already-checked tab fires no Checked, so Click re-shows the category (clearing search).
    private void SetupNav_Click(object sender, RoutedEventArgs e)
    {
        if (SetupSearchPanel?.Visibility == Visibility.Visible || (SetupSearchBox?.Text?.Length > 0))
            ShowCategory();
    }

    /// <summary>
    /// One SETUP category at a time. The Theme category is filled from settings when it opens, not
    /// on every visit to SETUP, because building the preset list and the swatches costs a frame.
    /// </summary>
    /// <summary>Which category is on screen, so the next one slides in from the right side.</summary>
    private int _categoryIndex = -1;

    /// <summary>True while the slide started by <see cref="PrepareSlide"/> is still owed to ShowCategory.</summary>
    private bool _entrySlidePending;

    /// <summary>
    /// Starts the entry slide for every category panel in the same frame the page becomes visible.
    /// <see cref="ShowCategory"/> is deferred so its firmware reads never hold up the click; starting
    /// the slide there instead left the content parked at the offset for ~60 ms, which reads as a pop
    /// followed by a slide - a bounce.
    /// </summary>
    internal void PrepareSlide(double from)
    {
        foreach (var panel in new FrameworkElement[]
                 {
                     SetupPowerPanel, SetupSystemPanel, SetupKeysPanel, SetupThemePanel, SetupSoundPanel,
                     SetupAboutPanel
                 })
        {
            Slide(panel, from);
        }

        _entrySlidePending = true;
    }

    /// <summary>Slide-direction index in XAML tab order: Power, System, Keyboard, Sound, Theme, About.</summary>
    internal static int CategorySlideIndex(string category) => category switch
    {
        "power" => 0,
        "system" => 1,
        "keys" => 2,
        "sound" => 3,
        "theme" => 4,
        _ => 5
    };

    internal void ShowCategory()
    {
        if (SetupPowerPanel is null) return;
        ClearActiveHighlight();

        if (SetupSearchBox is not null && (SetupSearchBox.Text?.Length > 0))
        {
            _clearingSearch = true;
            try { SetupSearchBox.Text = ""; }
            finally { _clearingSearch = false; }
        }
        if (SetupSearchPanel is not null) SetupSearchPanel.Visibility = Visibility.Collapsed;
        if (SetupSearchEmpty is not null) SetupSearchEmpty.Visibility = Visibility.Collapsed;

        var power = SetupPowerTab.IsChecked == true;
        var system = SetupSystemTab.IsChecked == true;
        var keys = SetupKeysTab.IsChecked == true;
        var theme = SetupThemeTab.IsChecked == true;
        var sound = SetupSoundTab.IsChecked == true;
        var about = SetupAboutTab.IsChecked == true;

        SetupPowerPanel.Visibility = power ? Visibility.Visible : Visibility.Collapsed;
        SetupSystemPanel.Visibility = system ? Visibility.Visible : Visibility.Collapsed;
        SetupKeysPanel.Visibility = keys ? Visibility.Visible : Visibility.Collapsed;
        SetupThemePanel.Visibility = theme ? Visibility.Visible : Visibility.Collapsed;
        SetupSoundPanel.Visibility = sound ? Visibility.Visible : Visibility.Collapsed;
        SetupAboutPanel.Visibility = about ? Visibility.Visible : Visibility.Collapsed;

        // The category that just appeared eases in from the direction of travel. Horizontal, to
        // match the page slides: the rail is static, so only the content reads as moving.
        var category = CategorySlideIndex(power ? "power" : system ? "system" : keys ? "keys" : sound ? "sound" : theme ? "theme" : "about");
        var from = _categoryIndex < 0 || category >= _categoryIndex ? 14 : -14;
        _categoryIndex = category;

        if (power) OnPowerShown();
        if (system) RefreshBootLogo();
        if (keys) RefreshKeyboardCategory();
        if (theme) OnThemeShown();
        if (sound) OnSoundShown();

        // On entry the slide is already running from PrepareSlide, started in the click frame.
        // Elsewhere it starts here, after the category's data, so a list or scrollbar appearing
        // under a running animation cannot reflow it mid-flight.
        var entry = _entrySlidePending;
        _entrySlidePending = false;

        if (!entry)
        {
            Slide(power ? SetupPowerPanel
                : system ? SetupSystemPanel
                : keys ? SetupKeysPanel
                : theme ? SetupThemePanel
                : sound ? SetupSoundPanel
                : SetupAboutPanel, from);
        }
    }

    /// <summary>A transform, not a fade: 14 px of travel reads as a transition with no layer cost.</summary>
    private static void Slide(FrameworkElement? panel, double from) =>
        UiTransitions.SlideX(panel, from, 150);

    /// <summary>Everything the Keyboard category needs from the hardware, read off the UI thread.</summary>
    private sealed record KeyboardCategoryProbe(
        (int Brightness, int TimeoutSeconds)? Controller,
        bool? FirmwareAutoOff,
        bool TimeoutViaWmi,
        bool LightingAvailable,
        bool Zoned,
        bool SoundSync,
        (int Brightness, int TimeoutSeconds)? WmiBrightness,
        bool StepsReduced,
        bool ReadbackBlind,
        IReadOnlyList<int> BrightnessLevels,
        bool? BacklightIsAcpi,
        (bool Supported, bool Locked)? WindowsKeyLock);

    private bool _keyboardRefreshInFlight;

    internal bool IsKeyboardRefreshInFlight => _keyboardRefreshInFlight;

    /// <summary>
    /// The auto-off lives on the embedded controller, not the lighting controller, so it can be
    /// missing even where the zones work. Probed when the category first opens: the probe opens the
    /// HID device, which is not something to repeat per visit. The probes block for a second or
    /// two, so they run on a thread-pool thread and only the control updates come back here;
    /// a synchronous probe held up the category slide that starts in the same frame.
    /// </summary>
    private void RefreshKeyboardCategory()
    {
        if (_keyboardRefreshInFlight) return;
        _keyboardRefreshInFlight = true;

        var firstLoad = !_timeoutLoaded;
        if (firstLoad)
        {
            _timeoutLoaded = true;
            _timeoutLoading = true;
            KeyboardTimeoutBox.Items.Clear();
            foreach (var (name, _) in KeyboardTimeouts)
                KeyboardTimeoutBox.Items.Add(Loc.T(name));
            var savedTimeout = SettingsManager.Get("KbBacklightTimeout", 0);
            var timeoutIndex = Array.FindIndex(KeyboardTimeouts, t => t.Seconds == savedTimeout);
            KeyboardTimeoutBox.SelectedIndex = timeoutIndex >= 0 ? timeoutIndex : 0;
            KeyboardTimeoutBox.IsEnabled = false;
            if (SettingsManager.GetValueNames().Contains("KbTimeoutRefused"))
                SettingsManager.Delete("KbTimeoutRefused");
        }

        _ = RefreshKeyboardCategoryAsync(firstLoad);
    }

    private async Task RefreshKeyboardCategoryAsync(bool firstLoad)
    {
        try
        {
            var probe = await Task.Run(() => ProbeKeyboardCategory(firstLoad));

            if (firstLoad) ApplyKeyboardTimeout(probe);
            if (firstLoad)
            {
                ApplyKeyboardFirmware(probe);
                _keyboardProbed = true;
            }
            ApplyLightHotkeyRows(probe.Zoned, probe.SoundSync);
            if (probe.WindowsKeyLock is { } winLock) ApplyWindowsKeyLockState(winLock);
        }
        catch (Exception ex)
        {
            Logger.Warn("Keyboard: could not read the keyboard settings.", ex);
            if (firstLoad) _timeoutLoading = false;
        }
        finally
        {
            _keyboardRefreshInFlight = false;
        }
    }

    private static KeyboardCategoryProbe ProbeKeyboardCategory(bool firstLoad)
    {
        (int Brightness, int TimeoutSeconds)? controller = null;
        bool? firmware = null;
        var timeoutViaWmi = false;
        var timeoutAvailable = false;

        if (firstLoad)
        {
            controller = AcerWmiManager.GetKeyboardBacklightTimeout();
            timeoutAvailable = controller is not null;

            // Where there is no EC HID, the same setting is a firmware timeout reachable over
            // APGeAction, and it only offers 30 seconds or never.
            if (!timeoutAvailable)
            {
                firmware = AcerWmiManager.GetKeyboardAutoOff();
                timeoutViaWmi = firmware.HasValue;
            }
        }

        var lightingAvailable = KeyboardLighting.IsAvailable();
        var zoned = lightingAvailable &&
                    AcerCapabilitiesProvider.Current.Smbios.KeyboardColor is not 1;
        var soundSync = SoundSyncAvailable(zoned);

        (int Brightness, int TimeoutSeconds)? wmiBrightness = null;
        var stepsReduced = false;
        var readbackBlind = false;
        IReadOnlyList<int> brightnessLevels = AcerWmiManager.KeyboardBrightnessLevels;
        bool? backlightIsAcpi = null;

        if (firstLoad && !lightingAvailable)
        {
            wmiBrightness = timeoutAvailable ? null : AcerWmiManager.GetWmiKeyboardBacklight();
            var brightnessViaWmi = wmiBrightness is not null;

            // Learn which steps this keyboard keeps, once: some take only off/50/100 and silently
            // discard the rest, so the box and the pulse must not offer levels it ignores.
            if (brightnessViaWmi)
                AcerWmiManager.ProbeKeyboardBrightnessLevels();

            stepsReduced = AcerWmiManager.KeyboardBrightnessStepsReduced;
            readbackBlind = AcerWmiManager.BacklightLevelReadbackBlind;
            brightnessLevels = AcerWmiManager.KeyboardBrightnessLevels.ToArray();

            var brightnessAvailable = (timeoutAvailable || brightnessViaWmi) &&
                                      !(brightnessViaWmi && stepsReduced);
            if (brightnessAvailable)
                backlightIsAcpi = AcerWmiManager.GetKeyboardBacklightPath() == AcerWmiManager.KeyboardBacklightPath.Wmi;
        }

        (bool Supported, bool Locked)? windowsKeyLock = null;
        try
        {
            windowsKeyLock = AcerWmiManager.GetWindowsKeyLock();
        }
        catch (Exception ex)
        {
            Logger.Warn("Windows key lock: could not read the setting.", ex);
        }

        return new KeyboardCategoryProbe(
            controller, firmware, timeoutViaWmi, lightingAvailable, zoned, soundSync,
            wmiBrightness, stepsReduced, readbackBlind, brightnessLevels, backlightIsAcpi, windowsKeyLock);
    }

    private void ApplyKeyboardTimeout(KeyboardCategoryProbe probe)
    {
        _timeoutLoading = true;
        try
        {
            _timeoutAvailable = probe.Controller is not null;
            _timeoutViaWmi = probe.TimeoutViaWmi;

            var usable = _timeoutAvailable || _timeoutViaWmi;
            var offered = _timeoutViaWmi ? KeyboardTimeouts.Take(2).ToArray() : KeyboardTimeouts;

            KeyboardTimeoutBox.Items.Clear();
            foreach (var (name, _) in offered)
                KeyboardTimeoutBox.Items.Add(Loc.T(name));

            // The controller is the truth: NitroSense or a firmware reset can change the auto-off
            // without Nitrous knowing, and showing the saved value would claim a state it is not in.
            var saved = SettingsManager.Get("KbBacklightTimeout", 0);
            if (probe.Controller is { } reported &&
                Array.Exists(KeyboardTimeouts, t => t.Seconds == reported.TimeoutSeconds))
            {
                saved = reported.TimeoutSeconds;
            }
            else if (probe.FirmwareAutoOff is { } on)
            {
                saved = on ? 30 : 0;
            }

            var index = Array.FindIndex(KeyboardTimeouts, t => t.Seconds == saved);
            KeyboardTimeoutBox.SelectedIndex = index >= 0 && index < offered.Length ? index : 0;
            KeyboardTimeoutBox.IsEnabled = usable;
            KeyboardTimeoutBox.ToolTip = usable
                ? null
                : Loc.T("Nitrous cannot reach this setting on this model; the OEM software may still offer it.");
        }
        finally
        {
            _timeoutLoading = false;
        }
    }

    /// <summary>Whether the keyboard has RGB zones, which screen sync and effects need (mirrors the tray).</summary>
    private static bool LightingZoned() =>
        KeyboardLighting.IsAvailable() &&
        AcerCapabilitiesProvider.Current.Smbios.KeyboardColor is not 1;

    /// <summary>Whether sound sync has a path: RGB zones or a backlight with all five steps (mirrors the tray).</summary>
    private static bool SoundSyncAvailable() => SoundSyncAvailable(LightingZoned());

    private static bool SoundSyncAvailable(bool zoned)
    {
        if (zoned) return true;

        var path = AcerWmiManager.GetKeyboardBacklightPath();
        if (path == AcerWmiManager.KeyboardBacklightPath.None) return false;

        AcerWmiManager.LoadKeyboardBrightnessLevels();
        return path != AcerWmiManager.KeyboardBacklightPath.Wmi
            || !AcerWmiManager.KeyboardBrightnessStepsReduced;
    }

    /// <summary>The tray never registers these hotkeys where sync/effects cannot work, so hide their rows too.</summary>
    internal void RefreshLightHotkeyRows()
    {
        if (HotkeyScreenSyncRow is null || HotkeySoundSyncRow is null || HotkeyNextEffectRow is null) return;

        ApplyLightHotkeyRows(LightingZoned(), SoundSyncAvailable());
    }

    private void ApplyLightHotkeyRows(bool zoned, bool soundSync)
    {
        if (HotkeyScreenSyncRow is null || HotkeySoundSyncRow is null || HotkeyNextEffectRow is null) return;

        HotkeyScreenSyncRow.Visibility = zoned ? Visibility.Visible : Visibility.Collapsed;
        HotkeyNextEffectRow.Visibility = zoned ? Visibility.Visible : Visibility.Collapsed;
        HotkeySoundSyncRow.Visibility = soundSync ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// The firmware backlight and its sound pulse, for models with no lighting controller: the EC
    /// HID keeps the level on the newer units, APGeAction on the WMI-only ones. Keyboards with a
    /// controller have both on the LIGHT page, so this stays collapsed there.
    /// </summary>
    private void ApplyKeyboardFirmware(KeyboardCategoryProbe probe)
    {
        if (probe.LightingAvailable) return;

        _brightnessViaWmi = probe.WmiBrightness is not null;

        _brightnessAvailable = (_timeoutAvailable || _brightnessViaWmi) &&
            !(_brightnessViaWmi && probe.StepsReduced);

        KeyboardFirmwareCard.Visibility = _brightnessAvailable ? Visibility.Visible : Visibility.Collapsed;
        if (!_brightnessAvailable) return;

        _brightnessSyncUpdating = true;
        try
        {
            var saved = SettingsManager.Get("KbBrightLevel", 100);
            if (_brightnessViaWmi && !probe.ReadbackBlind &&
                probe.WmiBrightness is { } reported &&
                probe.BrightnessLevels.Contains(reported.Brightness))
            {
                saved = reported.Brightness;
            }

            _brightnessLevel = probe.BrightnessLevels.MinBy(level => Math.Abs(level - saved));

            var levels = probe.BrightnessLevels;
            KeyboardBrightnessBox.Items.Clear();
            foreach (var level in levels)
                KeyboardBrightnessBox.Items.Add(level == 0 ? Loc.T("Off") : $"{level}%");

            for (var index = 0; index < levels.Count; index++)
            {
                if (levels[index] != _brightnessLevel) continue;
                KeyboardBrightnessBox.SelectedIndex = index;
                break;
            }

            var syncOn = SettingsManager.Get("KbSyncEnabled", 0) == 1 &&
                         string.Equals(SettingsManager.Get("KbSyncSource", ""), LightingSync.SourceSound,
                             StringComparison.OrdinalIgnoreCase);

            TogBrightnessSync.IsChecked = syncOn;
            TogBrightnessAtStartup.IsChecked = SettingsManager.Get("KbBrightStartup", 0) == 1;

            var mode = SettingsManager.Get("KbBrightSyncMode", LightingSync.SoundModeVibe);
            BrightnessSyncModeBox.SelectedIndex =
                string.Equals(mode, LightingSync.SoundModePeak, StringComparison.OrdinalIgnoreCase) ? 2
                : string.Equals(mode, LightingSync.SoundModeBeat, StringComparison.OrdinalIgnoreCase) ? 1
                : 0;

            var sensitivity = Math.Clamp(SettingsManager.Get("KbSoundSensitivity", 4), 1, 10);
            BrightnessSyncSensitivity.Value = sensitivity;
            BrightnessSyncSensitivityText.Text = sensitivity.ToString();
        }
        finally
        {
            _brightnessSyncUpdating = false;
        }

        if (probe.BacklightIsAcpi is { } backlightIsAcpi) _brightnessBacklightIsAcpi = backlightIsAcpi;
        UpdateBrightnessSyncUi();
    }

    private void KeyboardBrightness_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_brightnessSyncUpdating || KeyboardBrightnessBox.SelectedIndex < 0) return;

        var levels = AcerWmiManager.KeyboardBrightnessLevels;
        var index = Math.Clamp(KeyboardBrightnessBox.SelectedIndex, 0, levels.Count - 1);
        _brightnessLevel = levels[index];
        SettingsManager.Save("KbBrightLevel", _brightnessLevel);

        if (AcerWmiManager.SetKeyboardBrightness(_brightnessLevel))
        {
            KeyboardBrightnessStatus.Visibility = Visibility.Collapsed;
            return;
        }

        KeyboardBrightnessStatus.Text = Loc.T("Brightness refused");
        KeyboardBrightnessStatus.Visibility = Visibility.Visible;
    }

    private void BrightnessStartup_Toggled(object sender, RoutedEventArgs e)
    {
        if (_brightnessSyncUpdating) return;
        SettingsManager.Save("KbBrightStartup", TogBrightnessAtStartup.IsChecked == true ? 1 : 0);
    }

    /// <summary>
    /// The sound pulse on a model whose only backlight control is the firmware brightness path. The
    /// tray worker owns the writes; this is the switch and its options.
    /// </summary>
    private void BrightnessSync_Toggled(object sender, RoutedEventArgs e)
    {
        if (_brightnessSyncUpdating || !_brightnessAvailable) return;

        var on = TogBrightnessSync.IsChecked == true;

        if (on && _brightnessLevel == 0)
        {
            // A zero backlight would make the pulse invisible; 100 is also the level restored later.
            _brightnessLevel = 100;
            SettingsManager.Save("KbBrightLevel", 100);

            _brightnessSyncUpdating = true;
            try { KeyboardBrightnessBox.SelectedIndex = AcerWmiManager.KeyboardBrightnessLevels.Count - 1; }
            finally { _brightnessSyncUpdating = false; }
        }

        SettingsManager.Save("KbSyncEnabled", on ? 1 : 0);
        if (on) SettingsManager.Save("KbSyncSource", LightingSync.SourceSound);

        UpdateBrightnessSyncUi();
    }

    private void BrightnessSyncMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_brightnessSyncUpdating || BrightnessSyncModeBox.SelectedIndex < 0) return;

        SettingsManager.Save("KbBrightSyncMode", BrightnessSyncModeBox.SelectedIndex switch
        {
            2 => LightingSync.SoundModePeak,
            1 => LightingSync.SoundModeBeat,
            _ => LightingSync.SoundModeVibe
        });
    }

    private void BrightnessSyncSensitivity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        var value = (int)Math.Round(e.NewValue);
        if (BrightnessSyncSensitivityText is not null) BrightnessSyncSensitivityText.Text = value.ToString();
        if (!IsLoaded || _brightnessSyncUpdating) return;

        SettingsManager.Save("KbSoundSensitivity", value);
    }

    private void UpdateBrightnessSyncUi()
    {
        var on = _brightnessAvailable && TogBrightnessSync.IsChecked == true;

        BrightnessSyncOptions.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        KeyboardBrightnessBox.IsEnabled = _brightnessAvailable && !on;
        BrightnessSyncStatus.Text = on ? Loc.T("The tray is pulsing the backlight with the system audio.") : string.Empty;

        // Some Acer units drive the backlight through ACPI, where this traffic has caused audio
        // latency; say so rather than making the toggle a trap.
        BrightnessSyncLatencyHint.Visibility = BrightnessBacklightIsAcpi()
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private bool? _brightnessBacklightIsAcpi;

    private bool BrightnessBacklightIsAcpi() => _brightnessBacklightIsAcpi ??=
        AcerWmiManager.GetKeyboardBacklightPath() == AcerWmiManager.KeyboardBacklightPath.Wmi;

    private bool _brightnessAvailable;
    private bool _brightnessViaWmi;
    private int _brightnessLevel = 100;
    private bool _brightnessSyncUpdating;

    private async void KeyboardTimeout_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_timeoutLoading || KeyboardTimeoutBox.SelectedIndex < 0) return;

        var seconds = KeyboardTimeouts[KeyboardTimeoutBox.SelectedIndex].Seconds;
        var previous = SettingsManager.Get("KbBacklightTimeout", 0);
        if (!Array.Exists(KeyboardTimeouts, t => t.Seconds == previous)) previous = 0;

        if (!_timeoutAvailable)
        {
            if (!_timeoutViaWmi) return;

            // This model keeps the setting as a firmware timeout over APGeAction, which only offers
            // 30 seconds or never. The write is read back, so a refusal is reported, not claimed.
            if (AcerWmiManager.SetKeyboardAutoOff(seconds != 0, _brightnessAvailable ? _brightnessLevel : null))
            {
                SettingsManager.Save("KbBacklightTimeout", seconds);
                KeyboardTimeoutStatus.Visibility = Visibility.Collapsed;
            }
            else
            {
                ShowTimeoutStatus(Loc.T("Auto-off refused"));
                RestoreKeyboardTimeoutSelection(null, previous);
            }
            return;
        }

        try
        {
            if (!AcerWmiManager.SetKeyboardBacklightTimeout(
                    seconds, _brightnessAvailable ? _brightnessLevel : null))
            {
                ShowTimeoutStatus(Loc.T("Auto-off refused"));
                RestoreKeyboardTimeoutSelection(null, previous);
                return;
            }

            // The controller answers "done" even where it has nowhere to store an auto-off, so the
            // value it reports afterwards is the only proof the change was applied.
            var applied = await ReadKeyboardTimeoutAsync(seconds);
            if (applied is { } state && state.TimeoutSeconds == seconds)
            {
                SettingsManager.Save("KbBacklightTimeout", seconds);
                KeyboardTimeoutStatus.Visibility = Visibility.Collapsed;
                return;
            }

            if (applied is { } reported)
                Logger.Warn($"Keyboard: auto-off write mismatch: attempted {seconds}s, controller reports {reported.TimeoutSeconds}s.");
            else
                Logger.Warn("Keyboard: could not read the auto-off back.");

            ShowTimeoutStatus(Loc.T("This controller did not store the value."));
            RestoreKeyboardTimeoutSelection(applied?.TimeoutSeconds, previous);
        }
        catch (Exception ex)
        {
            Logger.Warn("Keyboard: the auto-off could not be applied.", ex);
            ShowTimeoutStatus(Loc.T("Auto-off failed. See the log."));
            RestoreKeyboardTimeoutSelection(null, previous);
        }
    }

    private void RestoreKeyboardTimeoutSelection(int? reportedSeconds, int previousSeconds)
    {
        var target = reportedSeconds is { } reported &&
            Array.Exists(KeyboardTimeouts, t => t.Seconds == reported)
                ? reported
                : previousSeconds;
        var index = Array.FindIndex(KeyboardTimeouts, t => t.Seconds == target);
        if (index < 0 || index >= KeyboardTimeoutBox.Items.Count) index = 0;

        _timeoutLoading = true;
        try { KeyboardTimeoutBox.SelectedIndex = index; }
        finally { _timeoutLoading = false; }
    }

    private static async Task<(int Brightness, int TimeoutSeconds)?> ReadKeyboardTimeoutAsync(int wanted)
    {
        (int Brightness, int TimeoutSeconds)? last = null;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var state = AcerWmiManager.GetKeyboardBacklightTimeout();
            if (state is { } value && value.TimeoutSeconds == wanted) return state;
            if (state != null) last = state;
            if (attempt < 2) await Task.Delay(80);
        }

        return last;
    }

    private void ShowTimeoutStatus(string message)
    {
        KeyboardTimeoutStatus.Text = message;
        KeyboardTimeoutStatus.Visibility = Visibility.Visible;
    }

    private static readonly (string Name, int Seconds)[] KeyboardTimeouts =
    {
        ("Never", 0),
        ("30 seconds", 30),
        ("1 minute", 60),
        ("5 minutes", 300)
    };

    private bool _timeoutLoading;
    private bool _timeoutLoaded;
    private bool _timeoutAvailable;
    private bool _timeoutViaWmi;

    /// <summary>
    /// Sticky Keys is a Windows accessibility setting, not firmware. The flags carry other
    /// preferences (confirmation, sound), so the current state is read and only this bit changed.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct StickyKeysState
    {
        public uint cbSize;
        public uint dwFlags;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(
        uint uiAction, uint uiParam, ref StickyKeysState pvParam, uint fWinIni);

    private const uint SpiGetStickyKeys = 0x003A;
    private const uint SpiSetStickyKeys = 0x003B;
    private const uint SpifUpdateIniFile = 0x01;
    private const uint SpifSendChange = 0x02;
    private const uint SkfStickyKeySon = 0x00000001;

    private void InitializeStickyKeys()
    {
        _stickyKeysLoading = true;
        try
        {
            var state = new StickyKeysState { cbSize = (uint)Marshal.SizeOf<StickyKeysState>() };
            if (SystemParametersInfo(SpiGetStickyKeys, 0, ref state, 0))
                TogStickyKeys.IsChecked = (state.dwFlags & SkfStickyKeySon) != 0;
        }
        catch (Exception ex)
        {
            Logger.Warn("Sticky Keys: could not read the current state.", ex);
        }
        finally
        {
            _stickyKeysLoading = false;
        }
    }

    private void StickyKeys_Toggled(object sender, RoutedEventArgs e)
    {
        if (_stickyKeysLoading) return;

        try
        {
            var state = new StickyKeysState { cbSize = (uint)Marshal.SizeOf<StickyKeysState>() };
            if (!SystemParametersInfo(SpiGetStickyKeys, 0, ref state, 0))
            {
                Logger.Warn("Sticky Keys: could not read the setting before writing it.");
                return;
            }

            var wanted = TogStickyKeys.IsChecked == true;
            state.dwFlags = wanted
                ? state.dwFlags | SkfStickyKeySon
                : state.dwFlags & ~SkfStickyKeySon;

            if (!SystemParametersInfo(SpiSetStickyKeys, 0, ref state, SpifUpdateIniFile | SpifSendChange))
                Logger.Warn("Sticky Keys: Windows refused the change.");
        }
        catch (Exception ex)
        {
            Logger.Warn("Sticky Keys: could not apply the change.", ex);
        }
    }

    // --- Windows key lock ----------------------------------------------------------------

    private EventWaitHandle? _windowsKeyLockSignal;
    private RegisteredWaitHandle? _windowsKeyLockWait;
    private bool _windowsKeyLockLoading = true;
    private bool _windowsKeyLockBusy;
    private bool _windowsKeyLockAvailable;
    private bool _windowsKeyLockRefreshInFlight;

    private void InitializeWindowsKeyLock()
    {
        _windowsKeyLockLoading = true;
        (bool Supported, bool Locked)? state = null;

        try
        {
            state = AcerWmiManager.GetWindowsKeyLock();
            if (state is { } reported)
                Logger.Info($"Windows key lock: firmware reports supported={reported.Supported}, locked={reported.Locked}.");
            else
                Logger.Warn("Windows key lock: the firmware did not answer.");
        }
        catch (Exception ex)
        {
            Logger.Warn("Windows key lock: could not read the setting.", ex);
        }
        finally
        {
            ApplyWindowsKeyLockState(state);
            _windowsKeyLockLoading = false;
        }
    }

    private void RefreshWindowsKeyLock()
    {
        if (_windowsKeyLockBusy || _windowsKeyLockRefreshInFlight) return;
        _windowsKeyLockRefreshInFlight = true;
        _ = RefreshWindowsKeyLockAsync();
    }

    private async Task RefreshWindowsKeyLockAsync()
    {
        try
        {
            var state = await Task.Run(() => AcerWmiManager.GetWindowsKeyLock());
            if (state is { } reported) ApplyWindowsKeyLockState(reported);
        }
        catch (Exception ex)
        {
            Logger.Warn("Windows key lock: could not read the setting.", ex);
        }
        finally
        {
            _windowsKeyLockRefreshInFlight = false;
        }
    }

    private void ApplyWindowsKeyLockState((bool Supported, bool Locked)? state)
    {
        _windowsKeyLockAvailable = state is { Supported: true };
        if (state is not { Supported: true } reported)
        {
            WindowsKeyLockCard.Visibility = Visibility.Collapsed;
            return;
        }

        SetWindowsKeyLockToggle(reported.Locked);
        WindowsKeyLockCard.Visibility = Visibility.Visible;
    }

    private void SetWindowsKeyLockToggle(bool locked)
    {
        var wasLoading = _windowsKeyLockLoading;
        _windowsKeyLockLoading = true;
        try
        {
            TogWindowsKeyLock.IsChecked = locked;
        }
        finally
        {
            _windowsKeyLockLoading = wasLoading;
        }
    }

    private async void WindowsKeyLock_Toggled(object sender, RoutedEventArgs e)
    {
        if (_windowsKeyLockLoading || _windowsKeyLockBusy || !_windowsKeyLockAvailable) return;

        var wanted = TogWindowsKeyLock.IsChecked == true;
        _windowsKeyLockBusy = true;

        try
        {
            if (!AcerWmiManager.SetWindowsKeyLock(wanted))
            {
                Logger.Warn("Windows key lock: the firmware refused the change.");
                SetWindowsKeyLockToggle(!wanted);
                return;
            }

            var readAny = false;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                await Task.Delay(120);
                var applied = AcerWmiManager.GetWindowsKeyLock();
                if (applied is { Supported: true, Locked: var locked } && locked == wanted) return;
                if (applied is null) continue;

                readAny = true;
                if (attempt == 2)
                {
                    Logger.Warn($"Windows key lock: wrote {wanted}, firmware reports supported={applied.Value.Supported}, locked={applied.Value.Locked}.");
                    _windowsKeyLockAvailable = false;
                    SetWindowsKeyLockToggle(false);
                    WindowsKeyLockCard.Visibility = Visibility.Collapsed;
                }
            }

            if (!readAny)
                Logger.Warn("Windows key lock: could not read the setting back.");
        }
        catch (Exception ex)
        {
            Logger.Warn("Windows key lock: could not apply the change.", ex);
            SetWindowsKeyLockToggle(!wanted);
        }
        finally
        {
            _windowsKeyLockBusy = false;
        }
    }
}
