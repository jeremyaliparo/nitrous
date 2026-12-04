using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Nitrous.Diagnostics;
using Nitrous.Enums;
using Nitrous.Helpers;
using Nitrous.Managers;
using Nitrous.Ui.Theme;

using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using Brushes = System.Windows.Media.Brushes;
using Size = System.Windows.Size;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using ComboBox = System.Windows.Controls.ComboBox;
using CheckBox = System.Windows.Controls.CheckBox;
using MessageBox = System.Windows.MessageBox;

namespace Nitrous.Ui.Desktop;

/// <summary>
/// The desktop dashboard: the blueprint's 1280 x 820 shell. Opt-in from the tray; the compact card
/// is still the default and is untouched by this window.
///
/// It owns its own <see cref="DashboardViewModel"/> and its own timer, so it can be open while the
/// compact dashboard is closed and vice versa. The Display and TrueHarmony cards share their logic
/// with the compact window through <see cref="DisplaySection"/> and <see cref="SoundSection"/>.
/// </summary>
public partial class DesktopDashboard : Window
{
    private readonly DisplaySection _display;
    private readonly SoundSection _sound;
    private readonly CpuPowerLimitsSection _cpuLimits;
    private readonly DispatcherTimer _tick;

    private int _page;
    private bool _keyboardAvailable;
    private bool _keepAwakeLoading;
    private bool _overdriveLoading = true;
    private bool _overdriveBusy;
    private bool _overdriveAvailable;
    private bool _coolBoostAvailable;
    private bool? _coolBoostOn;

    private int _hoverSampleIndex = -1;

    public DesktopDashboard()
    {
        InitializeComponent();

        // A translucent window has to be layered, and a layered window is rendered in software -
        // which is what made the cards crawl while scrolling. So the window is only layered when
        // the user has actually asked for opacity; AllowsTransparency is fixed at creation, hence
        // "takes effect when the dashboard reopens" on the slider.
        _opacity = Math.Clamp(SettingsProfile.Get("WindowOpacity", 100), 90, 100);
        AllowsTransparency = _opacity < 100;

        // A model with no lighting controller gets no LIGHT tab, exactly as on the compact card:
        // a page that can only say it cannot do anything invites a click that never works.
        _keyboardAvailable = KeyboardLighting.IsAvailable();
        if (!_keyboardAvailable) NavKeyboardBtn.Visibility = Visibility.Collapsed;

        // The toast/tray lists never change while the app runs; only their selection does.
        BuildOverlayChoices();

        DataContext = new DashboardViewModel();

        _display = new DisplaySection(DisplaySelectBox, RefreshModeBox, DisplaySelectRow, DisplayCurrentText);
        _sound = new SoundSection(SoundPresetBox, SoundCurrentText, SoundOutputHint,
            shown => SoundCardHost.Visibility = shown ? Visibility.Visible : Visibility.Collapsed);
        _cpuLimits = new CpuPowerLimitsSection(Dispatcher, new CpuPowerLimitsSection.Controls(
            CpuPowerLimitsCard,
            CpuPowerCapSlider,
            CpuPowerCapBurstSlider,
            CpuPowerCapValueText,
            CpuPowerCapBurstValueText,
            CpuPowerCapFloorText,
            CpuPowerCapBurstFloorText,
            CpuPowerCapCeilingText,
            CpuPowerCapBurstCeilingText,
            CpuPowerLimitsText,
            CpuPowerCapStatus,
            CpuPowerLimitsCaption,
            CpuPowerCapApplyButton,
            CpuPowerCapResetButton), showWhenUnsupported: true);

        // Once a second is enough for every readout on these pages: the sample behind them only
        // changes every two seconds, and the tick itself costs CPU and a repaint.
        _tick = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(1000)
        };
        _tick.Tick += (_, _) =>
        {
            RefreshProfileState();
            UpdateStatusBar();
            RefreshDashStatus();

            // Keyed on mode and power source, so this only re-reads when one of them changes.
            if (Vm is { } profileVm) _cpuLimits.Refresh(profileVm.ActivePowerProfile);

            // The guard can be moved by any other program, so the card follows it while it is open.
            if (_page == 3 && SetupSoundTab.IsChecked == true) RefreshMicrophones();
            if (_page == 3 && SetupPowerTab.IsChecked == true) UpdateAppProfileActiveText();
        };

        // Everything that costs CPU starts once the first frame is on screen: the tick, the
        // firmware polling and the background scans. That is the difference between a startup
        // spike and a startup.
        ContentRendered += (_, _) =>
        {
            Vm?.Start();
            if (!_tick.IsEnabled) _tick.Start();
        };

        Loaded += OnLoaded;
        Closed += OnClosed;

