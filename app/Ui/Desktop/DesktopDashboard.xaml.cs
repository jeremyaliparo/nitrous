using System;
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
using Brushes = System.Windows.Media.Brushes;
using Size = System.Windows.Size;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using ComboBox = System.Windows.Controls.ComboBox;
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
    private readonly DispatcherTimer _tick;

    private int _page;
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

        DataContext = new DashboardViewModel();

        _display = new DisplaySection(DisplaySelectBox, RefreshModeBox, DisplaySelectRow, DisplayCurrentText);
        _sound = new SoundSection(SoundPresetBox, SoundCurrentText, SoundOutputHint,
            shown => SoundCardHost.Visibility = shown ? Visibility.Visible : Visibility.Collapsed);

        _tick = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _tick.Tick += (_, _) =>
        {
            RefreshProfileState();
            UpdateStatusBar();
            RefreshDashStatus();
        };
        _tick.Start();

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
        ShowPage(key.Contains("silicon") ? 1 : key.Contains("light") ? 2 : key.Contains("setup") ? 3 : 0);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        TitleVersionText.Text = UpdateManager.CurrentVersion;

        _keepAwakeLoading = true;
        BtnKeepAwake.IsChecked = SettingsManager.Get("KeepAwake", 0) == 1;
        _keepAwakeLoading = false;

        Topmost = SettingsManager.Get("IsPinned", false);
        RestoreWindow();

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

        SettingsManager.Save("DesktopWidth", (int)Math.Round(Width));
        SettingsManager.Save("DesktopHeight", (int)Math.Round(Height));

        // An offscreen capture window must not poison the remembered position.
        if (Left > -10000 && Top > -10000)
        {
            SettingsManager.Save("DesktopLeft", (int)Math.Round(Left));
            SettingsManager.Save("DesktopTop", (int)Math.Round(Top));
        }

        (DataContext as DashboardViewModel)?.Dispose();
    }

    // --- window ------------------------------------------------------------------------------

    private void MinimizeBtn_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void MaximizeBtn_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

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

    private void GotoBattery_Click(object sender, RoutedEventArgs e) => ShowPage(3);

    private void ShowPage(int index)
    {
        _page = index;

        var pages = new UIElement[] { DashPage, SiliconPage, LightPage, SetupPage };
        for (var i = 0; i < pages.Length; i++)
            pages[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;

        ApplyNavColours();
        ScopeGpuTelemetry();

        if (index != 0) return;

        RefreshDashStatus();
        RefreshCpuPowerCapText();

        // Reading the thermal target can wake a sleeping dGPU, so it is only asked for when the
        // card can show a real number.
        if (Vm is { GpuAwake: true, GpuThermalTargetNow: 0 })
            RefreshGpuThermal();
    }

    private void ApplyNavColours()
    {
        var icons = new[] { NavDashIcon, NavGpuIcon, NavKeyboardIcon, NavSetIcon };
        var labels = new[] { NavDashText, NavGpuText, NavKeyboardText, NavSetText };
        var buttons = new[] { NavDashBtn, NavGpuBtn, NavKeyboardBtn, NavSetBtn };
        var bars = new[] { NavDashBar, NavGpuBar, NavKeyboardBar, NavSetBar };

        var activeBrush = (Brush)FindResource("AccentBrush");
        var inactiveBrush = (Brush)FindResource("TextMutedBrush");
        var activeFill = (Brush)FindResource("AccentSoftBrush");

        for (var i = 0; i < icons.Length; i++)
        {
            var active = i == _page;
            var brush = active ? activeBrush : inactiveBrush;

            icons[i].Fill = brush;
            labels[i].Foreground = brush;

            buttons[i].Background = active ? activeFill : Brushes.Transparent;
            buttons[i].BorderBrush = active ? activeBrush : Brushes.Transparent;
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
    private void RefreshProfileState()
    {
        if (DashPowerPillBorder is null || Vm is not { } vm) return;

        var online = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus ==
                     System.Windows.Forms.PowerLineStatus.Online;

        var powerColor = (Brush)FindResource(online ? "DangerBrush" : "SuccessBrush");
        DashPowerPillBorder.BorderBrush = powerColor;
        DashPowerPillIcon.Fill = powerColor;
        DashPowerPillText.Foreground = powerColor;
        DashPowerPillText.Text = online ? "AC POWER" : "BATTERY";
        DashPowerPillIcon.Data = Geometry.Parse(online
            ? "M16,7V3H14V7H10V3H8V7C8,10 9.79,11.4 11,11.83V16H13V11.83C14.21,11.4 16,10 16,7M10,18H14V22H10V18Z"
            : "M16.67,4H15V2H9V4H7.33A1.33,1.33 0 0,0 6,5.33V20.67C6,21.4 6.6,22 7.33,22H16.67A1.33,1.33 0 0,0 18,20.67V5.33C18,4.6 17.4,4 16.67,4Z");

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

        DashRampText.Text = vm.FanRampDown;
        DashCurveText.Text = vm.IsCurveModeEnabled ? "On" : "Off";

        DashChargeLimitText.Text = vm.ChargeLimit ? "80%" : "Off";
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

    // --- thermal chart ------------------------------------------------------------------------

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