        SystemEvents.PowerModeChanged += OnPowerChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
    }

    private DashboardViewModel? Vm => DataContext as DashboardViewModel;

    /// <summary>Switches page for <see cref="UiCapture"/>; the only caller outside the rail.</summary>
    internal void ShowPageForCapture(string page)
    {
        var key = page.ToLowerInvariant();

        // "desktop-dash-nolight" renders the rail a model without a lighting controller gets.
        if (key.Contains("nolight"))
        {
            _keyboardAvailable = false;
            NavKeyboardBtn.Visibility = Visibility.Collapsed;
            ShowPage(0);
            return;
        }

        // "desktop-dash-windowed" restores the window so the windowed chrome can be checked.
        if (key.Contains("windowed")) WindowState = WindowState.Normal;

        ShowPage(key.Contains("silicon") ? 1 : key.Contains("light") ? 2 : key.Contains("setup") ? 3 : 0);

        // "desktop-light-area" opens the Area preset, which is otherwise a click away.
        if (key.Contains("area")) LightAreaTab.IsChecked = true;
        if (key.Contains("logo")) AreaLogoTab.IsChecked = true;

        // "desktop-light-sync" enables screen sync so its state can be checked without a pointer.
        if (key.Contains("sync")) TogScreenSync.IsChecked = true;

        // "desktop-setup-keys" and friends open that SETUP category.
        if (key.Contains("setup") || key.Contains("theme") || key.Contains("sound"))
        {
            if (key.Contains("theme")) SetupThemeTab.IsChecked = true;
            else if (key.Contains("sound")) SetupSoundTab.IsChecked = true;
            else if (key.Contains("keys")) SetupKeysTab.IsChecked = true;
            else if (key.Contains("system")) SetupSystemTab.IsChecked = true;
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var startup = System.Diagnostics.Stopwatch.StartNew();
        // This window is the desktop mode, so the tray opens it again next time.
        DashboardModes.Set(true);

        TitleVersionText.Text = UpdateManager.CurrentVersion;

        // Testers' scrolling reports hinge on this: tier 2 is hardware, 0 is the software rasteriser.
        Logger.Info($"Render: tier {System.Windows.Media.RenderCapability.Tier >> 16}, layered {AllowsTransparency}, opacity {_opacity}%.");
        InitializeStickyKeys();
        ApplyDesktopScale(SettingsProfile.Get("UiScale", 100));
        ApplyScrollbarMode(SettingsProfile.Get("ShowScrollbars", 1) == 1);
        ApplyDashCardVisibility();

        _keepAwakeLoading = true;
        BtnKeepAwake.IsChecked = SettingsManager.Get("KeepAwake", 0) == 1;
        _keepAwakeLoading = false;

        // The pin is per mode: the compact card keeps its own IsPinned, so pinning this window does
        // not pin the card (and vice versa).
        Topmost = SettingsManager.Get("DesktopIsPinned", false);
        RestoreWindow();

        // The desktop dashboard opens full screen unless the user left it restored, in which case
        // the saved size is used and the title bar is draggable again. This cannot move to the
        // constructor: WPF refuses Show() with ShowActivated false and Maximized set, which is
        // exactly what the capture path needs.
        WindowState = SettingsManager.Get("DesktopMaximized", 1) == 1
            ? WindowState.Maximized
            : WindowState.Normal;

        StateChanged += (_, _) => { UpdateChrome(); OnWindowStateChanged(); };
        UpdateChrome();
        ApplyWindowOpacity(Math.Clamp(SettingsProfile.Get("WindowOpacity", 100), 90, 100));

        // The Theme page may never be opened, and an unset slider coerces to its 90 minimum: put
        // the saved value on it now so a close cannot write 90 over the user's 100.
        if (ThemeOpacitySlider is not null)
        {
            ThemeOpacitySlider.Value = _opacity;
            ThemeOpacityText.Text = $"{_opacity}%";
        }

        _display.Sync();
        SyncOverdrive();
        _sound.Initialize();
        RefreshCoolBoost();

        ShowPage(0);
        RefreshProfileState();
        RefreshCpuPowerCapText();
        UpdateStatusBar();

        // The health line is a battery-class read, so it is loaded once, off the UI thread.
        if (Vm is { } vm) _ = vm.LoadBatteryHealthAsync();

        // The model name is a P/Invoke and a WMI query; keep it off the UI thread.
        _ = Task.Run(() =>
        {
            var model = SystemInfoManager.GetSystemModel();
            var title = string.IsNullOrWhiteSpace(model) ||
                        model.Equals("Unknown System", StringComparison.OrdinalIgnoreCase)
                ? model
                : $"The {model}";

            Dispatcher.InvokeAsync(() => SystemModelText.Text = title);
        });

        if (Vm is { GpuAwake: true, GpuThermalTargetNow: 0 })
            RefreshGpuThermal();

    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _tick.Stop();
        SystemEvents.PowerModeChanged -= OnPowerChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;

        // The restored bounds, not the maximised ones: a maximised window's size is the screen's,
        // and saving it would make the next restore open at screen size. RestoreBounds is empty
        // while a window has never been restored, so a missing value falls back to the design size.
        var bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, Width, Height)
            : RestoreBounds;

        var width = double.IsNaN(bounds.Width) || bounds.Width < 100 ? 1280 : bounds.Width;
        var height = double.IsNaN(bounds.Height) || bounds.Height < 100 ? 820 : bounds.Height;

        // _opacity is the source of truth; reading the slider here wrote its unset 90 minimum on
        // anyone who never opened the Theme page.
        SettingsProfile.Save("WindowOpacity", _opacity);
        SettingsManager.Save("DesktopMaximized", WindowState == WindowState.Maximized ? 1 : 0);
        SettingsManager.Save("DesktopWidth", (int)Math.Round(width));
        SettingsManager.Save("DesktopHeight", (int)Math.Round(height));

        if (!double.IsNaN(bounds.Left) && !double.IsNaN(bounds.Top) && bounds.Left > -10000 && bounds.Top > -10000)
        {
            SettingsManager.Save("DesktopLeft", (int)Math.Round(bounds.Left));
            SettingsManager.Save("DesktopTop", (int)Math.Round(bounds.Top));
        }

        (DataContext as DashboardViewModel)?.Dispose();
    }

    // --- window ------------------------------------------------------------------------------

    private void MinimizeBtn_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void MaximizeBtn_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>
    /// Full-screen while maximised: the title bar is not a caption, so the window cannot be dragged
    /// away from where it belongs. Restored, it becomes an ordinary window again, with a draggable
    /// title bar, and the maximise button offers "restore" while maximised.
    /// </summary>
    private void UpdateChrome()
    {
        var maximized = WindowState == WindowState.Maximized;

        if (System.Windows.Shell.WindowChrome.GetWindowChrome(this) is { } chrome)
            chrome.CaptionHeight = maximized ? 0 : 46;

        if (BtnMaximize is not null)
            BtnMaximize.ToolTip = maximized ? "Restore" : "Maximise";

        // Changing the window state can reset the extended style the opacity rides on.
        ApplyWindowOpacity(_opacity);
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>This window's own pin, so the card and the desktop can be pinned apart.</summary>
    private void Pin_Toggled(object sender, RoutedEventArgs e) =>
        SettingsManager.Save("DesktopIsPinned", Topmost ? 1 : 0);

    private void DashboardMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_themeLoading) return;

        var desktop = DashDesktopTab.IsChecked == true;
        if (desktop == DashboardModes.IsDesktop) return;

        DashboardModes.Set(desktop);
        DashboardModes.Open(desktop);

        // The other window is a separate process; this one hands over and leaves.
        Close();
    }
    private void TrayButton_Click(object sender, RoutedEventArgs e) => Close();

    private void RestoreWindow()
    {
        var work = SystemParameters.WorkArea;

        Width = Math.Clamp(SettingsManager.Get("DesktopWidth", 1280), MinWidth, Math.Max(MinWidth, work.Width));
        Height = Math.Clamp(SettingsManager.Get("DesktopHeight", 820), MinHeight, Math.Max(MinHeight, work.Height - 16));

        var left = SettingsManager.Get("DesktopLeft", int.MinValue);
        var top = SettingsManager.Get("DesktopTop", int.MinValue);

        if (left == int.MinValue || top == int.MinValue)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        // A point that no longer falls on a screen (a disconnected monitor) gets centred instead.
        var onScreen = left >= work.Left - Width + 80 && left <= work.Right - 80 &&
                       top >= work.Top && top <= work.Bottom - 40;

        if (!onScreen)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = left;
        Top = top;
    }

    private void Window_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        var live = IsVisible && WindowState != WindowState.Minimized;
        Vm?.SetTelemetryEnabled(live);
        ScopeGpuTelemetry();
        UpdateStatusBar();
    }

    /// <summary>
    /// Minimising does not raise IsVisibleChanged, so the dashboard used to keep polling the
    /// firmware and repainting at 2 Hz while it sat in the taskbar. Nothing is visible to update,
    /// so both stop until it comes back.
    /// </summary>
    private void OnWindowStateChanged()
    {
        if (WindowState == WindowState.Minimized)
        {
            _tick.Stop();
            Vm?.SetTelemetryEnabled(false);
            return;
        }

        if (!_tick.IsEnabled) _tick.Start();
        Vm?.SetTelemetryEnabled(IsVisible);
        UpdateStatusBar();
    }

    private void Window_Activated(object sender, EventArgs e)
    {
        // The DTS preset follows the audio jack, so it is re-read whenever the window comes back.
        _sound.Refresh();
        RefreshProfileState();
        UpdateStatusBar();
    }

    private void OnPowerChanged(object? sender, PowerModeChangedEventArgs e) =>
        Dispatcher.InvokeAsync(RefreshProfileState);

    private void OnDisplayChanged(object? sender, EventArgs e) =>
        Dispatcher.InvokeAsync(() =>
        {
            _display.Sync();
            SyncOverdrive();
        });

    // --- navigation --------------------------------------------------------------------------

    private void NavDashBtn_Click(object sender, RoutedEventArgs e) => ShowPage(0);
    private void NavGpuBtn_Click(object sender, RoutedEventArgs e) => ShowPage(1);
    private void NavKeyboardBtn_Click(object sender, RoutedEventArgs e) => ShowPage(2);
    private void NavSetBtn_Click(object sender, RoutedEventArgs e) => ShowPage(3);

    private void GotoSilicon_Click(object sender, RoutedEventArgs e) => ShowPage(1);

    /// <summary>The SILICON anchor chips scroll the page to the column they name.</summary>
    private void GotoBattery_Click(object sender, RoutedEventArgs e) => ShowPage(3);

    private void ShowPage(int index)
    {
        // LIGHT does not exist on a model without a lighting controller.
        if (index == 2 && !_keyboardAvailable) index = 0;

        _page = index;

        var pages = new UIElement[] { DashPage, SiliconPage, LightPage, SetupPage };
        for (var i = 0; i < pages.Length; i++)
            pages[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;

        ApplyNavColours();
        ScopeGpuTelemetry();

        // Leaving LIGHT is just stopping a timer; everything that reads or builds waits until the
        // new page has painted, so a slow firmware or NVML read can never hold up the click.
        if (index != 2) OnLightHidden();

        var target = index;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
        {
            if (target != _page) return;

            if (target == 1) OnSiliconShown();
            if (target == 2) OnLightShown();
            if (target == 3) ShowSetupCategory();

            if (target != 0) return;

            RefreshDashStatus();
            RefreshCpuPowerCapText();

            // Reading the thermal target can wake a sleeping dGPU, so it is only asked for when the
            // card can show a real number.
            if (Vm is { GpuAwake: true, GpuThermalTargetNow: 0 })
                RefreshGpuThermal();
        }));
    }

    private void ApplyNavColours()
    {
        var icons = new[] { NavDashIcon, NavGpuIcon, NavKeyboardIcon, NavSetIcon };
        var labels = new[] { NavDashText, NavGpuText, NavKeyboardText, NavSetText };
        var buttons = new[] { NavDashBtn, NavGpuBtn, NavKeyboardBtn, NavSetBtn };
        var bars = new[] { NavDashBar, NavGpuBar, NavKeyboardBar, NavSetBar };

        var activeBrush = (Brush)FindResource("AccentBrush");
        var inactiveBrush = (Brush)FindResource("TextMutedBrush");

        for (var i = 0; i < icons.Length; i++)
        {
            var active = i == _page;
            var brush = active ? activeBrush : inactiveBrush;

            icons[i].Fill = brush;
            labels[i].Foreground = brush;

            // Tag, not Background/BorderBrush: the style's hover trigger has to be able to win.
            buttons[i].Tag = active ? "active" : null;
            bars[i].Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void ScopeGpuTelemetry()
    {
        var live = IsVisible && WindowState != WindowState.Minimized;
        Vm?.SetGpuTelemetryActive(live && _page is 0 or 1);
    }

    // --- status bar and dashboard rows -------------------------------------------------------

    private void UpdateStatusBar()
    {
        if (StatusLed is null) return;

        var live = IsVisible && WindowState != WindowState.Minimized;
        StatusLed.Fill = (Brush)FindResource(live ? "SuccessBrush" : "TextDimBrush");
        StatusLedText.Text = live ? "LIVE" : "PAUSED";

        var vm = Vm;
        var nvml = live && _page is 0 or 1 && vm is { DeepGpuTelemetry: true };
        StatusNvmlText.Text = nvml ? "NVML active" : "NVML idle";

        if (vm is null) return;

        StatusSampleText.Text = vm.LastSampleAt == default
            ? "last sample --"
            : $"last sample {(DateTime.Now - vm.LastSampleAt).TotalSeconds:0.0} s";

        StatusGpuText.Text = vm.GpuAsleep ? "dGPU D3" : "dGPU awake";
        StatusProfileText.Text = vm.ActivePowerProfile.ToString();
    }

    /// <summary>
    /// The power pill, the mode and fan tiles, and the read-only rows. Runs twice a second so a
    /// change made by the tray or a hotkey shows up here without reopening the window.
    /// </summary>
    /// <summary>Parsed once: this ran twice a second inside the update tick.</summary>
    private static readonly Geometry AcPillIcon = Geometry.Parse(
        "M16,7V3H14V7H10V3H8V7C8,10 9.79,11.4 11,11.83V16H13V11.83C14.21,11.4 16,10 16,7M10,18H14V22H10V18Z");

    private static readonly Geometry BatteryPillIcon = Geometry.Parse(
        "M16.67,4H15V2H9V4H7.33A1.33,1.33 0 0,0 6,5.33V20.67C6,21.4 6.6,22 7.33,22H16.67A1.33,1.33 0 0,0 18,20.67V5.33C18,4.6 17.4,4 16.67,4Z");

    private bool? _pillOnline;

    private void RefreshProfileState()
    {
        if (DashPowerPillBorder is null || Vm is not { } vm) return;

        var online = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus ==
                     System.Windows.Forms.PowerLineStatus.Online;

        // Only the four figures below change between ticks; the pill is rebuilt on a change only,
        // and again after a theme change (which swaps the brushes it holds).
        if (_pillOnline != online)
        {
            _pillOnline = online;

            var powerColor = (Brush)FindResource(online ? "DangerBrush" : "SuccessBrush");
            DashPowerPillBorder.BorderBrush = powerColor;
            // The wash is the pill's own background, not an inner rectangle: with the padding
            // outside the child, an inner rectangle leaves the ends of the chip unfilled.
            DashPowerPillBorder.Background = (Brush)FindResource(online ? "DangerSoftBrush" : "SuccessSoftBrush");
            DashPowerPillIcon.Fill = powerColor;
            DashPowerPillText.Foreground = powerColor;
            DashPowerPillText.Text = online ? "AC POWER" : "BATTERY";
            DashPowerPillIcon.Data = online ? AcPillIcon : BatteryPillIcon;
        }

        var mode = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);
        BtnPowerQuiet.IsChecked = mode == PowerProfile.Quiet;
        BtnPowerBal.IsChecked = mode == PowerProfile.Balanced;
        BtnPowerPerf.IsChecked = mode == PowerProfile.Performance;
        BtnPowerTurbo.IsChecked = mode == PowerProfile.Turbo;
        vm.ActivePowerProfile = mode;

        var fan = Enum.TryParse(SettingsManager.Get("LastFanMode", "Auto"), out FanProfile parsed)
            ? parsed
            : FanProfile.Auto;

        BtnFanAuto.IsChecked = fan == FanProfile.Auto;
        BtnFanMax.IsChecked = fan == FanProfile.Max;
        BtnFanCustom.IsChecked = fan == FanProfile.Medium;
        vm.IsCustomFanEnabled = fan == FanProfile.Medium;
        vm.WhisperModeActive = SettingsManager.Get("WhisperActive", 0) == 1;
    }

    /// <summary>Fills the DASH page's read-only rows from values Nitrous already holds.</summary>
    private void RefreshDashStatus()
    {
        if (DashFanModeTag is null || Vm is not { } vm) return;

        var fan = Enum.TryParse(SettingsManager.Get("LastFanMode", "Auto"), out FanProfile parsed)
            ? parsed
            : FanProfile.Auto;

        var custom = fan == FanProfile.Medium;
        DashFanModeTag.Text = custom ? "CUSTOM" : fan.ToString().ToUpperInvariant();
        DashCpuFanDuty.Text = custom ? $"{vm.CpuFanSpeed}%" : DashFanModeTag.Text;
        DashGpuFanDuty.Text = custom ? $"{vm.GpuFanSpeed}%" : DashFanModeTag.Text;

        DashCoolBoostText.Text = _coolBoostAvailable
            ? (_coolBoostOn == true ? "On" : "Off")
            : "Not on this model";

        // The ramp and the curve are Custom-mode settings; in Auto or Max they are not in use, so
        // the card shows a dash rather than a value that reads as applied.
        DashRampText.Text = custom ? vm.FanRampDown : "\u2014";
        DashCurveText.Text = custom ? (vm.IsCurveModeEnabled ? "On" : "Off") : "\u2014";
        RampRow.Opacity = custom ? 1.0 : 0.5;
        CurveRow.Opacity = custom ? 1.0 : 0.5;

        DashChargeLimitText.Text = vm.ChargeLimit ? "80%" : "Off";
        if (SetupChargeLimitValue is not null) SetupChargeLimitValue.Text = DashChargeLimitText.Text;
        DashAutoChargeText.Text = DashChargeLimitText.Text;
        DashAutoSwitchText.Text = vm.AutoSwitch ? "On" : "Off";

        var rule = SettingsManager.Get(AppProfileStore.ActiveKey, "");
        DashAppRuleText.Text = string.IsNullOrWhiteSpace(rule) ? "No rule active" : rule;

        DashGpuThermalText.Text = vm.GpuThermalTargetNow > 0
            ? $"{TemperatureDisplay.Convert(vm.GpuThermalTargetNow)} {TemperatureDisplay.Unit}"
            : "Not set";

        DashGpuClockCapText.Text = vm.GpuClockCapNow > 0 ? $"{vm.GpuClockCapNow} MHz" : "No cap";
    }

    private void RefreshCoolBoost()
    {
        _coolBoostAvailable = AcerWmiManager.CoolBoostSupported;

        // One WMI read, kept: the row is text, so it must not query the firmware twice a second.
        _coolBoostOn = _coolBoostAvailable ? AcerWmiManager.GetCoolBoost() : null;

        if (_coolBoostAvailable && _coolBoostOn is null)
        {
            _coolBoostAvailable = false;
            _coolBoostOn = null;
        }

        TogCoolBoost.IsChecked = _coolBoostOn == true;
        CoolBoostCard.Visibility = _coolBoostAvailable && BtnFanMax.IsChecked != true
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void RefreshCpuPowerCapText()
    {
        if (DashCpuPowerText is null) return;

        try
        {
            var limits = CpuPowerCap.Applied();
            DashCpuPowerText.Text = limits is { } applied
                ? $"{applied.Pl1} / {applied.Pl2} W"
                : "Not managed";
        }
        catch (Exception ex)
        {
            DashCpuPowerText.Text = "--";
            Logger.Warn("Desktop DASH: could not read the applied CPU power limits.", ex);
        }
    }

    private void RefreshGpuThermal()
    {
        _ = Task.Run(() =>
        {
            var current = GpuThermalTarget.Read()?.Current ?? 0;
            try
            {
                Dispatcher.InvokeAsync(() =>
                {
                    if (Vm is { } vm) vm.GpuThermalTargetNow = current;
                });
            }
            catch (InvalidOperationException)
            {
                // The window closed between the read and the callback.
            }
        });
    }

    // --- title bar ----------------------------------------------------------------------------

    private void KeepAwake_Toggled(object sender, RoutedEventArgs e)
    {
        if (_keepAwakeLoading) return;

        var on = BtnKeepAwake.IsChecked == true;
        SettingsManager.Save("KeepAwake", on ? 1 : 0);
        KeepAwake.Apply(on);
    }

    // --- display ------------------------------------------------------------------------------

    private void DisplaySelect_Changed(object sender, SelectionChangedEventArgs e) =>
        _display.OnDisplayChanged();

    private void RefreshMode_Changed(object sender, SelectionChangedEventArgs e) =>
        _display.OnRateChanged();

    /// <summary>
    /// Reads the panel's overdrive support from the firmware. A panel with no overdrive, or one
    /// whose write was refused before, keeps the row hidden instead of showing a control that
    /// cannot do anything.
    /// </summary>
    private void SyncOverdrive()
    {
        var state = AcerWmiManager.GetLcdOverdrive();

        if (state is { Supported: true, On: true })
            SettingsManager.Save("LcdOverdriveRefused", 0);

        _overdriveAvailable = state is { Supported: true } &&
                              SettingsManager.Get("LcdOverdriveRefused", 0) != 1;

        _overdriveLoading = true;
        try
        {
            if (state is { Supported: true, On: var on })
                TogLcdOverdrive.IsChecked = on;

            LcdOverdriveRow.Visibility = _overdriveAvailable ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _overdriveLoading = false;
        }
    }

    private async void LcdOverdrive_Toggled(object sender, RoutedEventArgs e)
    {
        if (_overdriveLoading || _overdriveBusy || !_overdriveAvailable) return;

        var wanted = TogLcdOverdrive.IsChecked == true;
        _overdriveBusy = true;

        try
        {
            if (!AcerWmiManager.SetLcdOverdrive(wanted))
            {
                Logger.Warn("LCD overdrive: the firmware refused the change.");
                SetOverdriveToggle(!wanted);
                return;
            }

            // The firmware can lag a write; one early read would look like a refusal.
            for (var attempt = 0; attempt < 3; attempt++)
            {
                await Task.Delay(120);
                var applied = AcerWmiManager.GetLcdOverdrive();

                if (applied is { Supported: true, On: var on } && on == wanted)
                    return;

                if (applied is null)
                    continue;

                if (attempt == 2)
                {
                    Logger.Warn($"LCD overdrive: wrote {wanted}, firmware reports " +
                                $"supported={applied.Value.Supported}, on={applied.Value.On}.");
                    SettingsManager.Save("LcdOverdriveRefused", 1);
                    _overdriveAvailable = false;
                    SetOverdriveToggle(false);
                    LcdOverdriveRow.Visibility = Visibility.Collapsed;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("LCD overdrive: could not apply the change.", ex);
            SetOverdriveToggle(!wanted);
        }
        finally
        {
            _overdriveBusy = false;
        }
    }

    private void SetOverdriveToggle(bool on)
    {
        _overdriveLoading = true;
        try
        {
            TogLcdOverdrive.IsChecked = on;
        }
        finally
        {
            _overdriveLoading = false;
        }
    }

    // --- sound --------------------------------------------------------------------------------

    private void SoundPreset_Changed(object sender, SelectionChangedEventArgs e) =>
        _sound.OnPresetChanged();

    private void CoolBoost_Toggled(object sender, RoutedEventArgs e)
    {
        if (CoolBoostCard.Visibility != Visibility.Visible) return;

        var on = TogCoolBoost.IsChecked == true;
        if (AcerWmiManager.SetCoolBoost(on))
        {
            _coolBoostOn = on;
        }
        else
        {
            Logger.Warn($"CoolBoost: the firmware refused to turn it {(on ? "on" : "off")}.");
            RefreshCoolBoost();
        }

        // The card's row is the visible state, so it is re-read rather than assumed.
        RefreshDashStatus();
    }

    // --- fan ----------------------------------------------------------------------------------

    private void OpenCurveEditor_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;

        var curve = new FanCurveWindow(vm)
        {
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        curve.ShowDialog();
    }

    /// <summary>
    /// Reads the BIOS MUX state and, only on a machine whose mask can list Automatic, asks whether
    /// Advanced Optimus is driving the display. Neither read writes anything; the apply path below
    /// is the same one the compact page uses.
    /// </summary>
    private void RefreshGpuMux()
    {
        _ = Task.Run(async () =>
        {
            GpuMuxState? state = null;
            bool? dds = null;

            try
            {
                state = await GpuMux.ReadAsync();

                // Only a mask that lists Automatic can be an Advanced Optimus machine. A mask of
                // Hybrid + Discrete is a BIOS MUX by definition, so it is shown without loading
                // nvcpl.dll at all.
                if (state is { Supported: true, Automatic: true })
                    dds = NvidiaDds.IsSupported();
            }
            catch (Exception ex)
            {
                Logger.Warn("GPU MUX: the state could not be read.", ex);
            }

            try
            {
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (Vm is { } vm) vm.LoadGpuMux(state, dds == true);
                });
            }
            catch (InvalidOperationException)
            {
            }
        });
    }

    private async void GpuMuxApply_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || !vm.GpuMuxCanApply) return;

        var mode = vm.SelectedGpuMux;
        var answer = MessageBox.Show(
            $"Switch the GPU mode to {GpuMux.Name(mode)}?\n\n{GpuMux.Describe(mode)}\n\n" +
            "This is stored in the firmware and only takes effect after a restart. Save your work before restarting.",
            "Nitrous - GPU mode",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);

        if (answer != MessageBoxResult.Yes) return;

        vm.GpuMuxBusy = true;
        var result = await GpuMux.ApplyAsync(mode);
        vm.ShowGpuMuxResult(result);
    }

    private void GpuMuxRestart_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(
            "Restart now to apply the stored GPU mode?\n\nSave your work first.",
            "Nitrous - Restart",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);

        if (answer != MessageBoxResult.Yes) return;

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "shutdown", "/r /t 5 /c \"Nitrous: applying the GPU mode\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            });
        }
        catch (Exception ex)
        {
            Logger.Warn("GPU MUX: the restart could not be started.", ex);
        }
    }

    // --- GPU power chart ----------------------------------------------------------------------

    private void GpuPowerPlot_SizeChanged(object sender, SizeChangedEventArgs e) =>
        Vm?.SetGpuPowerChartSize(e.NewSize.Width, e.NewSize.Height);

    private void GpuPowerPlot_MouseMove(object sender, MouseEventArgs e)
    {
        if (Vm is not { } vm) return;

        var samples = vm.GpuPowerSamples;
        if (samples.Count == 0)
        {
            ClearGpuPowerHover();
            return;
        }

        var x = e.GetPosition(GpuPowerPlot).X;

        var nearest = samples[0];
        var best = double.MaxValue;
        foreach (var sample in samples)
        {
            var distance = Math.Abs(sample.X - x);
            if (distance >= best) continue;
            best = distance;
            nearest = sample;
        }

        var column = Math.Round(nearest.X) + 0.5;
        GpuPowerHoverLine.X1 = column;
        GpuPowerHoverLine.X2 = column;
        GpuPowerHoverLine.Visibility = Visibility.Visible;

        Canvas.SetLeft(GpuPowerHoverDot, nearest.X - 3);
        Canvas.SetTop(GpuPowerHoverDot, nearest.Y - 3);
        GpuPowerHoverDot.Visibility = Visibility.Visible;

        var seconds = Math.Max(0, (int)Math.Round((DateTime.Now - nearest.At).TotalSeconds));
        var when = seconds < 60 ? $"-{seconds} s" : $"-{seconds / 60}:{seconds % 60:00}";
        GpuPowerHoverText.Text = $"{when} \u00b7 {nearest.Watts:0.0} W";

        GpuPowerHoverChip.Visibility = Visibility.Visible;
        GpuPowerHoverChip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = GpuPowerHoverChip.DesiredSize;
        var width = GpuPowerPlot.ActualWidth > 0 ? GpuPowerPlot.ActualWidth : 620;
        var left = column < width / 2 ? width - size.Width - 2 : 2;

        Canvas.SetLeft(GpuPowerHoverChip, Math.Max(0, left));
        Canvas.SetTop(GpuPowerHoverChip, 0);
    }

    private void GpuPowerPlot_MouseLeave(object sender, MouseEventArgs e) => ClearGpuPowerHover();

    private void ClearGpuPowerHover()
    {
        GpuPowerHoverLine.Visibility = Visibility.Collapsed;
        GpuPowerHoverChip.Visibility = Visibility.Collapsed;
        GpuPowerHoverDot.Visibility = Visibility.Collapsed;
    }

    /// <summary>Fills the SILICON page's one-shot values: PawnIO state and the live chart size.</summary>
    private void OnSiliconShown()
    {
        // The service key outlives an uninstall, so "installed" proves nothing; the badge reports
        // what the driver actually answers, and on a non-Intel package it does not apply at all.
        PawnIoBadge.Visibility = PawnIo.HasIntelCpu ? Visibility.Visible : Visibility.Collapsed;

        var pawnIo = PawnIo.Answers;
        PawnIoTag.Text = pawnIo ? "PAWNIO READY" : "PAWNIO OFF";
        PawnIoTag.Foreground = (Brush)FindResource(pawnIo ? "SuccessBrush" : "WarnBrush");

        if (Vm is { } vm)
            vm.SetGpuPowerChartSize(GpuPowerPlot.ActualWidth, GpuPowerPlot.ActualHeight);

        LoadGpuLimits();
        RefreshGpuMux();

        _cpuLimits.Prepare(Vm?.ActivePowerProfile ?? PowerProfile.Performance);
        _cpuLimits.Refresh(Vm?.ActivePowerProfile ?? PowerProfile.Performance);
    }

    private void CpuPowerCapSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) =>
        _cpuLimits.OnSustainedChanged();

    private void CpuPowerCapBurstSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) =>
        _cpuLimits.OnBurstChanged();

    private async void CpuPowerCapApply_Click(object sender, RoutedEventArgs e) =>
        await _cpuLimits.ApplyAsync();

    private async void CpuPowerCapReset_Click(object sender, RoutedEventArgs e) =>
        await _cpuLimits.ResetAsync();

    /// <summary>
    /// Reads the GPU's thermal and clock ranges so the tuning sliders describe a real interval.
    /// This is the same read the compact GPU page does on entry; it runs off the UI thread because
    /// every value comes from the driver.
    /// </summary>
    private void LoadGpuLimits()
    {
        if (Vm is not { } vm) return;

        var mode = vm.ActivePowerProfile;

        _ = Task.Run(() =>
        {
            GpuThermalTarget.Limits? thermal;
            int savedThermal, savedCap;
            int? maximumMhz, currentCapMhz;

            try
            {
                thermal = GpuThermalTarget.Read();
                savedThermal = GpuThermalTarget.SavedFor(mode);
                maximumMhz = GpuClockLimit.MaximumMhz();
                currentCapMhz = GpuClockLimit.CurrentCapMhz();
                savedCap = GpuClockLimit.SavedFor(mode);
            }
            catch (Exception ex)
            {
                Logger.Warn("SILICON: the GPU limit state could not be read.", ex);
                return;
            }

            try
            {
                Dispatcher.InvokeAsync(() => ApplyGpuLimits(vm, thermal, savedThermal, maximumMhz, currentCapMhz, savedCap));
            }
            catch (InvalidOperationException)
            {
                // The window closed between the read and the callback.
            }
        });
    }

    private static void ApplyGpuLimits(
        DashboardViewModel vm,
        GpuThermalTarget.Limits? thermal,
        int savedThermal,
        int? maximumMhz,
        int? currentCapMhz,
        int savedCap)
    {
        if (thermal is { } policy)
        {
            vm.GpuThermalTargetNow = policy.Current;
            vm.GpuThermalMinimum = policy.Min;
            vm.GpuThermalMaximum = policy.Default;
            vm.GpuThermalLimit = savedThermal == 0
                ? policy.Default
                : Math.Clamp(savedThermal, policy.Min, policy.Default);
        }
        else
        {
            // Asleep or no policy: there is no range to describe, so the slider stays blank.
            vm.GpuThermalTargetNow = 0;
            vm.GpuThermalMinimum = 0;
            vm.GpuThermalMaximum = 0;
            vm.GpuThermalLimit = 0;
        }

        vm.GpuClockCapNow = currentCapMhz ?? 0;

        if (maximumMhz is { } ceiling && ceiling > GpuClockLimit.FloorMhz)
        {
            vm.GpuClockMinimum = GpuClockLimit.FloorMhz;
            vm.GpuClockMaximum = ceiling;
            vm.GpuClockCap = savedCap > 0 ? Math.Min(savedCap, ceiling) : ceiling;
        }
        else
        {
            vm.GpuClockMinimum = 0;
            vm.GpuClockMaximum = 0;
            vm.GpuClockCap = 0;
        }
    }

    // --- setup: system ------------------------------------------------------------------------

    private bool _isDiagnosticsExporting;
    private bool _isEcProbing;

    private void RefreshBootLogo()
    {
        var current = BootLogo.Read();
        BootLogoPreview.Source = current?.Data is { } data ? LoadLogoImage(data) : null;
        BootLogoRemoveButton.IsEnabled = current is not null;
        BootLogoStatus.Text = current is null
            ? "Acer's splash is showing. A change appears at the next power-on."
            : $"Custom picture in use ({current.Value.Name}); shown at the next power-on.";
    }

    private static System.Windows.Media.Imaging.BitmapImage? LoadLogoImage(byte[] data)
    {
        try
        {
            var image = new System.Windows.Media.Imaging.BitmapImage();
            image.BeginInit();
            image.StreamSource = new System.IO.MemoryStream(data);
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
            Title = "Choose a boot logo",
            Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif|All files|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;

        var path = dialog.FileName;
        BootLogoChooseButton.IsEnabled = false;
        BootLogoStatus.Text = "Writing the picture to the EFI partition...";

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

                    RefreshBootLogo();
                    BootLogoStatus.Text = "Written. Restart to see it at power-on.";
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
        BootLogoStatus.Text = "Removing the picture...";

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

                    RefreshBootLogo();
                    BootLogoStatus.Text = "Acer's logo is back. Restart to see it.";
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
        DiagnosticsStatus.Text = "Collecting diagnostics...";

        try
        {
            var progress = new Progress<string>(message => DiagnosticsStatus.Text = message);
            var result = Vm is { } vm
                ? await DiagnosticsCollector.ExportAsync(vm.GetGpuDiagnosticsAsync, progress)
                : await DiagnosticsCollector.ExportAsync(progress: progress);

            DiagnosticsStatus.Text = result.ErrorCount == 0
                ? "Diagnostics exported."
                : $"Diagnostics exported with {result.ErrorCount} section error(s); see errors.txt.";

            DiagnosticsCollector.OpenInExplorer(result.ZipPath);
        }
        catch (Exception ex)
        {
            Logger.Warn("Diagnostics: export failed.", ex);
            DiagnosticsStatus.Text = "Export failed. See the log for details.";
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
        DiagnosticsStatus.Text = "Reading Acer firmware interface...";

        try
        {
            var result = await EcProbe.RunAsync();

            DiagnosticsStatus.Text = result.ErrorCount == 0
                ? "EC probe written."
                : $"EC probe written with {result.ErrorCount} section error(s); see the report.";

            DiagnosticsCollector.OpenInExplorer(result.SummaryPath);
        }
        catch (Exception ex)
        {
            Logger.Warn("EC probe: failed.", ex);
            DiagnosticsStatus.Text = "EC probe failed. See the log for details.";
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
        _pillOnline = null;
        try
        {
            ThemeDarkTab.IsChecked = ThemeManager.Mode == AppTheme.Dark;
            ThemeLightTab.IsChecked = ThemeManager.Mode == AppTheme.Light;
            ThemeSystemTab.IsChecked = ThemeManager.Mode == AppTheme.System;

            DashDesktopTab.IsChecked = DashboardModes.IsDesktop;
            DashCompactTab.IsChecked = !DashboardModes.IsDesktop;

            LoadOverlayOptions();

            var presets = ThemeManager.IsLight ? LightPresets : DarkPresets;
            ThemePresetBox.ItemsSource = presets.Select(p => p.Name).ToList();

            // The one that matches what is applied, or nothing for a hand-picked combination.
            ThemePresetBox.SelectedIndex = Array.FindIndex(presets, p =>
                string.Equals(p.Accent, ThemeManager.Choice, StringComparison.OrdinalIgnoreCase) &&
                p.Surface == ThemeManager.Surface &&
                p.Card == ThemeManager.Card);

            BuildAccentSwatches();

            ThemeSurfaceBox.ItemsSource = ThemeManager.Surfaces.Select(s => s.Name).ToList();
            ThemeSurfaceBox.SelectedIndex = Math.Max(0,
                Array.FindIndex(ThemeManager.Surfaces, s => s.Surface == ThemeManager.Surface));

            ThemeCardBox.ItemsSource = ThemeManager.Cards.Select(c => c.Name).ToList();
            ThemeCardBox.SelectedIndex = Math.Max(0,
                Array.FindIndex(ThemeManager.Cards, c => c.Card == ThemeManager.Card));

            ThemeFontBox.ItemsSource = ThemeManager.FontFamilies.Select(f => f.Name).ToList();
            ThemeFontBox.SelectedIndex = Math.Max(0,
                Array.FindIndex(ThemeManager.FontFamilies, f => f.Family == ThemeManager.FontChoice));

            ThemeCornersBox.SelectedIndex = (int)CornerStyles.Current;
            ThemeUnitBox.SelectedIndex = TemperatureDisplay.UseFahrenheit ? 1 : 0;
            TogThemeScrollbars.IsChecked = SettingsProfile.Get("ShowScrollbars", 1) == 1;

            var scale = SettingsProfile.Get("UiScale", 100);
            ThemeScaleBox.SelectedIndex = scale switch { 90 => 0, 110 => 2, 125 => 3, _ => 1 };

            var opacity = Math.Clamp(SettingsProfile.Get("WindowOpacity", 100), 90, 100);
            ThemeOpacitySlider.Value = opacity;
            ThemeOpacityText.Text = $"{opacity}%";
            UpdateOpacityHint();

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
                Margin = new Thickness(0, 0, 5, 0),
                Cursor = System.Windows.Input.Cursors.Hand,
                BorderThickness = new Thickness(selected ? 2 : 1),
                BorderBrush = selected
                    ? (Brush)FindResource("TextPrimaryBrush")
                    : (Brush)FindResource("Line2Brush"),
                Background = choice == ThemeManager.Auto
                    ? (Brush)FindResource("WellBrush")
                    : new SolidColorBrush((Color)ColorConverter.ConvertFromString(choice)),
                ToolTip = label
            };

            swatch.MouseLeftButtonUp += (_, _) =>
            {
                ThemeManager.Set(Application.Current, choice);
                BuildAccentSwatches();
            };

            AccentSwatches.Children.Add(swatch);
        }

        // A fixed spectrum rather than the current choice: this swatch opens a picker.
        var custom = new Border
        {
            Width = 26,
            Height = 22,
            Margin = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand,
            BorderThickness = new Thickness(1),
            BorderBrush = (Brush)FindResource("Line2Brush"),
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
            ToolTip = "Pick any colour"
        };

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
                BuildAccentSwatches();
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
        OsdDesignBox.ItemsSource = UiPreferences.OsdDesigns;
        OsdPositionBox.ItemsSource = UiPreferences.OsdPositions;
        OsdDurationBox.ItemsSource = UiPreferences.OsdDurations
            .Select(seconds => seconds == 1 ? "1 second" : $"{seconds} seconds").ToList();
        OsdSizeBox.ItemsSource = UiPreferences.OsdSizes.Select(percent => $"{percent}%").ToList();
        TrayIconBox.ItemsSource = UiPreferences.TrayIconLabels;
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

        BuildOsdColourSwatches();
    }

    private void OsdDesign_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || OsdDesignBox.SelectedIndex < 0) return;

        var design = (UiPreferences.ToastDesign)Math.Clamp(
            OsdDesignBox.SelectedIndex, 0, UiPreferences.OsdDesigns.Length - 1);
        SettingsManager.Save("OsdDesign", design.ToString());
    }

    private void OsdPosition_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || OsdPositionBox.SelectedIndex < 0) return;

        SettingsManager.Save("OsdPosition",
            UiPreferences.OsdPositions[Math.Min(OsdPositionBox.SelectedIndex, UiPreferences.OsdPositions.Length - 1)]);
    }

    private void OsdDuration_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || OsdDurationBox.SelectedIndex < 0) return;

        SettingsManager.Save("OsdDuration",
            UiPreferences.OsdDurations[Math.Min(OsdDurationBox.SelectedIndex, UiPreferences.OsdDurations.Length - 1)]);
    }

    private void OsdSize_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || OsdSizeBox.SelectedIndex < 0) return;

        SettingsManager.Save("OsdSize",
            UiPreferences.OsdSizes[Math.Min(OsdSizeBox.SelectedIndex, UiPreferences.OsdSizes.Length - 1)]);
    }

    private void TrayIcon_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || TrayIconBox.SelectedIndex < 0) return;

        SettingsManager.Save("TrayIconStyle",
            UiPreferences.TrayIconStyles[Math.Min(TrayIconBox.SelectedIndex, UiPreferences.TrayIconStyles.Length - 1)]);

        // The tray redraws its icon from this; no need to wait for its poll.
        AppearanceChangeSignal.Notify();
    }

    /// <summary>One swatch per mode, initialled so they read without labels.</summary>
    private void BuildOsdColourSwatches()
    {
        if (OsdColourRow is null) return;
        OsdColourRow.Children.Clear();

        foreach (var (profile, name, _) in ModeColors.Choices)
        {
            var colour = ModeColors.For(profile);
            var ink = ModeColors.InkFor(colour);

            var swatch = new Border
            {
                Width = 26,
                Height = 22,
                Margin = new Thickness(0, 0, 5, 0),
                Cursor = System.Windows.Input.Cursors.Hand,
                BorderThickness = new Thickness(1),
                BorderBrush = (Brush)FindResource("Line2Brush"),
                Background = new SolidColorBrush(Color.FromRgb(colour.R, colour.G, colour.B)),
                Child = new TextBlock
                {
                    Text = name[..1],
                    FontSize = 9,
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(Color.FromRgb(ink.R, ink.G, ink.B)),
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = System.Windows.VerticalAlignment.Center
                },
                ToolTip = $"{name}: the colour its toast and tray icon use"
            };

            var picked = profile;
            var label = name;
            swatch.MouseLeftButtonUp += (_, _) => PickOsdColour(picked, label);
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
            if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

            ModeColors.Save(profile, dialog.Color);
            BuildOsdColourSwatches();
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
        var preset = presets[Math.Min(ThemePresetBox.SelectedIndex, presets.Length - 1)];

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

        CornerStyles.Save((CornerStyle)Math.Clamp(ThemeCornersBox.SelectedIndex, 0, 2));

        // The palette carries ChamferCutSize, so it has to be rebuilt for the new corners to show.
        ThemeManager.Set(Application.Current, ThemeManager.Choice);
    }

    private void ThemeUnit_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || ThemeUnitBox.SelectedIndex < 0) return;

        SettingsManager.Save("TemperatureUnit", ThemeUnitBox.SelectedIndex == 1 ? 1 : 0);
    }

    private void ThemeScrollbars_Changed(object sender, RoutedEventArgs e)
    {
        if (_themeLoading) return;

        var show = TogThemeScrollbars.IsChecked == true;
        SettingsProfile.Save("ShowScrollbars", show ? 1 : 0);
        ApplyScrollbarMode(show);
    }

    /// <summary>
    /// Hidden only takes the bar away: the wheel, the keyboard and touch panning still scroll the
    /// page. The SETUP rail lives outside its scroller, so the categories keep their own.
    /// </summary>
    private void ApplyScrollbarMode(bool show)
    {
        var mode = show ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;

        DashPage.VerticalScrollBarVisibility = mode;
        SiliconPage.VerticalScrollBarVisibility = mode;
        LightPage.VerticalScrollBarVisibility = mode;
        SetupScroller.VerticalScrollBarVisibility = mode;
    }

    /// <summary>The UI scale multiplies the whole surface; the window layout is divided by it.</summary>
    private void ThemeScale_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_themeLoading || ThemeScaleBox.SelectedIndex < 0) return;

        var percent = ThemeScaleBox.SelectedIndex switch { 0 => 90, 2 => 110, 3 => 125, _ => 100 };
        SettingsProfile.Save("UiScale", percent);
        ApplyDesktopScale(percent);
    }

    /// <summary>
    /// The UI scale multiplies the whole surface; the window layout is divided by it. 100% is the
    /// density the desktop layout is drawn at, which is 1.25x the raw measure, so the numbers on
    /// the combo mean what they mean on the compact card.
    /// </summary>
    private const double DesktopScaleBase = 1.25;

    private void ApplyDesktopScale(int percent)
    {
        var scale = Math.Clamp(percent, 50, 200) / 100.0 * DesktopScaleBase;
        Root.LayoutTransform = new ScaleTransform(scale, scale);
    }

    private void ThemeOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_themeLoading) return;

        var percent = (int)Math.Round(e.NewValue);
        ThemeOpacityText.Text = $"{percent}%";

        // Written now so the next launch can decide whether to create a layered window.
        SettingsProfile.Save("WindowOpacity", percent);
        ApplyWindowOpacity(percent);
        UpdateOpacityHint();
    }

    /// <summary>A layered window cannot become opaque again, so the hint says when it applies.</summary>
    private void UpdateOpacityHint()
    {
        if (ThemeOpacityHint is null) return;

        ThemeOpacityHint.Visibility = AllowsTransparency ? Visibility.Collapsed : Visibility.Visible;
    }

    // --- window opacity ----------------------------------------------------------------------

    /// <summary>
    /// The window is layered (AllowsTransparency), which is the only way Windows will fade a
    /// top-level window: Window.Opacity is silently dropped without it.
    /// </summary>
    private void ApplyWindowOpacity(int percent)
    {
        _opacity = percent;

        // Window.Opacity is only honoured by a layered window, and this one is layered only when
        // the saved opacity asked for it at creation.
        if (!AllowsTransparency)
        {
            Opacity = 1.0;
            return;
        }

        // One visual update per frame: every slider tick re-composites the whole layered window.
        if (_opacityPending) return;
        _opacityPending = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, new Action(() =>
        {
            _opacityPending = false;
            Opacity = Math.Clamp(_opacity, 50, 100) / 100.0;
        }));
    }

    private int _opacity = 100;
    private bool _opacityPending;

    private void ThemeCards_Changed(object sender, RoutedEventArgs e)
    {
        if (_themeLoading) return;

        SettingsProfile.Save("ShowTemperatureCard", TogCardTemperature.IsChecked == true ? 1 : 0);
        SettingsProfile.Save("ShowPowerCard", TogCardPower.IsChecked == true ? 1 : 0);
        SettingsProfile.Save("ShowDisplayCard", TogCardDisplay.IsChecked == true ? 1 : 0);
        SettingsProfile.Save("ShowFansCard", TogCardFans.IsChecked == true ? 1 : 0);

        ApplyDashCardVisibility();
    }

    private void ApplyDashCardVisibility()
    {
        if (TemperatureCard is null) return;

        TemperatureCard.Visibility = SettingsProfile.Get("ShowTemperatureCard", 1) == 1 ? Visibility.Visible : Visibility.Collapsed;
        PowerSection.Visibility = SettingsProfile.Get("ShowPowerCard", 1) == 1 ? Visibility.Visible : Visibility.Collapsed;
        DisplayCard.Visibility = SettingsProfile.Get("ShowDisplayCard", 1) == 1 ? Visibility.Visible : Visibility.Collapsed;
        FanSection.Visibility = SettingsProfile.Get("ShowFansCard", 1) == 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateWindowSizeText()
    {
        if (ThemeWindowSizeText is null) return;

        var width = SettingsManager.Get("DesktopWidth", 1280);
        var height = SettingsManager.Get("DesktopHeight", 820);
        ThemeWindowSizeText.Text = WindowState == WindowState.Maximized
            ? $"{width} x {height} · full screen"
            : $"{width} x {height}";
    }

    private void ResetDesktopSize_Click(object sender, RoutedEventArgs e)
    {
        SettingsManager.Save("DesktopWidth", 1280);
        SettingsManager.Save("DesktopHeight", 820);
        SettingsManager.Save("DesktopMaximized", 1);

        WindowState = WindowState.Normal;
        Width = 1280;
        Height = 820;
        WindowState = WindowState.Maximized;

        UpdateWindowSizeText();
    }

    // --- setup: power: app profiles ------------------------------------------------------------

    private readonly List<AppProfileRule> _appRules = new();
    private bool _appLoading;

    private static readonly AppFanMode[] AppFanChoices =
        [AppFanMode.Leave, AppFanMode.Auto, AppFanMode.Max, AppFanMode.Custom];

    private sealed record RunningApp(string Executable, string Title);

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
    }

    /// <summary>Turbo is omitted where the firmware does not expose it, matching the mode buttons.</summary>
    private static PowerProfile[] AppProfileChoices() =>
        AcerWmiManager.IsTurboModeSupported()
            ? [PowerProfile.Quiet, PowerProfile.Balanced, PowerProfile.Performance, PowerProfile.Turbo]
            : [PowerProfile.Quiet, PowerProfile.Balanced, PowerProfile.Performance];

    /// <summary>TrueHarmony presets a rule can ask for; "Leave" keeps whatever is playing.</summary>
    private static List<(string Key, string Label)> AppSoundChoices()
    {
        var choices = new List<(string Key, string Label)> { ("", "Leave") };
        foreach (var (key, label) in DtsTrueHarmony.Presets)
            choices.Add((key, label));
        return choices;
    }

    private void BuildNewAppChoices()
    {
        _appLoading = true;
        try
        {
            NewAppProfileBox.Items.Clear();
            foreach (var profile in AppProfileChoices())
                NewAppProfileBox.Items.Add(new ComboBoxItem { Content = profile.ToString(), Tag = profile });
            NewAppProfileBox.SelectedIndex = Math.Min(2, NewAppProfileBox.Items.Count - 1);

            NewAppFanBox.Items.Clear();
            foreach (var mode in AppFanChoices)
                NewAppFanBox.Items.Add(new ComboBoxItem { Content = mode.ToString(), Tag = mode });
            NewAppFanBox.SelectedIndex = 0;

            NewAppSoundBox.Items.Clear();
            foreach (var (key, label) in AppSoundChoices())
                NewAppSoundBox.Items.Add(new ComboBoxItem { Content = label, Tag = key });
            NewAppSoundBox.SelectedIndex = 0;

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
                var empty = new TextBlock
                {
                    Text = "No rules yet. Add an app above.",
                    FontSize = 9.5,
                    Margin = new Thickness(0, 2, 0, 2)
                };
                empty.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");
                AppProfileList.Children.Add(empty);
                return;
            }

            for (var index = 0; index < _appRules.Count; index++)
            {
                if (index > 0)
                {
                    var divider = new Border { Height = 1, Margin = new Thickness(0, 6, 0, 6) };
                    divider.SetResourceReference(Border.BackgroundProperty, "LineBrush");
                    AppProfileList.Children.Add(divider);
                }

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
        var name = new TextBlock
        {
            Text = rule.DisplayName,
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

        var executable = new TextBlock
        {
            Text = rule.Executable,
            FontSize = 8.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 0)
        };
        executable.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");

        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        left.Children.Add(name);
        left.Children.Add(executable);

        var choices = AppProfileChoices();
        var profile = new ComboBox
        {
            Width = 118,
            Style = (Style)FindResource("DarkComboBox"),
            Tag = index,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
            ToolTip = "The power mode this app switches to."
        };
        foreach (var choice in choices)
            profile.Items.Add(new ComboBoxItem { Content = choice.ToString(), Tag = choice });
        profile.SelectedIndex = Math.Max(0, Array.IndexOf(choices, AppProfileStore.ClampForThisMachine(rule.Profile)));
        profile.SelectionChanged += AppRuleProfile_Changed;

        var fan = new ComboBox
        {
            Width = 108,
            Style = (Style)FindResource("DarkComboBox"),
            Tag = index,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
            ToolTip = "What this app does to the fans."
        };
        foreach (var mode in AppFanChoices)
            fan.Items.Add(new ComboBoxItem { Content = mode.ToString(), Tag = mode });
        fan.SelectedIndex = Math.Max(0, Array.IndexOf(AppFanChoices, rule.Fan));
        fan.SelectionChanged += AppRuleFan_Changed;

        var soundChoices = AppSoundChoices();
        var sound = new ComboBox
        {
            Width = 150,
            Style = (Style)FindResource("DarkComboBox"),
            Tag = index,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "TrueHarmony preset while this app runs."
        };
        foreach (var (key, label) in soundChoices)
            sound.Items.Add(new ComboBoxItem { Content = label, Tag = key });
        sound.SelectedIndex = Math.Max(0, soundChoices.FindIndex(
            choice => string.Equals(choice.Key, rule.Audio, StringComparison.OrdinalIgnoreCase)));
        sound.SelectionChanged += AppRuleSound_Changed;

        var toggle = new CheckBox
        {
            Style = (Style)FindResource("ToggleSwitch"),
            IsChecked = rule.Enabled,
            Tag = index,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 2, 0),
            ToolTip = "Pause this rule without deleting it."
        };
        toggle.Checked += AppRuleEnabled_Toggled;
        toggle.Unchecked += AppRuleEnabled_Toggled;

        var remove = new Button
        {
            Content = "\u00d7",
            Style = (Style)FindResource("SmallButton"),
            Padding = new Thickness(6, 0, 6, 0),
            Tag = index,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Remove this rule."
        };
        remove.Click += AppRuleRemove_Click;

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var column = 0; column < 5; column++)
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        row.Children.Add(left);
        Grid.SetColumn(profile, 1); row.Children.Add(profile);
        Grid.SetColumn(fan, 2); row.Children.Add(fan);
        Grid.SetColumn(sound, 3); row.Children.Add(sound);
        Grid.SetColumn(toggle, 4); row.Children.Add(toggle);
        Grid.SetColumn(remove, 5); row.Children.Add(remove);
        return row;
    }

    private void AppProfiles_Toggled(object sender, RoutedEventArgs e)
    {
        if (_appLoading) return;

        AppProfileStore.SetEnabled(AppEnabledToggle.IsChecked == true);
        AppProfileChangeSignal.Notify();
    }

    private void AppRuleProfile_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_appLoading || sender is not ComboBox { Tag: int index } combo) return;
        if (index < 0 || index >= _appRules.Count) return;
        if (combo.SelectedItem is not ComboBoxItem { Tag: PowerProfile profile }) return;

        _appRules[index].Profile = profile;
        SaveAppRules();
    }

    private void AppRuleFan_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_appLoading || sender is not ComboBox { Tag: int index } combo) return;
        if (index < 0 || index >= _appRules.Count) return;
        if (combo.SelectedItem is not ComboBoxItem { Tag: AppFanMode fan }) return;

        _appRules[index].Fan = fan;
        SaveAppRules();
    }

    private void AppRuleSound_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_appLoading || sender is not ComboBox { Tag: int index } combo) return;
        if (index < 0 || index >= _appRules.Count) return;
        if (combo.SelectedItem is not ComboBoxItem { Tag: string audio }) return;

        _appRules[index].Audio = audio;
        SaveAppRules();
    }

    private void AppRuleEnabled_Toggled(object sender, RoutedEventArgs e)
    {
        if (_appLoading || sender is not CheckBox { Tag: int index } toggle) return;
        if (index < 0 || index >= _appRules.Count) return;

        _appRules[index].Enabled = toggle.IsChecked == true;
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
        UpdateAppProfileStatus($"{removed} removed.");
    }

    private void AppBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose an app",
            Filter = "Applications (*.exe)|*.exe",
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) != true) return;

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
            AppRunningBox.Items.Add(new ComboBoxItem { Content = "No windowed apps found", IsEnabled = false });
    }

    private void AppRunningAdd_Click(object sender, RoutedEventArgs e)
    {
        if (AppRunningBox.SelectedItem is not ComboBoxItem { Tag: RunningApp app })
        {
            UpdateAppProfileStatus("Pick a running app first.", warn: true);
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
            UpdateAppProfileStatus($"{executable} is already in the list.", warn: true);
            return;
        }

        var profile = NewAppProfileBox.SelectedItem is ComboBoxItem { Tag: PowerProfile chosen }
            ? chosen
            : PowerProfile.Performance;
        var fan = NewAppFanBox.SelectedItem is ComboBoxItem { Tag: AppFanMode chosenFan }
            ? chosenFan
            : AppFanMode.Leave;
        var audio = NewAppSoundBox.SelectedItem is ComboBoxItem { Tag: string chosenAudio } ? chosenAudio : "";

        _appRules.Add(new AppProfileRule
        {
            Executable = executable,
            DisplayName = string.IsNullOrWhiteSpace(displayName)
                ? System.IO.Path.GetFileNameWithoutExtension(executable)
                : displayName.Trim(),
            Profile = AppProfileStore.ClampForThisMachine(profile),
            Fan = fan,
            Audio = audio,
            Enabled = true
        });

        SaveAppRules();
        BuildAppRuleList();
        UpdateAppProfileStatus($"{executable} added. It takes effect within a few seconds.");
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
        var text = string.IsNullOrWhiteSpace(active) ? "No app rule active" : $"Active: {active}";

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

    private sealed record MicRow(Slider Level, TextBlock Percent, CheckBox Mute, CheckBox Keep, TextBlock Status);

    private readonly Dictionary<string, MicRow> _micRows = new(StringComparer.OrdinalIgnoreCase);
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
                if (index > 0)
                {
                    var divider = new Border { Height = 1, Margin = new Thickness(0, 12, 0, 12) };
                    divider.SetResourceReference(Border.BackgroundProperty, "LineBrush");
                    MicDeviceList.Children.Add(divider);
                }

                MicDeviceList.Children.Add(CreateMicrophoneRow(devices[index], defaultId));
            }

            MicSummaryText.Text = devices.Count switch
            {
                0 => "none",
                1 => "1 device",
                _ => $"{devices.Count} devices"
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
        var name = new TextBlock
        {
            Text = device.Name,
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

        var status = new TextBlock
        {
            Text = MicrophoneStatus(device, defaultId),
            FontSize = 9,
            Margin = new Thickness(0, 3, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };
        status.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");

        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(name);
        left.Children.Add(status);

        var percent = new TextBlock
        {
            Text = $"{device.Level * 100:0}%",
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            FontFamily = (System.Windows.Media.FontFamily)FindResource("NumFontFamily"),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1, 0, 0)
        };
        percent.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");

        var levelLabel = new TextBlock
        {
            Text = "Input level",
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center
        };
        levelLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");

        var levelHeader = new Grid();
        levelHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        levelHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        levelHeader.Children.Add(levelLabel);
        Grid.SetColumn(percent, 1);
        levelHeader.Children.Add(percent);

        var level = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            Value = Math.Round(device.Level * 100, 1),
            Style = (Style)FindResource("DiamondSlider"),
            Tag = device.Id,
            Margin = new Thickness(0, 2, 0, 0)
        };
        level.ValueChanged += MicrophoneLevel_Changed;

        var mute = new CheckBox
        {
            Style = (Style)FindResource("ToggleSwitch"),
            IsChecked = device.Muted,
            Tag = device.Id,
            ToolTip = "Mutes this input at the Windows level."
        };
        mute.Checked += MicrophoneMute_Toggled;
        mute.Unchecked += MicrophoneMute_Toggled;

        var keep = new CheckBox
        {
            Style = (Style)FindResource("ToggleSwitch"),
            IsChecked = MicrophoneManager.PinLevel(device.Id) >= 0,
            Tag = device.Id,
            ToolTip = "Puts this level back if another program moves it, and logs the change."
        };
        keep.Checked += MicrophoneKeep_Toggled;
        keep.Unchecked += MicrophoneKeep_Toggled;

        var controls = new StackPanel
        {
            Width = 360,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        controls.Children.Add(levelHeader);
        controls.Children.Add(level);
        controls.Children.Add(ToggleRow("Mute", mute));
        controls.Children.Add(ToggleRow("Keep at this level", keep));

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(left);
        Grid.SetColumn(controls, 1);
        row.Children.Add(controls);

        _micRows[device.Id] = new MicRow(level, percent, mute, keep, status);
        return row;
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
            bits.Add("Default input");

        var pinned = MicrophoneManager.PinLevel(device.Id);
        bits.Add(pinned >= 0 ? $"pinned at {pinned * 100:0}%" : "not pinned");
        return string.Join(" \u00b7 ", bits) + ".";
    }

    private void MicrophoneLevel_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_micLoading || sender is not Slider { Tag: string id } slider) return;
        if (!_micRows.TryGetValue(id, out var row)) return;

        row.Percent.Text = $"{slider.Value:0}%";
        if (!MicrophoneManager.SetLevel(id, slider.Value / 100.0)) return;

        // A moved slider on a pinned device is the new target: the pin follows the user.
        if (MicrophoneManager.PinLevel(id) >= 0)
            MicrophoneManager.SavePin(id, slider.Value / 100.0);
    }

    private void MicrophoneMute_Toggled(object sender, RoutedEventArgs e)
    {
        if (_micLoading || sender is not CheckBox { Tag: string id } check) return;
        if (!MicrophoneManager.SetMute(id, check.IsChecked == true))
            Logger.Warn("Microphone: the mute switch did not take.");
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
            row.Status.Text = MicrophoneStatus(device, MicrophoneManager.Read()?.Id ?? "");
    }

    // --- setup: power -------------------------------------------------------------------------

    private bool _usbChargingLoading = true;
    private bool _usbChargingAvailable;
    private int _usbChargingFloor = 30;

    private void InitializeUsbCharging()
    {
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
                "Nitrous cannot reach this setting on this model; the OEM software may still offer it.";
        }

        _usbChargingLoading = false;
    }

    private void UsbCharging_Toggled(object sender, RoutedEventArgs e)
    {
        if (_usbChargingLoading || !_usbChargingAvailable) return;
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

    private void SetupNav_Checked(object sender, RoutedEventArgs e) => ShowSetupCategory();

    /// <summary>
    /// One SETUP category at a time. The Theme category is filled from settings when it opens, not
    /// on every visit to SETUP, because building the preset list and the swatches costs a frame.
    /// </summary>
    private void ShowSetupCategory()
    {
        if (SetupPowerPanel is null) return;

        var power = SetupPowerTab.IsChecked == true;
        var system = SetupSystemTab.IsChecked == true;
        var keys = SetupKeysTab.IsChecked == true;
        var theme = SetupThemeTab.IsChecked == true;
        var sound = SetupSoundTab.IsChecked == true;

        SetupPowerPanel.Visibility = power ? Visibility.Visible : Visibility.Collapsed;
        SetupSystemPanel.Visibility = system ? Visibility.Visible : Visibility.Collapsed;
        SetupKeysPanel.Visibility = keys ? Visibility.Visible : Visibility.Collapsed;
        SetupThemePanel.Visibility = theme ? Visibility.Visible : Visibility.Collapsed;
        SetupSoundPanel.Visibility = sound ? Visibility.Visible : Visibility.Collapsed;

        if (power) OnPowerShown();
        if (system) RefreshBootLogo();
        if (theme) OnThemeShown();
        if (sound) OnSoundShown();
    }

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

    // --- lighting -----------------------------------------------------------------------------

    private readonly LightingSection _light = new();
    private bool _lightLoading = true;
    private KeyboardColor _globalColour = KeyboardColor.FromHex("#B388FF");
    private KeyboardColor _logoColour = KeyboardColor.FromHex("#B388FF");

    /// <summary>Loads the saved lighting state and paints the page. Also resumes the preview clock.</summary>
    private void OnLightShown()
    {
        KeyboardPreview.IsActive = true;
        _light.Load();

        _lightLoading = true;
        try
        {
            LightStatusTag.Text = _light.Available ? "Controller ready" : "No controller";

            var effects = _light.DynamicEffects;
            KbEffectBox.ItemsSource = effects.Select(e => e.Name).ToList();
            GlobalEffectBox.ItemsSource = _light.EffectChoices.Select(e => e.Name).ToList();
            LogoEffectBox.ItemsSource = LightingSection.LogoEffects.Select(e => e.Name).ToList();

            var savedEffect = SettingsManager.Get("KbEffect", "Wave");
            KbEffectBox.SelectedItem = effects.FirstOrDefault(e => e.Name == savedEffect).Name ?? effects.FirstOrDefault().Name;

            var globalName = SettingsManager.Get("KbGlobal_Effect", "Static");
            GlobalEffectBox.SelectedItem = _light.EffectChoices.FirstOrDefault(e => e.Name == globalName).Name
                                            ?? _light.EffectChoices.FirstOrDefault().Name;

            var logoName = SettingsManager.Get("KbLogo_Effect", "Static");
            LogoEffectBox.SelectedIndex = Math.Max(0,
                Array.FindIndex(LightingSection.LogoEffects, e => e.Name == logoName));

            _globalColour = KeyboardColor.FromHex(SettingsManager.Get("KbGlobal_Color", _light.Zone(0).ToHex()));
            _logoColour = KeyboardColor.FromHex(SettingsManager.Get("KbLogo_Color", _light.Zone(0).ToHex()));

            GlobalBrightnessSlider.Value = Math.Clamp(SettingsManager.Get("KbGlobal_Brightness", 100), 0, 100);
            GlobalSpeedSlider.Value = Math.Clamp(SettingsManager.Get("KbGlobal_Speed", 3), 1, 5);
            KbBrightnessSlider.Value = Math.Clamp(SettingsManager.Get("KbBrightness", 100), 0, 100);
            KbSpeedSlider.Value = Math.Clamp(SettingsManager.Get("KbSpeed", 4), 1, 9);
            LogoBrightnessSlider.Value = Math.Clamp(SettingsManager.Get("KbLogo_Brightness", 100), 0, 100);
            LogoSpeedSlider.Value = Math.Clamp(SettingsManager.Get("KbLogo_Speed", 3), 1, 5);

            // The change handlers are guarded during load, so the labels are written here.
            GlobalBrightnessText.Text = $"{GlobalBrightnessSlider.Value:0}%";
            GlobalSpeedText.Text = $"{GlobalSpeedSlider.Value:0}";
            KbBrightnessText.Text = $"{KbBrightnessSlider.Value:0}%";
            KbSpeedText.Text = $"{KbSpeedSlider.Value:0}";
            LogoBrightnessText.Text = $"{LogoBrightnessSlider.Value:0}%";
            LogoSpeedText.Text = $"{LogoSpeedSlider.Value:0}";
            SaturationText.Text = $"{SaturationSlider.Value:0}%";
            FloorText.Text = $"{FloorSlider.Value:0}%";
            SensitivityText.Text = $"{SensitivitySlider.Value:0}";

            TogScreenSync.IsChecked = _light.SyncEnabled && _light.SyncSource != LightingSync.SourceSound;
            TogSoundSync.IsChecked = _light.SyncEnabled && _light.SyncSource == LightingSync.SourceSound;
            SaturationSlider.Value = _light.Saturation;
            FloorSlider.Value = _light.SyncFloor;
            SensitivitySlider.Value = _light.SoundSensitivity;
            TogBlinkOnMode.IsChecked = _light.BlinkOnMode;
            TogScreenPulse.IsChecked = _light.ScreenPulse;

            // Open on the preset that is actually on the keyboard: the last applied source. A page
            // that always opens on Global shows an unlit preview while an Area preset is running.
            var appliedSource = SettingsManager.Get("KbLightingSource", "Global");
            var areaApplied = string.Equals(appliedSource, "Area", StringComparison.OrdinalIgnoreCase);
            LightGlobalTab.IsChecked = !areaApplied;
            LightAreaTab.IsChecked = areaApplied;

            // Static and Dynamic are saved: the next launch re-applies that choice.
            var style = SettingsManager.Get("KbStyle", "Static");
            KbStaticTab.IsChecked = style != "Dynamic";
            KbDynamicTab.IsChecked = style == "Dynamic";

            // A single-colour keyboard has one zone; the pickers would be a lie.
            var zonedVisibility = _light.Zoned ? Visibility.Visible : Visibility.Collapsed;
            Zone2Btn.Visibility = zonedVisibility;
            Zone3Btn.Visibility = zonedVisibility;
            Zone4Btn.Visibility = zonedVisibility;
            ZoneHint.Text = _light.Zoned
                ? "This keyboard reports four zones, so each takes its own colour."
                : "This keyboard has a single colour, so one colour applies to the whole keyboard.";

            // The lid panel is replaced by a notice where the model has no addressable logo.
            AreaLogoPanel.Visibility = _light.LogoAvailable ? Visibility.Visible : Visibility.Collapsed;
            LogoUnavailablePanel.Visibility = _light.LogoAvailable ? Visibility.Collapsed : Visibility.Visible;

            UpdateLightingPanels();
            UpdateSyncPanels();
            RefreshLightingPreview();
            PaintColourButtons();
        }
        finally
        {
            _lightLoading = false;
        }
    }

    private void OnLightHidden()
    {
        KeyboardPreview.IsActive = false;
    }

    private void UpdateLightingPanels()
    {
        var area = LightAreaTab.IsChecked == true;
        LightGlobalPanel.Visibility = area ? Visibility.Collapsed : Visibility.Visible;
        LightAreaPanel.Visibility = area ? Visibility.Visible : Visibility.Collapsed;
        if (!area) return;

        var keyboard = AreaKeyboardTab.IsChecked == true;
        AreaKeyboardPanel.Visibility = keyboard ? Visibility.Visible : Visibility.Collapsed;
        AreaLogoPanel.Visibility = !keyboard && _light.LogoAvailable ? Visibility.Visible : Visibility.Collapsed;

        var isStatic = KbStaticTab.IsChecked == true;
        KbStaticPanel.Visibility = isStatic ? Visibility.Visible : Visibility.Collapsed;
        KbDynamicPanel.Visibility = isStatic ? Visibility.Collapsed : Visibility.Visible;
        KbSpeedPanel.Visibility = isStatic ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshLightingPreview()
    {
        if (KeyboardPreview is null) return;

        var zoned = new List<Color>();
        foreach (var zone in _light.Zones)
            zoned.Add(Color.FromRgb(zone.R, zone.G, zone.B));

        // With a sync running the LEDs are driven by the screen or the audio, not by a preset, and
        // that content cannot be read from here. Show a neutral board and name the source rather
        // than animating a preset that is not on the keyboard.
        if (_light.SyncEnabled)
        {
            var neutral = Color.FromRgb(0x8A, 0x90, 0xA2);
            KeyboardPreview.ZoneColors = new[] { neutral, neutral, neutral, neutral };
            KeyboardPreview.EffectName = "Static";
            KeyboardPreview.Brightness = 0.55;
            KeyboardPreview.Speed = 4;
            KeyboardPreview.LidColor = LogoColour(_logoColour);

            LightEffectTag.Text = _light.SyncSource == LightingSync.SourceSound ? "Sound sync" : "Screen sync";
            LightBrightnessTag.Text = "sync";

            PaintZoneChips();
            return;
        }

        if (LightGlobalTab.IsChecked == true)
        {
            // Global is one effect over one colour for both devices, so the preview shows exactly
            // that rather than the Area zones.
            var colour = new SolidColorBrush(LogoColour(_globalColour)).Color;
            KeyboardPreview.ZoneColors = new[] { colour, colour, colour, colour };
            KeyboardPreview.EffectName = GlobalEffectBox.SelectedItem as string ?? "Static";
            KeyboardPreview.Brightness = Math.Clamp(GlobalBrightnessSlider.Value / 100, 0, 1);
            KeyboardPreview.Speed = LightingSection.KeyboardSpeedFor((int)Math.Round(GlobalSpeedSlider.Value));
            KeyboardPreview.LidColor = colour;

            LightEffectTag.Text = KeyboardPreview.EffectName;
            LightBrightnessTag.Text = $"{GlobalBrightnessSlider.Value:0}%";
        }
        else
        {
            var keyboard = AreaKeyboardTab.IsChecked == true;
            var animated = keyboard && KbDynamicTab.IsChecked == true;

            KeyboardPreview.ZoneColors = zoned;
            KeyboardPreview.EffectName = animated ? KbEffectBox.SelectedItem as string ?? "Static" : "Static";
            KeyboardPreview.Brightness = Math.Clamp(KbBrightnessSlider.Value / 100, 0, 1);
            KeyboardPreview.Speed = (int)Math.Round(KbSpeedSlider.Value);
            KeyboardPreview.LidColor = LogoColour(_logoColour);

            LightEffectTag.Text = KeyboardPreview.EffectName;
            LightBrightnessTag.Text = $"{KbBrightnessSlider.Value:0}%";
        }

        PaintZoneChips();
    }

    private static Color LogoColour(KeyboardColor colour) => Color.FromRgb(colour.R, colour.G, colour.B);

    private void PaintColourButtons()
    {
        var global = new SolidColorBrush(LogoColour(_globalColour));
        GlobalColourButton.Content = _globalColour.ToHex();
        GlobalColourButton.Foreground = global;
        GlobalColourButton.BorderBrush = global;

        var logo = new SolidColorBrush(LogoColour(_logoColour));
        LogoColourButton.Content = _logoColour.ToHex();
        LogoColourButton.Foreground = logo;
        LogoColourButton.BorderBrush = logo;
    }

    private void PaintZoneChips()
    {
        var chips = new[] { Zone1Chip, Zone2Chip, Zone3Chip, Zone4Chip };
        for (var i = 0; i < chips.Length; i++)
        {
            var zone = _light.Zone(i);
            chips[i].Background = new SolidColorBrush(Color.FromRgb(zone.R, zone.G, zone.B));
        }

        var buttons = new[] { Zone1Btn, Zone2Btn, Zone3Btn, Zone4Btn };
        for (var i = 0; i < buttons.Length; i++)
        {
            var zone = _light.Zone(i);
            buttons[i].BorderBrush = new SolidColorBrush(Color.FromRgb(zone.R, zone.G, zone.B));
            buttons[i].Background = new SolidColorBrush(Color.FromArgb(40, zone.R, zone.G, zone.B));
        }
    }

    private void LightTab_Checked(object sender, RoutedEventArgs e)
    {
        if (_lightLoading) return;
        UpdateLightingPanels();
        RefreshLightingPreview();

        // Choosing a tab applies that preset. While a sync owns the LEDs, switching only records
        // which preset returns when the sync is turned off - applying now would be overwritten.
        if (!_light.Available) return;

        if (_light.SyncEnabled)
        {
            SettingsManager.Save("KbLightingSource", LightGlobalTab.IsChecked == true ? "Global" : "Area");
            return;
        }

        if (LightGlobalTab.IsChecked == true)
        {
            ApplyGlobal();
        }
        else
        {
            ApplyCurrentKeyboard();
            ApplyLogo();
        }
    }

    private void LightDevice_Checked(object sender, RoutedEventArgs e)
    {
        if (_lightLoading) return;
        UpdateLightingPanels();
    }

    private void KbMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_lightLoading) return;
        UpdateLightingPanels();
        RefreshLightingPreview();

        var isStatic = KbStaticTab.IsChecked == true;

        // Saved, because the next launch re-applies the lighting from this choice; without it a
        // Dynamic effect would come back as the Static zone colours.
        SettingsManager.Save("KbStyle", isStatic ? "Static" : "Dynamic");

        if (!_light.Available || _light.SyncEnabled) return;
        ApplyCurrentKeyboard();
    }

    private void Zone_Click(object sender, RoutedEventArgs e)
    {
        if (!_light.Available || sender is not Button { Tag: string tag }) return;

        var all = tag == "9";

        // The picker opens on the colour the target already has, so a cancel changes nothing.
        var current = _light.Zone(all ? 0 : int.Parse(tag));
        if (PickColour(Color.FromRgb(current.R, current.G, current.B)) is not { } chosen) return;

        var colour = new KeyboardColor(chosen.R, chosen.G, chosen.B);
        var brightness = (int)Math.Round(KbBrightnessSlider.Value);

        if (all)
        {
            // One pass over the four zones; setting zone 0 first would be a wasted write.
            for (var i = 0; i < 4; i++) _light.SetZone(i, colour, brightness);
        }
        else
        {
            _light.SetZone(int.Parse(tag), colour, brightness);
        }

        RefreshLightingPreview();
        ShowLightingStatus();
    }

    private void KbEffect_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_lightLoading) return;
        RefreshLightingPreview();
        ApplyCurrentKeyboard();
    }

    private void KbBrightness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_lightLoading) return;
        KbBrightnessText.Text = $"{e.NewValue:0}%";
        RefreshLightingPreview();
        ApplyCurrentKeyboard();
    }

    private void KbSpeed_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_lightLoading) return;

        KbSpeedText.Text = $"{e.NewValue:0}";
        RefreshLightingPreview();

        // Speed is part of a dynamic effect's write; Static has no speed to send.
        if (KbDynamicTab.IsChecked == true) ApplyCurrentKeyboard();
    }

    /// <summary>Static writes the zone colours; Dynamic writes the chosen effect over them.</summary>
    private void ApplyCurrentKeyboard()
    {
        if (!_light.Available) return;

        var brightness = (int)Math.Round(KbBrightnessSlider.Value);
        var speed = (int)Math.Round(KbSpeedSlider.Value);

        SettingsManager.Save("KbBrightness", brightness);

        if (KbStaticTab.IsChecked == true)
        {
            _light.ApplyZones(brightness);
        }
        else
        {
            SettingsManager.Save("KbSpeed", speed);
            _light.ApplyEffect(EffectFor(KbEffectBox.SelectedItem as string), brightness, speed);
        }

        ShowLightingStatus();
    }

    private static KeyboardEffect EffectFor(string? name) =>
        LightingSection.KeyboardEffects.FirstOrDefault(e => e.Name == name).Effect;

    private static KeyboardEffect EffectFor(
        string? name,
        IReadOnlyList<(string Name, KeyboardEffect Effect)> choices) =>
        choices.FirstOrDefault(e => e.Name == name).Effect;

    private void ShowLightingStatus()
    {
        LightingStatusText.Text = _light.Status;
        LightingStatusText.Visibility = string.IsNullOrWhiteSpace(_light.Status)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void GlobalEffect_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_lightLoading) return;
        RefreshLightingPreview();
        ApplyGlobal();
    }

    private void GlobalColour_Click(object sender, RoutedEventArgs e)
    {
        if (PickColour(Color.FromRgb(_globalColour.R, _globalColour.G, _globalColour.B)) is not { } chosen) return;

        _globalColour = new KeyboardColor(chosen.R, chosen.G, chosen.B);
        PaintColourButtons();
        RefreshLightingPreview();
        ApplyGlobal();
    }

    private void GlobalBrightness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_lightLoading) return;
        GlobalBrightnessText.Text = $"{e.NewValue:0}%";
        RefreshLightingPreview();
        ApplyGlobal();
    }

    private void GlobalSpeed_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_lightLoading) return;
        GlobalSpeedText.Text = $"{e.NewValue:0}";
        RefreshLightingPreview();
        ApplyGlobal();
    }

    private void ApplyGlobal()
    {
        if (!_light.Available) return;

        var effect = EffectFor(GlobalEffectBox.SelectedItem as string, _light.EffectChoices);
        _light.ApplyGlobal(
            effect,
            _globalColour,
            (int)Math.Round(GlobalBrightnessSlider.Value),
            (int)Math.Round(GlobalSpeedSlider.Value));

        ShowLightingStatus();
    }

    private void LogoEffect_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_lightLoading) return;
        ApplyLogo();
    }

    private void LogoColour_Click(object sender, RoutedEventArgs e)
    {
        if (PickColour(Color.FromRgb(_logoColour.R, _logoColour.G, _logoColour.B)) is not { } chosen) return;

        _logoColour = new KeyboardColor(chosen.R, chosen.G, chosen.B);
        LogoColourButton.Foreground = new SolidColorBrush(chosen);
        ApplyLogo();
    }

    private void LogoBrightness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_lightLoading) return;
        LogoBrightnessText.Text = $"{e.NewValue:0}%";
        ApplyLogo();
    }

    private void LogoSpeed_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_lightLoading) return;
        LogoSpeedText.Text = $"{e.NewValue:0}";
        ApplyLogo();
    }

    private void ApplyLogo()
    {
        if (!_light.Available || !_light.LogoAvailable) return;

        var effect = LightingSection.LogoEffects[Math.Max(0, LogoEffectBox.SelectedIndex)].Effect;
        _light.ApplyLogo(
            effect,
            _logoColour,
            (int)Math.Round(LogoBrightnessSlider.Value),
            (int)Math.Round(LogoSpeedSlider.Value));

        KeyboardPreview.LidColor = LogoColour(_logoColour);
        ShowLightingStatus();
    }

    /// <summary>
    /// Screen sync and sound sync are one source, exactly as the compact page treats them: turning
    /// one on turns the other off, records which preset the sync is capping, and lifts a zero
    /// brightness because a sync at 0% looks broken.
    /// </summary>
    private void SetSyncSource(string source, bool on)
    {
        SettingsManager.Save("KbSyncEnabled", on ? 1 : 0);

        if (on)
        {
            SettingsManager.Save("KbSyncSource", source);

            var global = LightGlobalTab.IsChecked == true;
            SettingsManager.Save("KbLightingSource", global ? "Global" : "Area");

            if (global && GlobalBrightnessSlider.Value < 1)
            {
                GlobalBrightnessSlider.Value = 100;
                SettingsManager.Save("KbGlobal_Brightness", 100);
            }
            else if (!global && KbBrightnessSlider.Value < 1)
            {
                KbBrightnessSlider.Value = 100;
                SettingsManager.Save("KbBrightness", 100);
            }
        }

        UpdateSyncPanels();
    }

    /// <summary>Screen sync's own audio pulse; it is not the sound-sync source.</summary>
    private void ScreenPulse_Toggled(object sender, RoutedEventArgs e)
    {
        if (_lightLoading) return;
        _light.SetScreenPulse(TogScreenPulse.IsChecked == true);
    }

    private void Sync_Toggled(object sender, RoutedEventArgs e)
    {
        if (_lightLoading) return;

        var screen = TogScreenSync.IsChecked == true;

        _lightLoading = true;
        try
        {
            // One switch, one source: the other one cannot stay on.
            TogSoundSync.IsChecked = false;
        }
        finally
        {
            _lightLoading = false;
        }

        SetSyncSource(LightingSync.SourceScreen, screen);
    }

    private void SoundSync_Toggled(object sender, RoutedEventArgs e)
    {
        if (_lightLoading) return;

        var sound = TogSoundSync.IsChecked == true;

        _lightLoading = true;
        try
        {
            TogScreenSync.IsChecked = false;
        }
        finally
        {
            _lightLoading = false;
        }

        SetSyncSource(LightingSync.SourceSound, sound);
        RefreshLightingPreview();
    }

    private void UpdateSyncPanels()
    {
        SaturationPanel.Visibility = TogScreenSync.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        SoundPanel.Visibility = TogSoundSync.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Saturation_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_lightLoading) return;
        SaturationText.Text = $"{e.NewValue:0}%";
        _light.SetSaturation((int)Math.Round(e.NewValue));
    }

    private void Floor_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_lightLoading) return;
        FloorText.Text = $"{e.NewValue:0}%";
        _light.SetSyncFloor((int)Math.Round(e.NewValue));
    }

    private void Sensitivity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_lightLoading) return;
        SensitivityText.Text = $"{e.NewValue:0}";
        _light.SetSensitivity((int)Math.Round(e.NewValue));
    }

    private void Blink_Changed(object sender, RoutedEventArgs e)
    {
        if (_lightLoading) return;
        _light.SetBlinkOnMode(TogBlinkOnMode.IsChecked == true);
    }

    /// <summary>The system colour picker, in the same place the compact page offers it.</summary>
    private static Color? PickColour(Color current)
    {
        using var dialog = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            AnyColor = true,
            Color = System.Drawing.Color.FromArgb(255, current.R, current.G, current.B)
        };

        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return null;

        var chosen = dialog.Color;
        return Color.FromRgb(chosen.R, chosen.G, chosen.B);
    }


    private void TemperaturePlot_SizeChanged(object sender, SizeChangedEventArgs e) =>
        Vm?.SetThermalChartSize(e.NewSize.Width, e.NewSize.Height);

    private void TemperaturePlot_MouseMove(object sender, MouseEventArgs e)
    {
        if (Vm is { } vm)
            UpdateTemperatureHover(vm, e.GetPosition(TemperaturePlot).X);
    }

    private void TemperaturePlot_MouseLeave(object sender, MouseEventArgs e) => ClearTemperatureHover();

    private void UpdateTemperatureHover(DashboardViewModel vm, double x)
    {
        var samples = vm.ChartSamples;
        if (samples.Count == 0)
        {
            ClearTemperatureHover();
            return;
        }

        var low = 0;
        var high = samples.Count - 1;
        while (low < high)
        {
            var mid = (low + high) / 2;
            if (samples[mid].X < x) low = mid + 1;
            else high = mid;
        }

        var index = low;
        if (index > 0 && Math.Abs(samples[index - 1].X - x) < Math.Abs(samples[index].X - x))
            index--;

        if (index == _hoverSampleIndex) return;
        _hoverSampleIndex = index;

        var sample = samples[index];
        var column = Math.Round(sample.X) + 0.5;

        TemperatureHoverLine.X1 = column;
        TemperatureHoverLine.X2 = column;
        TemperatureHoverLine.Visibility = Visibility.Visible;

        var cpu = vm.ShowCpuChart && sample.Cpu > 0;
        if (cpu)
        {
            Canvas.SetLeft(TemperatureHoverCpuDot, sample.X - 3);
            Canvas.SetTop(TemperatureHoverCpuDot, sample.CpuY - 3);
        }

        TemperatureHoverCpuDot.Visibility = cpu ? Visibility.Visible : Visibility.Collapsed;

        var gpu = vm.ShowGpuChart && sample.Gpu > 0;
        if (gpu)
        {
            Canvas.SetLeft(TemperatureHoverGpuDot, sample.X - 3);
            Canvas.SetTop(TemperatureHoverGpuDot, sample.GpuY - 3);
        }

        TemperatureHoverGpuDot.Visibility = gpu ? Visibility.Visible : Visibility.Collapsed;

        var seconds = Math.Max(0, (int)Math.Round((DateTime.Now - sample.At).TotalSeconds));
        var when = seconds < 60 ? $"-{seconds} s" : $"-{seconds / 60}:{seconds % 60:00}";

        var text = cpu ? $"{when} \u00b7 CPU {TemperatureDisplay.Short((int)sample.Cpu)}" : when;
        if (gpu) text += $" \u00b7 GPU {TemperatureDisplay.Short((int)sample.Gpu)}";

        TemperatureHoverText.Text = text;
        TemperatureHoverChip.Visibility = Visibility.Visible;

        TemperatureHoverChip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = TemperatureHoverChip.DesiredSize;
        var width = TemperaturePlot.ActualWidth > 0 ? TemperaturePlot.ActualWidth : 720;
        var left = column < width / 2 ? width - size.Width - 2 : 2;

        Canvas.SetLeft(TemperatureHoverChip, Math.Max(0, left));
        Canvas.SetTop(TemperatureHoverChip, 0);
    }

    private void ClearTemperatureHover()
    {
        _hoverSampleIndex = -1;
        TemperatureHoverLine.Visibility = Visibility.Collapsed;
        TemperatureHoverCpuDot.Visibility = Visibility.Collapsed;
        TemperatureHoverGpuDot.Visibility = Visibility.Collapsed;
        TemperatureHoverChip.Visibility = Visibility.Collapsed;
    }
}
