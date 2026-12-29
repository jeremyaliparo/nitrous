using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Nitrous.Diagnostics;
using Nitrous.Enums;
using Nitrous.Helpers;
using Nitrous.Localization;
using Nitrous.Managers;
using Nitrous.Ui.Charts;
using Nitrous.Ui.Theme;

using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using FontFamily = System.Windows.Media.FontFamily;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using MessageBox = System.Windows.MessageBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Nitrous.Ui;

public sealed partial class NitrousDashboard : Window
{
    private bool _isDialogOpen;
    private bool _isDiagnosticsExporting;
    private bool _isEcProbing;
    private readonly DispatcherTimer _profileSyncTimer;
    private readonly CpuPowerLimitsSection _cpuLimits;
    private PowerProfile? _lastSyncedPowerMode;
    private FanProfile? _lastSyncedFanMode;
    private RefreshMode? _lastSyncedRefreshMode;
    private int _lastSyncedRefreshHz;
    private bool? _lastSyncedSyncEnabled;
    private string _lastSyncedSyncSource = "";
    private KeyboardEffect? _lastSyncedGlobalEffect;
    private string _lastSyncedAreaStyle = "";
    private KeyboardEffect? _lastSyncedAreaEffect;

    private bool _gpuLimitsReading;
    private bool _gpuMuxReading;
    private bool _uiScaleLoading;
    private bool _dashboardOptionsLoading;
    private bool _appProfilesLoading;
    private List<AppProfileRule> _appRules = new();
    private sealed record RunningApp(string Executable, string Title);

    /// <summary>The effect lists as offered on this machine: a five-effect controller hides the last two.</summary>
    private (string Name, KeyboardEffect Effect)[] _keyboardEffects = KeyboardEffects;
    private (string Name, KeyboardEffect Effect)[] _dynamicEffects = DynamicEffects;

    public NitrousDashboard()
    {
        InitializeComponent();

        TemperatureSmoothPlot.HoverFrameTick += (_, _) => RefreshTemperatureHover(forceText: false);
        GpuPowerSmoothPlot.HoverFrameTick += (_, _) => RefreshGpuPowerHover(forceText: false);
        CpuClockSmoothPlot.HoverFrameTick += (_, _) => RefreshCpuClockHover(forceText: false);

        _cpuLimits = new CpuPowerLimitsSection(Dispatcher, new CpuPowerLimitsSection.Controls(
            CpuPowerLimitsCard,
            CpuPowerCapTitle,
            CpuPowerCapSlider,
            CpuPowerCapValueText,
            CpuPowerCapFloorText,
            CpuPowerCapCeilingText,
            CpuPowerCapBurstRow,
            CpuPowerCapBurstTitle,
            CpuPowerCapBurstSlider,
            CpuPowerCapBurstValueText,
            CpuPowerCapBurstFloorText,
            CpuPowerCapBurstCeilingText,
            CpuPowerCapTdcRow,
            CpuPowerCapTdcSlider,
            CpuPowerCapTdcValueText,
            CpuPowerCapTdcFloorText,
            CpuPowerCapTdcCeilingText,
            CpuPowerLimitsText,
            CpuPowerCapStatus,
            CpuPowerCapStatusBox,
            CpuPowerLimitsCaption,
            CpuPowerCapApplyButton,
            CpuPowerCapResetButton,
            CpuPowerCapHint,
            CpuPowerCapBurstHint), showWhenUnsupported: false);

        ThemeManager.Changed += OnThemeChanged;
        Closed += (_, _) => ThemeManager.Changed -= OnThemeChanged;
        InitializeAppearanceCustomizations();
        BuildAppearanceSwatches();
        BuildFontChoices();
        BuildOsdColourSwatches();

        // Shown unless it has been turned off; read before the binding exists so the toggle cannot
        // write a default back over the saved choice.
        var showScrollbars = SettingsManager.Get("ShowScrollbars", 1) == 1;
        DataContext = new DashboardViewModel
        {
            ShowScrollbars = showScrollbars
        };
        if (DataContext is DashboardViewModel gpuVm) gpuVm.GpuTuningApplied += RefreshGpuThermalTarget;

        // The firmware polling and the service scans start after the first frame, not while the
        // window is still being built.
        ContentRendered += (_, _) =>
        {
            if (_fadeInPending)
            {
                _fadeInPending = false;
                var targetAlpha = (byte)Math.Clamp(Math.Round(_savedWindowOpacity * 255.0), 0.0, 255.0);
                _windowFade.Start(
                    0,
                    targetAlpha,
                    showing: true,
                    alpha => Opacity = alpha / 255.0,
                    () => Opacity = _savedWindowOpacity);
            }

            (DataContext as DashboardViewModel)?.Start();
        };
        ApplyScrollbarMode(showScrollbars);
        Loaded += (_, _) =>
        {
            ApplyScrollbarMode(SettingsManager.Get("ShowScrollbars", 1) == 1);
            MoveBottomNavIndicator(animate: false);
        };
        Closing += OnCompactClosing;
        BottomNavGrid.SizeChanged += (_, _) => MoveBottomNavIndicator(animate: false);
        InitializeAppProfiles();
        InitializeCompactScenes();

        _setupTabLoading = true;
        SelectSetupTab(SettingsManager.Get("SetupTab", "Power"));
        _setupTabLoading = false;

        // The tray process owns the global hotkey and writes the active profile to
        // settings. Poll that cross-process state so the dashboard follows hotkey,
        // auto-switch, and AC/DC changes without being reopened.
        _profileSyncTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _profileSyncTimer.Tick += (_, _) => SyncProfileFromSettings();
        _profileSyncTimer.Start();

        DashVersionText.Text = GpuVersionText.Text = KeyboardVersionText.Text = SettingsVersionText.Text = ScenesVersionText.Text =
            Loc.F("Nitrous {0}", UpdateManager.CurrentVersion);

        AboutVersionText.Text = Loc.F("Nitrous {0}", UpdateManager.CurrentVersion);
        AboutBuildText.Text = string.IsNullOrEmpty(AppVersion.Commit) ? string.Empty : Loc.F("Build {0}", AppVersion.Commit);

        _autoOffRearmTimer.Tick += (_, _) => RearmKeyboardAutoOff();
        _fnBrightnessTimer.Tick += (_, _) => FlushFnBrightness();

        InitializeKeyboardLighting();
        InitializeStickyKeys();
        InitializeWindowsKeyLock();
        var windowsKeyLockSignal = WindowsKeyLockChangeSignal.CreateReceiver();
        _windowsKeyLockSignal = windowsKeyLockSignal;
        _windowsKeyLockWait = ThreadPool.RegisterWaitForSingleObject(windowsKeyLockSignal, (_, _) =>
        {
            try { Dispatcher.BeginInvoke(new Action(RefreshWindowsKeyLock)); }
            catch (InvalidOperationException) { }
            catch (TaskCanceledException) { }
        }, null, Timeout.Infinite, executeOnlyOnce: false);
        InitializeUsbCharging();
        InitializeLcdOverdrive();
        InitializeBootLogo();
        InitializeTrueHarmony();
        InitializeMicrophone();

        // This window is the compact mode, so the tray opens the card again next time.
        DashboardModes.Set(false);

        _keepAwakeLoading = true;
        BtnKeepAwake.IsChecked = SettingsManager.Get("KeepAwake", 0) == 1;
        _keepAwakeLoading = false;

        // A cap saved by an older build's single-value model belongs to the active profile now; the
        // ceiling that bounds it is learned per profile and power source when the card refreshes.
        CpuPowerCap.MigrateLegacyCap(ActiveProfile());
        var initialPowerMode = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);
        _cpuLimits.Prepare(initialPowerMode);
        RefreshGpuThermalTarget();
        _cpuLimits.Refresh(initialPowerMode);
        InitializeCoolBoost();

        if (DataContext is DashboardViewModel batteryVm)
            _ = batteryVm.LoadBatteryHealthAsync();

        System.Threading.Tasks.Task.Run(() =>
        {
            var modelName = SystemInfoManager.GetSystemModel();

            // Reads as a title rather than a bare asset tag: "The Nitro AN16S-61". A machine whose
            // model cannot be read keeps the neutral placeholder instead of "The Unknown System".
            var unknownModel = string.Equals(modelName, "Unknown System", StringComparison.OrdinalIgnoreCase);
            var title = string.IsNullOrWhiteSpace(modelName) || unknownModel
                ? (unknownModel ? Loc.T("Unknown System") : modelName)
                : Loc.F("The {0}", modelName);

            Dispatcher.InvokeAsync(() => SystemModelText.Text = title);
        });

        SystemEvents.PowerModeChanged += OnPowerStateChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        StateChanged += Window_StateChanged;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        // A monitor was added, removed, or rearranged. Let the compositor settle, then make
        // sure the saved position still has a reachable title bar and the monitor list matches
        // what is attached now.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            EnsureWindowVisible();
            if (WindowState != WindowState.Minimized && DisplaySection.Visibility == Visibility.Visible)
                SyncRefreshControls();
        }));
    }

    private void OnPowerStateChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode is not (PowerModes.StatusChange or PowerModes.Resume)) return;

        if (e.Mode == PowerModes.Resume && DataContext is DashboardViewModel resumeVm)
            resumeVm.ResetCpuPowerSampler();

        // Two passes: the first keeps the window current straight after wake, the second lands after the
        // tray has re-applied its hardware state (6 s settle plus its own 1.5 s), because reading before
        // that shows the firmware's value and then the cap appears later with no visible reason.
        foreach (var delay in new[] { 5500, 11000 })
        {
            System.Threading.Tasks.Task.Delay(delay).ContinueWith(_ =>
            {
                if (Dispatcher.HasShutdownStarted) return;
                Dispatcher.InvokeAsync(() =>
                {
                    RefreshDashboardState();
                    _cpuLimits.Refresh(ActiveProfile(), force: true);
                });
            });
        }
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (DataContext is not DashboardViewModel vm) return;

        // The dashboard is a transient UI process; stop hammering WMI/NVML when minimized.
        vm.SetTelemetryEnabled(WindowState != WindowState.Minimized && IsVisible);
        UpdateGpuTelemetryScope();

        // A hotkey may have changed the profile while the window was minimized.
        if (WindowState != WindowState.Minimized && IsVisible)
            RefreshDashboardState();
    }

    private void SyncProfileFromSettings()
    {
        if (!IsVisible || WindowState == WindowState.Minimized || DataContext is not DashboardViewModel)
            return;

        if (SettingsPage.Visibility == Visibility.Visible && SetupPowerTab.IsChecked == true &&
            ++_calibrationTick >= 40)
        {
            _calibrationTick = 0;
            RefreshBatteryCalibration();
        }
        // The tray, a hotkey or another process may have asked for (or released) WhisperMode
        // without changing the mode, fan or refresh. That request is a registry flag, so follow
        // it every tick rather than only when one of the other values moves. The label only ever
        // claims On in Quiet or Eco: a stale request must not follow a mode that is neither.
        var activeMode = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);
        var whisperActive = WhisperMode.IsActiveFor(activeMode);
        if (DataContext is DashboardViewModel whisperVm && whisperVm.WhisperModeActive != whisperActive)
            whisperVm.WhisperModeActive = whisperActive;

        if (DataContext is DashboardViewModel chargeVm) chargeVm.SyncChargeOnceFromSettings();

        SyncMonitorOverlayToggle();

        UpdateAppProfileActiveText();
        var previousActiveScene = _lastActiveSceneId;
        UpdateActiveSceneRow();
        if (!string.Equals(previousActiveScene, _lastActiveSceneId, StringComparison.Ordinal) && _activeNavIndex == 3)
            RefreshCompactScenes();

        // The input level can be moved by another program; the mic card is where that shows up.
        RefreshMicrophone();

        var activeFan = Enum.TryParse(SettingsManager.Get("LastFanMode", "Auto"), out FanProfile fan)
            ? fan
            : FanProfile.Auto;
        var activeRefresh = DisplayManager.GetMode();

        SyncLightingFromSettings();

        var modeChanged = activeMode != _lastSyncedPowerMode;

        if (!modeChanged &&
            activeFan == _lastSyncedFanMode &&
            activeRefresh == _lastSyncedRefreshMode &&
            DisplayManager.GetCurrentRefreshRate() == _lastSyncedRefreshHz)
            return;

        _cpuLimits.Refresh(activeMode);

        // The GPU's limit cards show driver state, not the saved setting, so a mode change while the page
        // is open has to refresh them - after the tray has had time to re-assert the new profile's values.
        if (modeChanged && _activeNavIndex == 1)
        {
            RefreshGpuThermalTarget();
            _ = Task.Delay(2200).ContinueWith(_ =>
            {
                if (!Dispatcher.HasShutdownStarted) Dispatcher.InvokeAsync(RefreshGpuThermalTarget);
            });
        }

        RefreshDashboardState();
    }

    /// <summary>
    /// Follows sync and effect changes made by the tray hotkeys. The UI is updated without applying
    /// or saving anything; the tray already did the hardware write.
    /// </summary>
    private string _lastActiveSceneId = "";

    /// <summary>
    /// The DASH row that names the applied scene. "Active" means applied in this session, the same
    /// rule the tray uses, so a restart leaves the row hidden instead of naming a scene that is not
    /// in force.
    /// </summary>
    private void UpdateActiveSceneRow()
    {
        var id = SceneStore.ActiveId;
        if (!string.Equals(id, _lastActiveSceneId, StringComparison.Ordinal))
        {
            _lastActiveSceneId = id;
            DashActiveSceneName.Text = id.Length == 0
                ? ""
                : SceneStore.Load().FirstOrDefault(scene => scene.Id == id)?.Name ?? "";
        }

        var hasScene = !string.IsNullOrEmpty(DashActiveSceneName.Text);
        DashActiveSceneName.Visibility = hasScene ? Visibility.Visible : Visibility.Collapsed;

        // The separator only reads well between the scene and the Whisper label.
        var whisper = DataContext is DashboardViewModel vm && vm.WhisperModeActive;
        DashActiveSceneSeparator.Visibility = hasScene && whisper
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void SyncLightingFromSettings()
    {
        if (!IsVisible || WindowState == WindowState.Minimized || DataContext is not DashboardViewModel)
            return;

        var enabled = SettingsManager.Get("KbSyncEnabled", 0) == 1;
        var source = SettingsManager.Get("KbSyncSource", LightingSync.SourceScreen);
        var globalEffect = AcerKeyboard.ParseEffect(SettingsManager.Get("KbGlobal_Effect", "Static"));
        var areaStyle = SettingsManager.Get("KbStyle", "Static");
        var areaEffect = AcerKeyboard.ParseEffect(SettingsManager.Get("KbEffect", "Breathing"));

        var changed = _lastSyncedSyncEnabled != enabled
            || !string.Equals(_lastSyncedSyncSource, source, StringComparison.Ordinal)
            || _lastSyncedGlobalEffect != globalEffect
            || !string.Equals(_lastSyncedAreaStyle, areaStyle, StringComparison.OrdinalIgnoreCase)
            || _lastSyncedAreaEffect != areaEffect;

        _lastSyncedSyncEnabled = enabled;
        _lastSyncedSyncSource = source;
        _lastSyncedGlobalEffect = globalEffect;
        _lastSyncedAreaStyle = areaStyle;
        _lastSyncedAreaEffect = areaEffect;

        if (!changed) return;

        _syncToggleUpdating = true;
        try
        {
            _syncEnabled = enabled;
            _syncSource = source;
            TogScreenSync.IsChecked = enabled &&
                string.Equals(source, LightingSync.SourceScreen, StringComparison.OrdinalIgnoreCase);
            TogSoundSync.IsChecked = enabled &&
                string.Equals(source, LightingSync.SourceSound, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            _syncToggleUpdating = false;
        }

        var wasLoading = _keyboardLoading;
        _keyboardLoading = true;
        try
        {
            var globalIndex = Array.FindIndex(_keyboardEffects, item => item.Effect == globalEffect);
            if (globalIndex >= 0 && GlobalEffectBox.SelectedIndex != globalIndex)
                GlobalEffectBox.SelectedIndex = globalIndex;
            _globalEffect = globalEffect;

            var areaIndex = Array.FindIndex(_dynamicEffects, item => item.Effect == areaEffect);
            if (areaIndex >= 0 && KeyboardEffectBox.SelectedIndex != areaIndex)
                KeyboardEffectBox.SelectedIndex = areaIndex;
            _keyboardEffect = areaEffect;

            if (string.Equals(areaStyle, "Dynamic", StringComparison.OrdinalIgnoreCase))
                KbDynamicTab.IsChecked = true;
            else
                KbStaticTab.IsChecked = true;
        }
        finally
        {
            _keyboardLoading = wasLoading;
        }

        if (_keyboardBrightnessAvailable)
        {
            _brightnessSyncUpdating = true;
            try
            {
                TogBrightnessSync.IsChecked = enabled &&
                    string.Equals(source, LightingSync.SourceSound, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                _brightnessSyncUpdating = false;
            }

            UpdateBrightnessSyncUi();
        }

        UpdateLightingInteractivity();
    }

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) DragMove();
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

    private async void ChargeOnce_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is DashboardViewModel vm) await vm.ToggleChargeOnceAsync();
    }

    private double _temperatureHoverX = double.NaN;

    /// <summary>
    /// Live monotone-cubic hover readout. Dots glide on every animated frame while the text
    /// throttles to 100 ms when the pointer rests (Argus ReadoutClock).
    /// </summary>
    private void TemperaturePlot_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _temperatureHoverX = e.GetPosition(TemperaturePlot).X;
        TemperatureSmoothPlot.IsHoverActive = true;
        RefreshTemperatureHover(forceText: true);
    }

    private void RefreshTemperatureHover(bool forceText)
    {
        if (DataContext is not DashboardViewModel || double.IsNaN(_temperatureHoverX) ||
            !TemperatureSmoothPlot.TryEvaluateHover(_temperatureHoverX, forceText, out var eval))
        {
            TemperatureHoverLine.Visibility = Visibility.Collapsed;
            TemperatureHoverCpuDot.Visibility = Visibility.Collapsed;
            TemperatureHoverGpuDot.Visibility = Visibility.Collapsed;
            TemperatureHoverChip.Visibility = Visibility.Collapsed;
            return;
        }

        TemperatureHoverLine.X1 = eval.ColumnX;
        TemperatureHoverLine.X2 = eval.ColumnX;
        TemperatureHoverLine.Visibility = Visibility.Visible;

        if (eval.Primary.HasValue)
        {
            Canvas.SetLeft(TemperatureHoverCpuDot, eval.ColumnX - 3.5);
            Canvas.SetTop(TemperatureHoverCpuDot, eval.Primary.ScreenY - 3.0);
        }
        TemperatureHoverCpuDot.Visibility = eval.Primary.HasValue ? Visibility.Visible : Visibility.Collapsed;

        if (eval.Secondary.HasValue)
        {
            Canvas.SetLeft(TemperatureHoverGpuDot, eval.ColumnX - 3.5);
            Canvas.SetTop(TemperatureHoverGpuDot, eval.Secondary.ScreenY - 3.0);
        }
        TemperatureHoverGpuDot.Visibility = eval.Secondary.HasValue ? Visibility.Visible : Visibility.Collapsed;

        if (!eval.RefreshText && TemperatureHoverChip.Visibility == Visibility.Visible)
            return;

        var seconds = Math.Max(0, (int)Math.Round(eval.AgeSeconds));
        var when = seconds < 60 ? Loc.F("-{0} s", seconds) : Loc.F("-{0}:{1:00}", seconds / 60, seconds % 60);

        var text = eval.Primary.HasValue
            ? Loc.F("{0} \u00b7 CPU {1}", when, TemperatureDisplay.Short((int)Math.Round(eval.Primary.Value)))
            : when;
        if (eval.Secondary.HasValue)
            text += Loc.F(" \u00b7 GPU {0}", TemperatureDisplay.Short((int)Math.Round(eval.Secondary.Value)));

        TemperatureHoverText.Text = text;
        TemperatureHoverChip.Visibility = Visibility.Visible;
        PositionTemperatureHoverChip(eval.ColumnX);
    }

    /// <summary>
    /// Puts the readout inside the plot on the half the pointer is not on, so it never covers the
    /// dashed line or its dots. The chip is part of the fixed 50 px chart and the stats block below
    /// it is never touched, so hovering cannot change the card's height.
    /// </summary>
    private void PositionTemperatureHoverChip(double column)
    {
        TemperatureHoverChip.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = TemperatureHoverChip.DesiredSize;
        var width = TemperaturePlot.ActualWidth > 0 ? TemperaturePlot.ActualWidth : 288;

        var left = column < width / 2 ? width - size.Width - 2 : 2;
        Canvas.SetLeft(TemperatureHoverChip, Math.Max(0, left));
        Canvas.SetTop(TemperatureHoverChip, 0);
    }

    private void TemperaturePlot_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e) => ClearTemperatureHover();

    private void ClearTemperatureHover()
    {
        _temperatureHoverX = double.NaN;
        TemperatureSmoothPlot.IsHoverActive = false;
        TemperatureSmoothPlot.ResetHoverThrottle();
        TemperatureHoverLine.Visibility = Visibility.Collapsed;
        TemperatureHoverCpuDot.Visibility = Visibility.Collapsed;
        TemperatureHoverGpuDot.Visibility = Visibility.Collapsed;
        TemperatureHoverChip.Visibility = Visibility.Collapsed;
    }

    /// <summary>Capture-only: a capture has no mouse, so the readout is placed by fraction of width.</summary>
    internal void ShowTemperatureHoverForCapture(double fraction)
    {
        var width = TemperaturePlot.ActualWidth > 0 ? TemperaturePlot.ActualWidth : 288;
        _temperatureHoverX = Math.Clamp(fraction, 0, 1) * width;
        RefreshTemperatureHover(forceText: true);
    }

    private double _gpuHoverX = double.NaN;

    private void GpuPowerPlot_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _gpuHoverX = e.GetPosition(GpuPowerPlot).X;
        GpuPowerSmoothPlot.IsHoverActive = true;
        RefreshGpuPowerHover(forceText: true);
    }

    private void RefreshGpuPowerHover(bool forceText)
    {
        if (DataContext is not DashboardViewModel || double.IsNaN(_gpuHoverX) ||
            !GpuPowerSmoothPlot.TryEvaluateHover(_gpuHoverX, forceText, out var eval) ||
            !eval.Primary.HasValue)
        {
            GpuPowerHoverLine.Visibility = Visibility.Collapsed;
            GpuPowerHoverDot.Visibility = Visibility.Collapsed;
            GpuPowerHoverText.Visibility = Visibility.Collapsed;
            GpuPowerValuePanel.Visibility = Visibility.Visible;
            return;
        }

        GpuPowerHoverLine.X1 = eval.ColumnX;
        GpuPowerHoverLine.X2 = eval.ColumnX;
        GpuPowerHoverLine.Visibility = Visibility.Visible;

        Canvas.SetLeft(GpuPowerHoverDot, eval.ColumnX - 3.5);
        Canvas.SetTop(GpuPowerHoverDot, eval.Primary.ScreenY - 3.0);
        GpuPowerHoverDot.Visibility = Visibility.Visible;

        if (!eval.RefreshText && GpuPowerHoverText.Visibility == Visibility.Visible)
            return;

        var seconds = Math.Max(0, (int)Math.Round(eval.AgeSeconds));
        var when = seconds < 60 ? Loc.F("-{0} s", seconds) : Loc.F("-{0}:{1:00}", seconds / 60, seconds % 60);

        GpuPowerHoverText.Text = Loc.F("{0} \u00b7 {1:0.0} W", when, eval.Primary.Value);
        GpuPowerHoverText.Visibility = Visibility.Visible;
        GpuPowerValuePanel.Visibility = Visibility.Collapsed;
    }

    private void GpuPowerPlot_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e) =>
        ClearGpuPowerHover();

    private void ClearGpuPowerHover()
    {
        _gpuHoverX = double.NaN;
        GpuPowerSmoothPlot.IsHoverActive = false;
        GpuPowerSmoothPlot.ResetHoverThrottle();
        GpuPowerHoverLine.Visibility = Visibility.Collapsed;
        GpuPowerHoverDot.Visibility = Visibility.Collapsed;
        GpuPowerHoverText.Visibility = Visibility.Collapsed;
        GpuPowerValuePanel.Visibility = Visibility.Visible;
    }

    // --- processor clock chart ----------------------------------------------------------------

    private double _cpuHoverX = double.NaN;

    private void CpuClockPlot_SizeChanged(object sender, SizeChangedEventArgs e) =>
        (DataContext as DashboardViewModel)?.SetCpuChartSize(e.NewSize.Width, e.NewSize.Height);

    private void CpuClockPlot_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _cpuHoverX = e.GetPosition(CpuClockPlot).X;
        CpuClockSmoothPlot.IsHoverActive = true;
        RefreshCpuClockHover(forceText: true);
    }

    private void RefreshCpuClockHover(bool forceText)
    {
        if (DataContext is not DashboardViewModel vm || double.IsNaN(_cpuHoverX) ||
            !CpuClockSmoothPlot.TryEvaluateHover(_cpuHoverX, forceText, out var eval))
        {
            CpuClockHoverLine.Visibility = Visibility.Collapsed;
            CpuClockHoverDot.Visibility = Visibility.Collapsed;
            CpuPowerHoverDot.Visibility = Visibility.Collapsed;
            CpuClockHoverChip.Visibility = Visibility.Collapsed;
            return;
        }

        CpuClockHoverLine.X1 = eval.ColumnX;
        CpuClockHoverLine.X2 = eval.ColumnX;
        CpuClockHoverLine.Visibility = Visibility.Visible;

        if (eval.Primary.HasValue)
        {
            Canvas.SetLeft(CpuClockHoverDot, eval.ColumnX - 3.5);
            Canvas.SetTop(CpuClockHoverDot, eval.Primary.ScreenY - 3.0);
        }
        CpuClockHoverDot.Visibility = eval.Primary.HasValue ? Visibility.Visible : Visibility.Collapsed;

        if (eval.Secondary.HasValue)
        {
            Canvas.SetLeft(CpuPowerHoverDot, eval.ColumnX - 3.5);
            Canvas.SetTop(CpuPowerHoverDot, eval.Secondary.ScreenY - 3.0);
        }
        CpuPowerHoverDot.Visibility = eval.Secondary.HasValue ? Visibility.Visible : Visibility.Collapsed;

        if (!eval.RefreshText && CpuClockHoverChip.Visibility == Visibility.Visible)
            return;

        var seconds = Math.Max(0, (int)Math.Round(eval.AgeSeconds));
        var when = seconds < 60 ? Loc.F("-{0} s", seconds) : Loc.F("-{0}:{1:00}", seconds / 60, seconds % 60);

        var nearest = FindNearestCpuSample(vm.CpuClockSamples, eval.TimeMs);
        var mhz = eval.Primary.HasValue ? eval.Primary.Value : (nearest?.Mhz ?? 0);
        var watts = eval.Secondary.HasValue ? eval.Secondary.Value : (nearest?.Watts ?? 0);

        var text = nearest is { } s
            ? Loc.F("{0} \u00b7 {1:0.00} GHz \u00b7 {2}%", when, mhz / 1000.0, s.Usage)
            : Loc.F("{0} \u00b7 {1:0.00} GHz", when, mhz / 1000.0);
        if (watts > 0) text = Loc.F("{0} \u00b7 {1:0.0} W", text, watts);
        if (nearest is { Temp: > 0 } withTemp) text += Loc.F(" \u00b7 {0}", TemperatureDisplay.Short(withTemp.Temp));
        CpuClockHoverText.Text = text;

        CpuClockHoverChip.Visibility = Visibility.Visible;
        CpuClockHoverChip.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = CpuClockHoverChip.DesiredSize;
        var width = CpuClockPlot.ActualWidth > 0 ? CpuClockPlot.ActualWidth : 288;
        var left = eval.ColumnX < width / 2 ? width - size.Width - 2 : 2;
        Canvas.SetLeft(CpuClockHoverChip, Math.Max(0, left));
        Canvas.SetTop(CpuClockHoverChip, 0);
    }

    private static DashboardViewModel.CpuClockPoint? FindNearestCpuSample(
        IReadOnlyList<DashboardViewModel.CpuClockPoint> samples, double timeMs)
    {
        if (samples.Count == 0) return null;

        var lo = 0;
        var hi = samples.Count - 1;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (ChartPlotSnapshot.ToChartMs(samples[mid].At) < timeMs) lo = mid + 1;
            else hi = mid;
        }

        if (lo > 0 &&
            Math.Abs(ChartPlotSnapshot.ToChartMs(samples[lo - 1].At) - timeMs) <
            Math.Abs(ChartPlotSnapshot.ToChartMs(samples[lo].At) - timeMs))
            lo--;

        return samples[lo];
    }

    private void CpuClockPlot_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e) =>
        ClearCpuClockHover();

    private void ClearCpuClockHover()
    {
        _cpuHoverX = double.NaN;
        CpuClockSmoothPlot.IsHoverActive = false;
        CpuClockSmoothPlot.ResetHoverThrottle();
        CpuClockHoverLine.Visibility = Visibility.Collapsed;
        CpuClockHoverDot.Visibility = Visibility.Collapsed;
        CpuPowerHoverDot.Visibility = Visibility.Collapsed;
        CpuClockHoverChip.Visibility = Visibility.Collapsed;
    }

    /// <summary>Capture-only: place the power readout by fraction of the plot width.</summary>
    internal void ShowGpuPowerHoverForCapture(double fraction)
    {
        var width = GpuPowerPlot.ActualWidth > 0 ? GpuPowerPlot.ActualWidth : 288;
        _gpuHoverX = Math.Clamp(fraction, 0, 1) * width;
        RefreshGpuPowerHover(forceText: true);
    }

    /// <summary>Capture-only: render the sleeping state the hardware cannot be asked to enter.</summary>
    internal void ShowGpuAsleepForCapture()
    {
        if (DataContext is DashboardViewModel vm)
        {
            vm.GpuAsleep = true;
            vm.GpuStateText = Loc.T("Asleep \u00b7 D3");
        }
    }

    /// <summary>
    /// Capture-only: the two MUX states. A capture runs without the elevation the WMI read needs, and
    /// a DDS machine hides the card by design, so the layouts are rendered from the same state the
    /// real read produces.
    /// </summary>
    internal void ShowGpuMuxPreviewForCapture(bool dds)
    {
        if (DataContext is not DashboardViewModel vm) return;

        vm.LoadGpuMux(
            dds
                ? new GpuMuxState(Mask: 7, Mode: (byte)GpuMuxMode.Automatic)
                : new GpuMuxState(Mask: 3, Mode: (byte)GpuMuxMode.Hybrid),
            ddsSupported: dds);

        UpdateLayout();
        (dds ? GpuDdsCard : GpuMuxCard).BringIntoView();
    }

    private int _activeNavIndex;

    /// <summary>
    /// Switches to a page by name for <see cref="UiCapture"/>. Kept on the window rather than made
    /// public API because it is only for offscreen rendering. A Lighting name may also carry
    /// "area", "logo" or "dynamic" to open those tabs, so each half of the page can be rendered
    /// without clicking through it. Any page name may end in "-bottom" to render its lower half.
    /// </summary>
    internal void SelectPageForCapture(string page)
    {
        // Captures are headless; a modal capability question would block the render.
        _captureMode = true;

        // On AMD the card shows the real PPT/EDC/TDC limits (or the install-needed state when the
        // driver is absent), so only Intel needs a preview: "setup-limits" previews the not-installed
        // state and "setup-limits-card" fills the card with representative PL1/PL2 numbers for the
        // site shot. On AMD "setup-limits-card" leaves the normal real card.
        var requested = page?.ToLowerInvariant() ?? string.Empty;
        if (requested.Contains("limits-card"))
        {
            if (!PawnIo.HasAmdCpu) _cpuLimits.ShowIntelPreview();
        }
        else if (requested.Contains("limits")) _cpuLimits.ShowInstallNeeded();

        var key = requested;

        // Renders the three-tab navigation a model without a lighting controller would get.
        if (key.Contains("nolight"))
        {
            _keyboardAvailable = false;
            NavKeyboardBtn.Visibility = Visibility.Collapsed;
            NavKeyboardColumn.Width = new GridLength(0);
            SetActiveNav(0);
            return;
        }

        var bottom = key.EndsWith("-bottom", StringComparison.Ordinal);
        if (bottom) key = key[..^"-bottom".Length];

        if (key.StartsWith("setup", StringComparison.Ordinal))
        {
            SelectSetupTab(
                key.Contains("system") ? "System"
                : key.Contains("keys") || key.Contains("keyboard") || key.Contains("hotkey") ? "Keyboard"
                : key.Contains("sound") || key.Contains("mic") ? "Sound"
                : key.Contains("appearance") || key.Contains("theme") || key.Contains("language") ? "Appearance"
                : key.Contains("about") ? "About"
                : "Power");
        }

        var index = key switch
        {
            _ when key.StartsWith("gpu", StringComparison.Ordinal) => 1,
            "kb" or "keyboard" => 2,
            _ when key.StartsWith("scenes", StringComparison.Ordinal) => 3,
            "setup" or "settings" or "setup-hotkeys" or "setup-limits" => 4,
            _ => 0
        };

        // Any setup-<category> token is the SETUP page; the category decides which tab.
        if (key.StartsWith("setup", StringComparison.Ordinal)) index = 4;

        // "lighting-area", "lighting-logo", "lighting-area-dynamic" all open the same page.
        if (key.StartsWith("lighting", StringComparison.Ordinal)) index = 2;

        // The CPU tuning moved to the Silicon page's Processor tab; the Intel-card capture token
        // ("setup-limits-card") follows it.
        var processorTab = key.Contains("processor") || key.Contains("cpu") || key.Contains("limits");
        if (processorTab) index = 1;

        SetActiveNav(index);

        if (processorTab) SiliconProcessorTab.IsChecked = true;

        // "scenes-editor" opens the editor on the first scene, for the site shot.
        if (key.Contains("editor"))
        {
            UpdateLayout();
            OpenCompactSceneEditor(_compactScenes.FirstOrDefault() ?? new Scene { Name = "Gaming" });
            CompactSceneEditor.BringIntoView();
        }

        if (key == "gpu-thermal")
        {
            UpdateLayout();
            RefreshGpuThermalTarget();
            GpuThermalSlider.BringIntoView();
        }

        if (key == "gpu-clock")
        {
            UpdateLayout();
            RefreshGpuThermalTarget();
            GpuClockLimitSlider.BringIntoView();
        }

        if (key == "setup-hotkeys")
        {
            UpdateLayout();
            TxtHkCycle.BringIntoView();
        }

        if (requested.Contains("limits-card"))
        {
            // The pinned tabs sit outside the scroller, so scrolling the card to the top of the
            // viewport - not merely into view - is what puts both sliders in the frame.
            UpdateLayout();
            if (GpuScroller.Content is FrameworkElement content)
            {
                var top = CpuPowerLimitsCard.TransformToAncestor(content)
                    .Transform(new System.Windows.Point(0, 0)).Y;
                GpuScroller.ScrollToVerticalOffset(Math.Max(0, top - 8));
            }
        }

        if (key.StartsWith("lighting", StringComparison.Ordinal))
        {
            if (key.Contains("area")) LightingAreaTab.IsChecked = true;
            if (key.Contains("global")) LightingGlobalTab.IsChecked = true;
            if (key.Contains("logo")) AreaLogoTab.IsChecked = true;
            if (key.Contains("dynamic")) KbDynamicTab.IsChecked = true;
            if (key.Contains("static")) KbStaticTab.IsChecked = true;

            // Renders the single-colour keyboard layout that SMBIOS hosts report; this machine
            // reports four zones, so it cannot be reached without forcing it.
            if (key.Contains("single"))
            {
                _keyboardZoned = false;
                UpdateZoneInteractivity();
            }
        }

        if (bottom)
        {
            // The scroll extent only exists after a layout pass, and the settle timer runs after it.
            UpdateLayout();
            var scroller = index switch
            {
                1 => GpuScroller,
                2 => KeyboardPage,
                3 => ScenesPage,
                4 => SettingsScroller,
                _ => DashPage
            };
            scroller.ScrollToEnd();
        }

        if (requested.Contains("theme-overlay"))
        {
            UpdateLayout();
            if (SettingsScroller.Content is FrameworkElement content)
            {
                var top = HardwareOverlayCard.TransformToAncestor(content)
                    .Transform(new System.Windows.Point(0, 0)).Y;
                SettingsScroller.ScrollToVerticalOffset(Math.Max(0, top - 8));
            }
        }

        if (requested.Contains("setup-language") || requested.Contains("language"))
        {
            UpdateLayout();
            if (SettingsScroller.Content is FrameworkElement content)
            {
                var top = LanguageBox.TransformToAncestor(content)
                    .Transform(new System.Windows.Point(0, 0)).Y;
                SettingsScroller.ScrollToVerticalOffset(Math.Max(0, top - 72));
            }
        }
    }

    private bool _navInitialized;
    private bool _bottomNavPlaced;
    private bool? _compactPillOnline;
    private int _lastSetupTabIndex = -1;
    private int _lastSiliconTabIndex = -1;
    private readonly WindowFadeController _windowFade = new();
    private double _savedWindowOpacity = 1.0;
    private bool _fadeInPending;
    private bool _closeFadeActive;
    private bool _closeFadeDone;

    private void SetActiveNav(int index)
    {
        var previous = _activeNavIndex;
        _activeNavIndex = index;

        var pages = new UIElement[] { DashPage, GpuPage, KeyboardPage, ScenesPage, SettingsPage };

        for (var i = 0; i < pages.Length; i++)
            pages[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;

        if (_navInitialized && !_captureMode && index != previous)
            UiTransitions.SlideX(pages[index], index > previous ? 14 : -14, 160);
        _navInitialized = true;

        ApplyNavColours();
        MoveBottomNavIndicator(animate: _bottomNavPlaced && !_captureMode && index != previous);

        UpdateGpuTelemetryScope();

        // Entering the GPU page should show live values immediately rather than the previous
        // page's last snapshot.
        if (index == 1 && DataContext is DashboardViewModel vm)
        {
            vm.RefreshGpuOffsets();

            // Opening the GPU page is what makes the thermal card readable: reading the policy is what
            // would wake a sleeping GPU, so it is only read once the page that needs it is shown.
            RefreshGpuThermalTarget();
            RefreshGpuMux();
        }

        // The LIGHT page is where the Fn hint belongs; read the EC only when it is shown.
        if (index == 2)
            SyncFnBrightnessHint();

        // First visit to Lighting on a model whose lid logo has never been confirmed: settle it
        // before any more writes are sent to device 0x83.
        if (index == 3) RefreshCompactScenes();

        if (index == 2 && !_keyboardLoading && !_captureMode && _keyboardAvailable &&
            AcerKeyboard.IsAvailable() && LogoAvailability < 0)
            Dispatcher.BeginInvoke(new Action(RunLogoCheck), DispatcherPriority.Background);
    }

    /// <summary>
    /// Separated from <see cref="SetActiveNav"/> so a theme change can repaint the rail without
    /// re-running the page-entry side effects.
    /// </summary>
    private void ApplyNavColours()
    {
        var icons = new Shape[] { NavDashIcon, NavGpuIcon, NavKeyboardIcon, NavScenesIcon, NavSetIcon };
        var labels = new TextBlock[] { NavDashText, NavGpuText, NavKeyboardText, NavScenesText, NavSetText };

        // Resolved from the palette rather than hard-coded so the rail follows the accent.
        var activeBrush = (Brush)FindResource("AccentBrush");
        var inactiveBrush = (Brush)FindResource("TextMutedBrush");

        for (var i = 0; i < icons.Length; i++)
        {
            var brush = i == _activeNavIndex ? activeBrush : inactiveBrush;
            icons[i].Fill = brush;
            labels[i].Foreground = brush;
        }
    }

    private void MoveBottomNavIndicator(bool animate)
    {
        if (BottomNavGrid is null || BottomNavIndicator is null || BottomNavIndicatorShift is null)
            return;

        var buttons = new[] { NavDashBtn, NavGpuBtn, NavKeyboardBtn, NavScenesBtn, NavSetBtn };
        if (_activeNavIndex < 0 || _activeNavIndex >= buttons.Length)
            return;

        var button = buttons[_activeNavIndex];
        if (!BottomNavGrid.IsLoaded || !button.IsVisible || button.ActualWidth < 1.0)
        {
            BottomNavIndicator.Visibility = Visibility.Collapsed;
            return;
        }

        System.Windows.Point origin;
        try
        {
            origin = button.TranslatePoint(new System.Windows.Point(0, 0), BottomNavGrid);
        }
        catch (InvalidOperationException)
        {
            return;
        }

        var inset = Math.Min(10.0, button.ActualWidth * 0.22);
        var targetX = origin.X + inset;
        var targetW = Math.Max(10.0, button.ActualWidth - (inset * 2.0));
        BottomNavIndicator.Visibility = Visibility.Visible;

        if (!animate || !_bottomNavPlaced || !UiTransitionSettings.EffectiveEnabled)
        {
            BottomNavIndicatorShift.BeginAnimation(TranslateTransform.XProperty, null);
            BottomNavIndicator.BeginAnimation(FrameworkElement.WidthProperty, null);
            BottomNavIndicatorShift.X = targetX;
            BottomNavIndicator.Width = targetW;
            _bottomNavPlaced = true;
            return;
        }

        BottomNavIndicatorShift.BeginAnimation(
            TranslateTransform.XProperty,
            new DoubleAnimation(BottomNavIndicatorShift.X, targetX, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = ArgusEase.Move
            });
        BottomNavIndicator.BeginAnimation(
            FrameworkElement.WidthProperty,
            new DoubleAnimation(BottomNavIndicator.Width, targetW, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = ArgusEase.Move
            });
    }

    /// <summary>
    /// Named combinations of the three palette choices. "Custom" is derived: the list shows it
    /// whenever the current accent, background and card match none of these.
    /// </summary>
    private static readonly (string Name, string Accent, ThemePalette.ThemeSurface Surface, ThemePalette.ThemeCard Card)[] DarkThemePresets =
    [
        ("Nitrous", "#B388FF", ThemePalette.ThemeSurface.Midnight, ThemePalette.ThemeCard.Default),
        ("Ice", "#2FD4E6", ThemePalette.ThemeSurface.Slate, ThemePalette.ThemeCard.Default),
        ("Ember", "#FF8A3D", ThemePalette.ThemeSurface.Graphite, ThemePalette.ThemeCard.Default),
        ("Mono", "#C8C8D0", ThemePalette.ThemeSurface.Black, ThemePalette.ThemeCard.Default)
    ];

    private static readonly (string Name, string Accent, ThemePalette.ThemeSurface Surface, ThemePalette.ThemeCard Card)[] LightThemePresets =
    [
        ("Daylight", "#B388FF", ThemePalette.ThemeSurface.Paper, ThemePalette.ThemeCard.Default),
        ("Frost", "#5B9DFF", ThemePalette.ThemeSurface.Cool, ThemePalette.ThemeCard.White),
        ("Sand", "#FFB020", ThemePalette.ThemeSurface.Warm, ThemePalette.ThemeCard.Default),
        ("Mono", "#C8C8D0", ThemePalette.ThemeSurface.White, ThemePalette.ThemeCard.White)
    ];

    private static (string Name, string Accent, ThemePalette.ThemeSurface Surface, ThemePalette.ThemeCard Card)[] ActivePresets =>
        ThemeManager.IsLight ? LightThemePresets : DarkThemePresets;

    /// <summary>
    /// Builds the accent row from the palette instead of hand-written XAML: the selected ring has
    /// to track a runtime value, and eight near-identical blocks are easy to get wrong by hand.
    /// </summary>
    private void BuildAppearanceSwatches()
    {
        AccentSwatchRow.Children.Clear();
        AccentSwatchRow.Children.Add(CreateSwatch(ThemeManager.Auto, Loc.T("Match the Windows accent"), null));

        foreach (var (name, hex) in ThemePalette.Choices)
            AccentSwatchRow.Children.Add(CreateSwatch(hex, name, ThemePalette.Parse(hex)));

        AccentSwatchRow.Children.Add(CreateCustomSwatch());

        RefreshAppearanceSelection();
    }

    /// <summary>
    /// "Pick any colour". A fixed spectrum rather than the current choice, because the row is only
    /// rebuilt on theme change; the selection ring and the rest of the window show what is in use.
    /// </summary>
    private Button CreateCustomSwatch()
    {
        var inner = new Border
        {
            Width = 22,
            Height = 22,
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
            }
        };

        var ring = new Border
        {
            Width = 28,
            Height = 28,
            BorderThickness = new Thickness(2),
            BorderBrush = Brushes.Transparent,
            Child = inner
        };

        // Resource references, not captured values: the swatches must follow the Square corners
        // toggle while the window is open, not only when they are created.
        inner.SetResourceReference(Border.CornerRadiusProperty, "ChipCornerRadius");
        ring.SetResourceReference(Border.CornerRadiusProperty, "SwatchRingCornerRadius");

        var button = new Button
        {
            Style = (Style)FindResource("AccentSwatchStyle"),
            Content = ring,
            Tag = CustomSwatchTag,
            ToolTip = Loc.T("Pick any colour"),
            Margin = new Thickness(0)
        };

        button.Click += (_, _) =>
        {
            using var dialog = CreateColourDialog(System.Drawing.Color.FromArgb(
                ThemeManager.Accent.R, ThemeManager.Accent.G, ThemeManager.Accent.B));

            try
            {
                if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

                var chosen = Color.FromRgb(dialog.Color.R, dialog.Color.G, dialog.Color.B);
                ThemeManager.Set(System.Windows.Application.Current, ThemePalette.Hex(chosen));
            }
            finally
            {
                RememberCustomColours(dialog);
            }
        };

        return button;
    }

    private const string CustomSwatchTag = "custom";

    private Button CreateSwatch(string choice, string tooltip, Color? colour)
    {
        var inner = new Border
        {
            Width = 22,
            Height = 22,
            Background = colour is null
                ? (Brush)FindResource("SurfaceRaisedBrush")
                : new SolidColorBrush(ThemeManager.DisplayAccent(choice))
        };

        if (colour is null)
        {
            // "Auto" has no colour of its own, so it shows a letter on a quiet outline.
            inner.BorderThickness = new Thickness(1);
            inner.BorderBrush = (Brush)FindResource("BorderSubtleBrush");
            inner.Child = new TextBlock
            {
                Text = "A",
                FontSize = 9,
                FontWeight = FontWeights.Bold,
                Foreground = (Brush)FindResource("TextPrimaryBrush"),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = System.Windows.VerticalAlignment.Center
            };
        }

        var ring = new Border
        {
            Width = 28,
            Height = 28,
            BorderThickness = new Thickness(2),
            BorderBrush = Brushes.Transparent,
            Child = inner
        };

        inner.SetResourceReference(Border.CornerRadiusProperty, "ChipCornerRadius");
        ring.SetResourceReference(Border.CornerRadiusProperty, "SwatchRingCornerRadius");

        var button = new Button
        {
            Style = (Style)FindResource("AccentSwatchStyle"),
            Content = ring,
            Tag = choice,
            ToolTip = tooltip,
            Margin = new Thickness(0, 0, 4, 0)
        };

        // Appearance only: this writes a preference, never a hardware setting.
        button.Click += (_, _) => ThemeManager.Set(System.Windows.Application.Current, choice);
        return button;
    }

    /// <summary>
    /// Fills the Font list with the families this machine reports. Built here rather than in XAML
    /// because the list depends on what is installed: offering a family that is not present would
    /// show Segoe UI and look like the choice did nothing.
    /// </summary>
    private void BuildFontChoices()
    {
        _appearanceLoading = true;
        try
        {
            FontBox.Items.Clear();

            foreach (var (name, family) in ThemeManager.FontFamilies)
            {
                // Each entry previews its own face in the drop-down; the closed box shows the
                // selected one through the window's inherited font.
                var item = new ComboBoxItem { Content = name, Tag = family };
                if (family != ThemeManager.AutoFont)
                    item.FontFamily = new FontFamily(family);

                FontBox.Items.Add(item);
            }
        }
        finally
        {
            _appearanceLoading = false;
        }
    }

    private void RefreshAppearanceSelection()
    {
        var selected = (Brush)FindResource("TextPrimaryBrush");
        var choice = ThemeManager.Choice;

        // A colour the user picked is stored as its hex, so it matches none of the preset tags; the
        // custom swatch carries the ring instead.
        var isPreset = string.Equals(choice, ThemeManager.Auto, StringComparison.OrdinalIgnoreCase) ||
                       ThemePalette.Choices.Any(c =>
                           string.Equals(c.Hex, choice, StringComparison.OrdinalIgnoreCase));

        foreach (var button in AccentSwatchRow.Children.OfType<Button>())
        {
            if (button.Content is not Border ring)
                continue;

            var tag = button.Tag as string;
            var active = string.Equals(tag, CustomSwatchTag, StringComparison.Ordinal)
                ? !isPreset
                : string.Equals(tag, choice, StringComparison.OrdinalIgnoreCase);

            ring.BorderBrush = active ? selected : Brushes.Transparent;
        }

        _appearanceLoading = true;
        try
        {
            BuildAppearanceChoices();

            ThemeModeBox.SelectedIndex = ThemeManager.Mode switch
            {
                AppTheme.System => 0,
                AppTheme.Light => 1,
                _ => 2
            };

            ThemeModeHint.Text = ThemeManager.Mode switch
            {
                AppTheme.System => Loc.F("Following Windows: {0}. Editing the {0} theme.", ThemeManager.IsLight ? Loc.T("light") : Loc.T("dark")),
                AppTheme.Light => Loc.T("Editing the light theme."),
                _ => Loc.T("Editing the dark theme.")
            };

            ThemePresetBox.SelectedIndex = IndexOfPreset();
            BackgroundBox.SelectedIndex = IndexOfSurface(ThemeManager.Surface);
            SectionsBox.SelectedIndex = IndexOfCard(ThemeManager.Card);
            FontBox.SelectedIndex = IndexOfFont(ThemeManager.FontChoice);
            DashboardModeBox.SelectedIndex = DashboardModes.IsDesktop ? 1 : 0;
        }
        finally
        {
            _appearanceLoading = false;
        }
    }

    /// <summary>
    /// Hands over to the desktop window. The two dashboards are separate processes, so this one
    /// starts the other and closes; the tray keeps running either way.
    /// </summary>
    private void DashboardMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_appearanceLoading) return;

        var desktop = DashboardModeBox.SelectedIndex == 1;
        if (desktop == DashboardModes.IsDesktop) return;

        DashboardModes.Set(desktop);
        DashboardModes.Open(desktop);
        Close();
    }

    /// <summary>Rebuilds the mode-specific preset, background and section lists.</summary>
    private void BuildAppearanceChoices()
    {
        ThemePresetBox.Items.Clear();
        foreach (var preset in ActivePresets)
            ThemePresetBox.Items.Add(new ComboBoxItem { Content = Loc.T(preset.Name) });
        ThemePresetBox.Items.Add(new ComboBoxItem { Content = Loc.T("Custom"), IsEnabled = false });

        BackgroundBox.Items.Clear();
        foreach (var (name, _) in ThemeManager.Surfaces)
            BackgroundBox.Items.Add(new ComboBoxItem { Content = Loc.T(name) });

        SectionsBox.Items.Clear();
        foreach (var (name, _) in ThemeManager.Cards)
            SectionsBox.Items.Add(new ComboBoxItem { Content = Loc.T(name) });
    }

    /// <summary>The matching preset, or the trailing "Custom" entry.</summary>
    private static int IndexOfPreset()
    {
        var presets = ActivePresets;
        var index = Array.FindIndex(presets, p =>
            string.Equals(p.Accent, ThemeManager.Choice, StringComparison.OrdinalIgnoreCase) &&
            p.Surface == ThemeManager.Surface &&
            p.Card == ThemeManager.Card);

        return index >= 0 ? index : presets.Length;
    }

    private void ThemeMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_appearanceLoading || ThemeModeBox.SelectedIndex < 0) return;

        var mode = ThemeModeBox.SelectedIndex switch
        {
            0 => AppTheme.System,
            1 => AppTheme.Light,
            _ => AppTheme.Dark
        };

        ThemeManager.SetMode(System.Windows.Application.Current, mode);
    }

    private void ThemePreset_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_appearanceLoading || ThemePresetBox.SelectedIndex < 0) return;

        var presets = ActivePresets;
        if (ThemePresetBox.SelectedIndex >= presets.Length) return;

        var preset = presets[ThemePresetBox.SelectedIndex];
        ThemeManager.SetPreset(
            System.Windows.Application.Current, preset.Accent, preset.Surface, preset.Card);
    }

    private static int IndexOfSurface(ThemePalette.ThemeSurface surface) =>
        Math.Max(0, Array.FindIndex(ThemeManager.Surfaces, s => s.Surface == surface));

    private static int IndexOfCard(ThemePalette.ThemeCard card) =>
        Math.Max(0, Array.FindIndex(ThemeManager.Cards, c => c.Card == card));

    private static int IndexOfFont(string family) =>
        Math.Max(0, Array.FindIndex(ThemeManager.FontFamilies,
            f => string.Equals(f.Family, family, StringComparison.OrdinalIgnoreCase)));

    private void Background_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_appearanceLoading || BackgroundBox.SelectedIndex < 0) return;

        var index = Math.Min(BackgroundBox.SelectedIndex, ThemeManager.Surfaces.Length - 1);
        ThemeManager.SetBackground(System.Windows.Application.Current, ThemeManager.Surfaces[index].Surface);
    }

    private void Sections_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_appearanceLoading || SectionsBox.SelectedIndex < 0) return;

        var index = Math.Min(SectionsBox.SelectedIndex, ThemeManager.Cards.Length - 1);
        ThemeManager.SetSections(System.Windows.Application.Current, ThemeManager.Cards[index].Card);
    }

    private void Font_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_appearanceLoading || FontBox.SelectedIndex < 0) return;

        var index = Math.Min(FontBox.SelectedIndex, ThemeManager.FontFamilies.Length - 1);
        ThemeManager.SetFont(System.Windows.Application.Current, ThemeManager.FontFamilies[index].Family);
    }

    /// <summary>
    /// Loads the appearance choices that are not part of the palette. The corner style and scale
    /// are shared with the curve editor; the remaining choices cover the dashboard and the tray.
    /// </summary>
    private void InitializeAppearanceCustomizations()
    {
        _dashboardOptionsLoading = true;
        try
        {
            CornerStyleBox.SelectedIndex = (int)CornerStyles.Current;
            TemperatureUnitBox.SelectedIndex = TemperatureDisplay.UseFahrenheit ? 1 : 0;
            ChartAnimationBox.ItemsSource = UiPreferences.ChartAnimationLabels;
            ChartAnimationBox.SelectedIndex = Math.Max(0,
                Array.IndexOf(UiPreferences.ChartAnimationModes, ChartMotionSettings.SavedMode));
            SmoothScrollBox.ItemsSource = UiPreferences.SmoothScrollLabels;
            SmoothScrollBox.SelectedIndex = Math.Max(0,
                Array.IndexOf(UiPreferences.SmoothScrollModes, SmoothScrollSettings.Reload()));
            TogPageTransitions.IsChecked = UiTransitionSettings.Reload();
            TogIconAnimations.IsChecked = IconMotionSettings.Reload();
            TogWindowTransitions.IsChecked = WindowTransitionSettings.Reload();
            LanguageBox.ItemsSource = Loc.Languages.Select(l => l.NativeName).ToList();
            var savedLanguage = SettingsManager.Get(Loc.SettingKey, "en");
            var languageCode = Loc.TryNormalize(savedLanguage, out var normalizedLanguage) ? normalizedLanguage : "en";
            LanguageBox.SelectedIndex = Math.Max(0, Loc.Languages.ToList().FindIndex(l => l.Code == languageCode));
            TogCompactNav.IsChecked = SettingsManager.Get("CompactNav", 0) == 1;
            WindowOpacitySlider.Value = Math.Clamp(SettingsManager.Get("WindowOpacity", 100), 90, 100);
            TogCardTemperature.IsChecked = SettingsManager.Get("ShowTemperatureCard", 1) == 1;
            TogCardPower.IsChecked = SettingsManager.Get("ShowPowerCard", 1) == 1;
            TogCardDisplay.IsChecked = SettingsManager.Get("ShowDisplayCard", 1) == 1;
            TogCardFans.IsChecked = SettingsManager.Get("ShowFansCard", 1) == 1;

            OsdPositionBox.SelectedIndex =
                Math.Max(0, Array.IndexOf(UiPreferences.OsdPositions, UiPreferences.OsdPosition));
            OsdDesignBox.SelectedIndex = (int)UiPreferences.OsdDesign;
            OsdDurationBox.SelectedIndex =
                Math.Max(0, Array.IndexOf(UiPreferences.OsdDurations, UiPreferences.OsdDurationSeconds));
            OsdSizeBox.SelectedIndex =
                Math.Max(0, Array.IndexOf(UiPreferences.OsdSizes, UiPreferences.OsdSizePercent));
            TrayIconBox.ItemsSource = UiPreferences.TrayIconLabels;
            TrayIconBox.SelectedIndex =
                Math.Max(0, Array.IndexOf(UiPreferences.TrayIconStyles, UiPreferences.TrayIconStyle));
            TrayRefreshBox.ItemsSource = UiPreferences.TrayRefreshLabels;
            TrayRefreshBox.SelectedIndex = Math.Max(0, Array.IndexOf(UiPreferences.TrayRefreshOptions, UiPreferences.TrayRefreshSeconds));

            MonitorDesignBox.ItemsSource = MonitorOverlayPreferences.DesignLabels;
            MonitorLayoutBox.ItemsSource = MonitorOverlayPreferences.LayoutLabels;
            MonitorPositionBox.ItemsSource = MonitorOverlayPreferences.PositionLabels;
            MonitorSizeBox.ItemsSource = MonitorOverlayPreferences.Sizes.Select(p => Loc.F("{0}%", p)).ToList();
            MonitorThemeBox.ItemsSource = MonitorOverlayPreferences.ThemeModeLabels;
            MonitorRefreshBox.ItemsSource = MonitorOverlayPreferences.IntervalLabels;

            MonitorFontBox.Items.Clear();
            MonitorFontBox.Items.Add(new ComboBoxItem
            {
                Content = Loc.T("Match theme"),
                Tag = MonitorOverlayPreferences.FontMatchTheme
            });
            foreach (var (name, family) in ThemeManager.FontFamilies)
            {
                var item = new ComboBoxItem { Content = name, Tag = family };
                if (family != ThemeManager.AutoFont)
                    item.FontFamily = new FontFamily(family);
                MonitorFontBox.Items.Add(item);
            }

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
            MonitorOpacityText.Text = Loc.F("{0}%", overlayOpacity);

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
            foreach (var check in MonitorMetricsGrid.Children.OfType<System.Windows.Controls.CheckBox>())
            {
                if (check.Tag is string id)
                {
                    var flag = MonitorOverlayPreferences.ParseMetrics(id);
                    check.IsChecked = flag != MonitorMetric.None && (activeMetrics & flag) != 0;
                }
            }
        }
        finally
        {
            _dashboardOptionsLoading = false;
        }

        ApplyCornerStyle(CornerStyles.Current);
        ApplyCompactNav(TogCompactNav.IsChecked == true);
        ApplyWindowOpacity((int)WindowOpacitySlider.Value);
        ApplyDashCardVisibility();

        LoadUiScaleOptions(SettingsManager.Get("UiScale", 100));
    }

    private void CornerStyle_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_dashboardOptionsLoading || CornerStyleBox.SelectedIndex < 0) return;

        var style = (CornerStyle)Math.Clamp(CornerStyleBox.SelectedIndex, 0, 2);
        CornerStyles.Save(style);
        ApplyCornerStyle(style);
    }

    /// <summary>
    /// Applies the shared corner choice to every corner in the dashboard. Square zeroes them,
    /// Soft halves them, Rounded is the shipped look; the nav buttons carry per-edge radii in
    /// Tag, which the style binds.
    /// </summary>
    private void ApplyCornerStyle(CornerStyle style)
    {
        var radii = CornerStyles.Radii(style);
        Resources["FrameCornerRadius"] = new CornerRadius(radii.Frame);
        Resources["HeroCornerRadius"] = new CornerRadius(radii.Hero);
        Resources["CardCornerRadius"] = new CornerRadius(radii.Card);
        Resources["SurfaceCornerRadius"] = new CornerRadius(radii.Surface);
        Resources["ChipCornerRadius"] = new CornerRadius(radii.Chip);
        Resources["MicroCornerRadius"] = new CornerRadius(radii.Micro);
        Resources["SwatchRingCornerRadius"] = new CornerRadius(radii.Ring);
        Resources["NavBarCornerRadius"] = new CornerRadius(0, 0, radii.Nav, radii.Nav);

        NavDashBtn.Tag = $"0,0,0,{radii.Nav:0}";
        NavGpuBtn.Tag = "0,0,0,0";
        NavKeyboardBtn.Tag = "0,0,0,0";
        NavScenesBtn.Tag = "0,0,0,0";
        NavSetBtn.Tag = $"0,0,{radii.Nav:0},0";
        _activeCurveWindow?.ApplyCornerStyle();
    }

    private void ApplyCompactNav(bool compact)
    {
        var visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        NavDashText.Visibility = visibility;
        NavGpuText.Visibility = visibility;
        NavKeyboardText.Visibility = visibility;
        NavScenesText.Visibility = visibility;
        NavSetText.Visibility = visibility;
        NavRow.Height = new GridLength(compact ? 42 : 54);
    }

    private void ApplyWindowOpacity(int percent)
    {
        percent = Math.Clamp(percent, 90, 100);
        _savedWindowOpacity = percent / 100.0;
        WindowOpacityText.Text = Loc.F("{0}%", percent);
        _activeCurveWindow?.ApplyWindowOpacity(percent);

        if (_fadeInPending)
            return;

        if (_windowFade.IsActive && !_closeFadeActive)
            _windowFade.Cancel();

        Opacity = _savedWindowOpacity;
    }

    private void ApplyDashCardVisibility()
    {
        TemperatureCard.Visibility =
            TogCardTemperature.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PowerSection.Visibility =
            TogCardPower.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        DisplaySection.Visibility =
            TogCardDisplay.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        FanSection.Visibility =
            TogCardFans.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ManageCpuPower_Toggled(object sender, RoutedEventArgs e)
    {
        if (_cpuLimits is null) return;
        var mode = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);
        _cpuLimits.Refresh(mode, force: true);
    }

    private void CompactNav_Toggled(object sender, RoutedEventArgs e)
    {
        if (_dashboardOptionsLoading) return;

        var compact = TogCompactNav.IsChecked == true;
        SettingsManager.Save("CompactNav", compact ? 1 : 0);
        ApplyCompactNav(compact);
    }

    private void WindowOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // The slider raises ValueChanged once while the XAML is built; the saved choice is
        // applied explicitly after InitializeAppearanceCustomizations has read it.
        if (_dashboardOptionsLoading || !IsLoaded) return;

        var percent = (int)Math.Round(e.NewValue);
        SettingsManager.Save("WindowOpacity", percent);
        ApplyWindowOpacity(percent);
    }

    private void DashCardOption_Toggled(object sender, RoutedEventArgs e)
    {
        if (_dashboardOptionsLoading) return;

        SettingsManager.Save("ShowTemperatureCard", TogCardTemperature.IsChecked == true ? 1 : 0);
        SettingsManager.Save("ShowPowerCard", TogCardPower.IsChecked == true ? 1 : 0);
        SettingsManager.Save("ShowDisplayCard", TogCardDisplay.IsChecked == true ? 1 : 0);
        SettingsManager.Save("ShowFansCard", TogCardFans.IsChecked == true ? 1 : 0);
        ApplyDashCardVisibility();
    }

    private void TemperatureUnit_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_dashboardOptionsLoading || TemperatureUnitBox.SelectedIndex < 0) return;

        var unit = TemperatureUnitBox.SelectedIndex == 1
            ? TemperatureDisplay.Fahrenheit
            : TemperatureDisplay.Celsius;
        SettingsManager.Save("TemperatureUnit", unit);
        (DataContext as DashboardViewModel)?.RefreshTemperatureLabels();
        AppearanceChangeSignal.Notify();
    }

    private void ChartAnimation_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_dashboardOptionsLoading || ChartAnimationBox.SelectedIndex < 0) return;

        ChartMotionSettings.Save(UiPreferences.ChartAnimationModes[ChartAnimationBox.SelectedIndex]);
    }

    private void SmoothScroll_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_dashboardOptionsLoading || SmoothScrollBox.SelectedIndex < 0) return;

        SmoothScrollSettings.Save(UiPreferences.SmoothScrollModes[SmoothScrollBox.SelectedIndex]);
    }

    private void PageTransitions_Toggled(object sender, RoutedEventArgs e)
    {
        if (_dashboardOptionsLoading) return;

        UiTransitionSettings.Save(TogPageTransitions.IsChecked == true);
    }

    private void IconAnimations_Toggled(object sender, RoutedEventArgs e)
    {
        if (_dashboardOptionsLoading) return;

        IconMotionSettings.Save(TogIconAnimations.IsChecked == true);
    }

    private void WindowTransitions_Toggled(object sender, RoutedEventArgs e)
    {
        if (_dashboardOptionsLoading) return;

        WindowTransitionSettings.Save(TogWindowTransitions.IsChecked == true);
    }

    private void Language_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_dashboardOptionsLoading || LanguageBox.SelectedIndex < 0) return;

        SettingsManager.Save(Loc.SettingKey, Loc.Languages[LanguageBox.SelectedIndex].Code);
    }

    private void OsdPosition_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_dashboardOptionsLoading || OsdPositionBox.SelectedIndex < 0) return;

        SettingsManager.Save("OsdPosition",
            UiPreferences.OsdPositions[Math.Min(OsdPositionBox.SelectedIndex, UiPreferences.OsdPositions.Length - 1)]);
    }

    private void OsdDesign_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_dashboardOptionsLoading || OsdDesignBox.SelectedIndex < 0) return;

        var design = (UiPreferences.ToastDesign)Math.Clamp(
            OsdDesignBox.SelectedIndex, 0, UiPreferences.OsdDesigns.Length - 1);
        SettingsManager.Save("OsdDesign", design.ToString());
    }

    private void OsdDuration_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_dashboardOptionsLoading || OsdDurationBox.SelectedIndex < 0) return;

        SettingsManager.Save("OsdDuration",
            UiPreferences.OsdDurations[Math.Min(OsdDurationBox.SelectedIndex, UiPreferences.OsdDurations.Length - 1)]);
    }

    private void OsdSize_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_dashboardOptionsLoading || OsdSizeBox.SelectedIndex < 0) return;

        SettingsManager.Save("OsdSize",
            UiPreferences.OsdSizes[Math.Min(OsdSizeBox.SelectedIndex, UiPreferences.OsdSizes.Length - 1)]);
    }

    private void TrayIcon_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_dashboardOptionsLoading || TrayIconBox.SelectedIndex < 0) return;

        SettingsManager.Save("TrayIconStyle",
            UiPreferences.TrayIconStyles[Math.Min(TrayIconBox.SelectedIndex, UiPreferences.TrayIconStyles.Length - 1)]);
        AppearanceChangeSignal.Notify();
    }

    private void TrayRefresh_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_dashboardOptionsLoading || TrayRefreshBox.SelectedIndex < 0) return;

        SettingsManager.Save("TrayRefreshSeconds",
            UiPreferences.TrayRefreshOptions[Math.Min(TrayRefreshBox.SelectedIndex, UiPreferences.TrayRefreshOptions.Length - 1)]);
        AppearanceChangeSignal.Notify();
    }

    private void SyncMonitorOverlayToggle()
    {
        var enabled = MonitorOverlayPreferences.Enabled;
        if (TogMonitorOverlay.IsChecked == enabled) return;
        var wasLoading = _dashboardOptionsLoading;
        _dashboardOptionsLoading = true;
        try { TogMonitorOverlay.IsChecked = enabled; }
        finally { _dashboardOptionsLoading = wasLoading; }
    }

    private void MonitorOverlay_Toggled(object sender, RoutedEventArgs e)
    {
        if (_dashboardOptionsLoading) return;

        SettingsManager.Save(MonitorOverlayPreferences.EnabledKey, TogMonitorOverlay.IsChecked == true ? 1 : 0);
        AppearanceChangeSignal.Notify();
    }

    private void MonitorDesign_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_dashboardOptionsLoading || MonitorDesignBox.SelectedIndex < 0) return;

        var design = (OverlayDesign)Math.Clamp(MonitorDesignBox.SelectedIndex, 0, MonitorOverlayPreferences.Designs.Length - 1);
        SettingsManager.Save(MonitorOverlayPreferences.DesignKey, design.ToString());
        AppearanceChangeSignal.Notify();
    }

    private void MonitorLayout_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_dashboardOptionsLoading || MonitorLayoutBox.SelectedIndex < 0) return;

        var layout = (OverlayLayout)Math.Clamp(MonitorLayoutBox.SelectedIndex, 0, MonitorOverlayPreferences.Layouts.Length - 1);
        SettingsManager.Save(MonitorOverlayPreferences.LayoutKey, layout.ToString());
        AppearanceChangeSignal.Notify();
    }

    private void MonitorPosition_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_dashboardOptionsLoading || MonitorPositionBox.SelectedIndex < 0) return;

        SettingsManager.Save(MonitorOverlayPreferences.PositionKey,
            MonitorOverlayPreferences.Positions[Math.Min(MonitorPositionBox.SelectedIndex, MonitorOverlayPreferences.Positions.Length - 1)]);
        AppearanceChangeSignal.Notify();
    }

    private void MonitorSize_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_dashboardOptionsLoading || MonitorSizeBox.SelectedIndex < 0) return;

        SettingsManager.Save(MonitorOverlayPreferences.SizeKey,
            MonitorOverlayPreferences.Sizes[Math.Min(MonitorSizeBox.SelectedIndex, MonitorOverlayPreferences.Sizes.Length - 1)]);
        AppearanceChangeSignal.Notify();
    }

    private void MonitorOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_dashboardOptionsLoading || !IsLoaded) return;

        var percent = Math.Clamp((int)Math.Round(e.NewValue), 0, 100);
        MonitorOpacityText.Text = Loc.F("{0}%", percent);
        _overlayOpacityDebouncer.Debounce(50, () =>
        {
            SettingsManager.Save(MonitorOverlayPreferences.OpacityKey, percent);
            AppearanceChangeSignal.Notify();
        });
    }

    private readonly Nitrous.Mvvm.ActionDebouncer _overlayOpacityDebouncer = new();

    private void MonitorTheme_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_dashboardOptionsLoading || MonitorThemeBox.SelectedIndex < 0) return;

        var mode = (OverlayThemeMode)Math.Clamp(MonitorThemeBox.SelectedIndex, 0, MonitorOverlayPreferences.ThemeModes.Length - 1);
        SettingsManager.Save(MonitorOverlayPreferences.ThemeKey, MonitorOverlayPreferences.ThemeModeLabel(mode));
        AppearanceChangeSignal.Notify();
    }

    private void MonitorFont_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_dashboardOptionsLoading || MonitorFontBox.SelectedItem is not ComboBoxItem { Tag: string tag }) return;

        SettingsManager.Save(MonitorOverlayPreferences.FontKey, tag);
        AppearanceChangeSignal.Notify();
    }

    private void MonitorRefresh_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_dashboardOptionsLoading || MonitorRefreshBox.SelectedIndex < 0) return;

        SettingsManager.Save(MonitorOverlayPreferences.IntervalKey,
            MonitorOverlayPreferences.IntervalsMs[Math.Min(MonitorRefreshBox.SelectedIndex, MonitorOverlayPreferences.IntervalsMs.Length - 1)]);
        AppearanceChangeSignal.Notify();
    }

    private void MonitorThermalColor_Toggled(object sender, RoutedEventArgs e)
    {
        if (_dashboardOptionsLoading) return;

        SettingsManager.Save(MonitorOverlayPreferences.ThermalColorKey, TogMonitorThermalColor.IsChecked == true ? 1 : 0);
        AppearanceChangeSignal.Notify();
    }

    private void MonitorMetric_Changed(object sender, RoutedEventArgs e)
    {
        if (_dashboardOptionsLoading) return;

        var mask = MonitorMetric.None;
        foreach (var check in MonitorMetricsGrid.Children.OfType<System.Windows.Controls.CheckBox>())
        {
            if (check.IsChecked == true && check.Tag is string id)
                mask |= MonitorOverlayPreferences.ParseMetrics(id);
        }

        SettingsManager.Save(MonitorOverlayPreferences.MetricsKey, MonitorOverlayPreferences.SerializeMetrics(mask));
        AppearanceChangeSignal.Notify();
    }

    /// <summary>
    /// One swatch per mode for the toast and the tray icon. The initial tells them apart without a
    /// label, and its ink flips for a light fill.
    /// </summary>
    private void BuildOsdColourSwatches()
    {
        OsdColourRow.Children.Clear();

        foreach (var (profile, name, _) in ModeColors.Choices)
        {
            var colour = ModeColors.For(profile);
            var ink = ModeColors.InkFor(colour);

            var inner = new Border
            {
                Width = 22,
                Height = 22,
                Background = new SolidColorBrush(
                    Color.FromRgb(colour.R, colour.G, colour.B)),
                Child = new TextBlock
                {
                    Text = name[..1],
                    FontSize = 9,
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(Color.FromRgb(ink.R, ink.G, ink.B)),
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = System.Windows.VerticalAlignment.Center
                }
            };
            inner.SetResourceReference(Border.CornerRadiusProperty, "ChipCornerRadius");

            var ring = new Border
            {
                Width = 28,
                Height = 28,
                BorderThickness = new Thickness(1),
                BorderBrush = (Brush)FindResource("BorderSubtleBrush"),
                Child = inner
            };
            ring.SetResourceReference(Border.CornerRadiusProperty, "SwatchRingCornerRadius");

            var button = new Button
            {
                Style = (Style)FindResource("AccentSwatchStyle"),
                Content = ring,
                ToolTip = Loc.F("{0}: change the toast and tray colour", name),
                Margin = new Thickness(0, 0, 4, 0)
            };
            button.Click += (_, _) => PickOsdColour(profile, name);
            OsdColourRow.Children.Add(button);
        }
    }

    private void PickOsdColour(Nitrous.Enums.PowerProfile profile, string name)
    {
        using var dialog = CreateColourDialog(ModeColors.For(profile));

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
    }

    private void OsdColourReset_Click(object sender, RoutedEventArgs e)
    {
        ModeColors.Reset();
        BuildOsdColourSwatches();
        AppearanceChangeSignal.Notify();
    }

    // --- scenes -------------------------------------------------------------------------------

    private List<Scene> _compactScenes = new();
    private Scene? _compactEditing;
    private bool _compactSceneFieldsLoading;

    /// <summary>Every processor boost mode Windows reports, with the value it stores.</summary>
    private List<CpuPowerManager.BoostModeOption> _compactBoostModes = new();

    /// <summary>The card list and the editor choices; called beside the app profiles on startup.</summary>
    private void InitializeCompactScenes()
    {
        BuildCompactSceneChoices();
        _compactScenes = SceneStore.Load();
        BuildCompactSceneList();
    }

    private void BuildCompactSceneChoices()
    {
        CompactSceneProfileBox.Items.Clear();
        foreach (var profile in AppProfileChoices())
            CompactSceneProfileBox.Items.Add(new ComboBoxItem { Content = profile.ToString(), Tag = profile });
        CompactSceneProfileBox.SelectionChanged += (_, _) =>
        {
            if (_compactSceneFieldsLoading) return;
            UpdateCompactSceneCpuLimits();
            UpdateCompactSceneFanLock();
            UpdateCompactSceneTuningNotes();
        };

        CompactSceneFanBox.Items.Clear();
        CompactSceneFanBox.Items.Add(new ComboBoxItem { Content = Loc.T("Leave unchanged"), Tag = AppFanMode.Leave });
        CompactSceneFanBox.Items.Add(new ComboBoxItem { Content = Loc.T("Auto"), Tag = AppFanMode.Auto });
        CompactSceneFanBox.Items.Add(new ComboBoxItem { Content = Loc.T("Max"), Tag = AppFanMode.Max });
        CompactSceneFanBox.Items.Add(new ComboBoxItem { Content = Loc.T("Custom (saved speeds)"), Tag = AppFanMode.Custom });

        // CoolBoost exists only where the firmware function is CoolBoost; elsewhere the row stays
        // hidden rather than offering a switch the model cannot honour.
        CompactSceneCoolBoostBox.Items.Clear();
        CompactSceneCoolBoostBox.Items.Add(new ComboBoxItem { Content = Loc.T("Leave unchanged"), Tag = -1 });
        CompactSceneCoolBoostBox.Items.Add(new ComboBoxItem { Content = Loc.T("On"), Tag = 1 });
        CompactSceneCoolBoostBox.Items.Add(new ComboBoxItem { Content = Loc.T("Off"), Tag = 0 });
        CompactSceneCoolBoostRow.Visibility = AcerWmiManager.CoolBoostSupported
            ? Visibility.Visible
            : Visibility.Collapsed;

        // Boost is offered on every board; package power limits on Intel MSR or mapped AMD SMU.
        CompactSceneCpuBoostBox.Items.Clear();
        CompactSceneCpuBoostBox.Items.Add(new ComboBoxItem { Content = Loc.T("Leave unchanged"), Tag = -1 });

        CompactSceneCpuLimitsFields.Visibility = PawnIo.HasSupportedCpu ? Visibility.Visible : Visibility.Collapsed;
        CompactSceneCpuToggle.IsEnabled = PawnIo.HasSupportedCpu;
        CompactSceneCpuToggle.ToolTip = PawnIo.HasAmdCpu
            ? Loc.T("Set processor boost and AMD SMU package power / current limits.")
            : Loc.T("Set processor boost and, on an Intel board, the package power limits.");

        LoadCompactBoostModesAsync();
        RefreshCompactSceneCpuToggleState();

        var gpuReady = NvidiaGpuManager.IsClockManagementEnabled();
        CompactSceneGpuToggle.IsEnabled = gpuReady;
        CompactSceneGpuNote.Visibility = gpuReady ? Visibility.Collapsed : Visibility.Visible;

        CompactSceneAudioBox.Items.Clear();
        CompactSceneAudioBox.Items.Add(new ComboBoxItem { Content = Loc.T("Leave the sound alone"), Tag = "" });
        foreach (var (key, label) in DtsTrueHarmony.Presets)
            CompactSceneAudioBox.Items.Add(new ComboBoxItem { Content = label, Tag = key });
    }

    /// <summary>
    /// The package limits belong to a mode, so their sliders are bounded by that mode's ceilings. The
    /// ceilings only exist once the machine has switched into the mode at least once (or on AMD,
    /// after a live SMU table read).
    /// </summary>
    private void UpdateCompactSceneCpuLimits()
    {
        if (!PawnIo.HasSupportedCpu) return;

        var profile = CompactSceneTagOf<PowerProfile>(CompactSceneProfileBox);

        if (PawnIo.HasAmdCpu)
        {
            var requestId = ++_compactCpuLimitsRequestId;
            var cached = CpuPowerCap.AmdCeilingsCached(profile);
            if (cached is not null)
            {
                ApplyCompactAmdCpuLimits(cached.Value);
                return;
            }

            CompactSceneCpuLimitsFields.IsEnabled = false;
            CompactSceneCpuLimitsFields.Visibility = Visibility.Collapsed;

            _ = Task.Run(() =>
            {
                var fetched = CpuPowerCap.AmdCeilings(profile);
                try
                {
                    Dispatcher.InvokeAsync(() =>
                    {
                        if (requestId != _compactCpuLimitsRequestId) return;
                        if (fetched is not { FastWatts: > 0 } mode)
                        {
                            CompactSceneCpuLimitsFields.IsEnabled = false;
                            CompactSceneCpuLimitsFields.Visibility = Visibility.Collapsed;
                            return;
                        }

                        ApplyCompactAmdCpuLimits(mode);
                    });
                }
                catch (InvalidOperationException) { }
            });
            return;
        }

        var ceilings = CpuPowerCap.Ceilings(profile);

        CompactSceneCpuLimitsFields.IsEnabled = ceilings is not null;
        if (ceilings is not { } intelMode)
        {
            CompactSceneCpuLimitsFields.Visibility = Visibility.Collapsed;
            return;
        }

        CompactSceneCpuLimitsFields.Visibility = Visibility.Visible;
        CompactScenePl1Label.Text = Loc.T("Sustained (PL1)");
        CompactScenePl2Label.Text = Loc.T("Burst (PL2)");
        CompactScenePl2Row.Visibility = Visibility.Visible;
        CompactSceneTdcRow.Visibility = Visibility.Collapsed;

        _compactSceneFieldsLoading = true;
        try
        {
            CompactScenePl1Slider.Minimum = CpuPowerCap.FloorWatts;
            CompactScenePl1Slider.Maximum = Math.Max(CpuPowerCap.FloorWatts + 1, intelMode.Pl1);
            CompactScenePl2Slider.Minimum = CpuPowerCap.FloorWatts;
            CompactScenePl2Slider.Maximum = Math.Max(intelMode.Pl1 + 1, intelMode.Pl2);
        }
        finally
        {
            _compactSceneFieldsLoading = false;
        }
    }

    private void ApplyCompactAmdCpuLimits(CpuPowerCap.AmdCeiling mode)
    {
        CompactSceneCpuLimitsFields.IsEnabled = true;
        CompactSceneCpuLimitsFields.Visibility = Visibility.Visible;
        CompactScenePl1Label.Text = Loc.T("Package power (PPT)");
        CompactScenePl2Label.Text = Loc.T("Peak current (EDC)");

        _compactSceneFieldsLoading = true;
        try
        {
            var minPpt = Math.Min(CpuPowerCap.FloorWatts, mode.FastWatts);
            CompactScenePl1Slider.Minimum = minPpt;
            CompactScenePl1Slider.Maximum = Math.Max(minPpt, mode.FastWatts);
            CompactScenePl1Slider.Value = _compactEditing is { CpuPl1: > 0 } e1
                ? Math.Clamp(e1.CpuPl1, CompactScenePl1Slider.Minimum, CompactScenePl1Slider.Maximum)
                : CompactScenePl1Slider.Maximum;

            if (mode.EdcAmps > 0)
            {
                CompactScenePl2Row.Visibility = Visibility.Visible;
                var minEdc = Math.Min(CpuPowerCap.FloorAmps, mode.EdcAmps);
                CompactScenePl2Slider.Minimum = minEdc;
                CompactScenePl2Slider.Maximum = Math.Max(minEdc, mode.EdcAmps);
                CompactScenePl2Slider.Value = _compactEditing is { CpuPl2: > 0 } e2
                    ? Math.Clamp(e2.CpuPl2, CompactScenePl2Slider.Minimum, CompactScenePl2Slider.Maximum)
                    : CompactScenePl2Slider.Maximum;
            }
            else
            {
                CompactScenePl2Row.Visibility = Visibility.Collapsed;
            }

            if (mode.TdcAmps > 0)
            {
                CompactSceneTdcRow.Visibility = Visibility.Visible;
                var minTdc = Math.Min(CpuPowerCap.FloorAmps, mode.TdcAmps);
                CompactSceneTdcSlider.Minimum = minTdc;
                CompactSceneTdcSlider.Maximum = Math.Max(minTdc, mode.TdcAmps);
                CompactSceneTdcSlider.Value = _compactEditing is { CpuTdc: > 0 } e3
                    ? Math.Clamp(e3.CpuTdc, CompactSceneTdcSlider.Minimum, CompactSceneTdcSlider.Maximum)
                    : CompactSceneTdcSlider.Maximum;
            }
            else
            {
                CompactSceneTdcRow.Visibility = Visibility.Collapsed;
            }
        }
        finally
        {
            _compactSceneFieldsLoading = false;
        }

        UpdateCompactSceneSliderLabels();
    }

    /// <summary>
    /// Eco keeps the fans on Auto, so a scene in that mode cannot set them. The
    /// box shows what the tray will apply and stops taking input.
    /// </summary>
    private void UpdateCompactSceneFanLock()
    {
        var locked = AcerWmiManager.FansLockedForMode(CompactSceneTagOf<PowerProfile>(CompactSceneProfileBox));

        CompactSceneFanBox.IsEnabled = !locked;
        CompactSceneFanLockNote.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
        CompactSceneFanNote.Visibility = locked ? Visibility.Collapsed : Visibility.Visible;

        if (!locked) return;

        _compactSceneFieldsLoading = true;
        try
        {
            CompactSceneSelectTag(CompactSceneFanBox, AppFanMode.Auto);
        }
        finally
        {
            _compactSceneFieldsLoading = false;
        }
    }

    private void CompactSceneCpu_Changed(object sender, RoutedEventArgs e)
    {
        if (_compactSceneFieldsLoading) return;

        var on = CompactSceneCpuToggle.IsChecked == true;
        if (_captureMode)
            CompactSceneCpuFields.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        else
            UiTransitions.SetExpanded(CompactSceneCpuFields, on);
        UpdateCompactSceneCpuLimits();
        UpdateCompactSceneSliderLabels();
        UpdateCompactSceneTuningNotes();
    }

    private void CompactSceneGpu_Changed(object sender, RoutedEventArgs e)
    {
        var on = CompactSceneGpuToggle.IsChecked == true;
        if (_captureMode)
            CompactSceneGpuFields.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        else
            UiTransitions.SetExpanded(CompactSceneGpuFields, on);

        if (on) UpdateCompactSceneGpuBounds();
        UpdateCompactSceneTuningNotes();
    }

    private void RefreshCompactSceneCpuToggleState()
    {
        if (CompactSceneCpuToggle is null || CompactSceneCpuNote is null) return;
        var manageCpu = SettingsManager.Get("ManageCpuPower", 0) == 1;
        var cpuAvailable = _compactBoostModes.Count > 0 || PawnIo.HasSupportedCpu;
        CompactSceneCpuToggle.IsEnabled = cpuAvailable && manageCpu;
        CompactSceneCpuNote.Visibility = manageCpu ? Visibility.Collapsed : Visibility.Visible;
        if (CompactSceneCpuInherit is not null)
            CompactSceneCpuInherit.Visibility = manageCpu ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateCompactSceneTuningNotes()
    {
        var profile = CompactSceneTagOf<PowerProfile>(CompactSceneProfileBox);
        var manageCpu = SettingsManager.Get("ManageCpuPower", 0) == 1;
        CompactSceneCpuNote.Visibility = manageCpu ? Visibility.Collapsed : Visibility.Visible;
        CompactSceneCpuInherit.Visibility = manageCpu ? Visibility.Visible : Visibility.Collapsed;
        CompactSceneCpuInherit.Text = SceneTuningText.CpuNote(profile, CompactSceneCpuToggle.IsChecked == true);
        CompactSceneGpuInherit.Text = SceneTuningText.GpuNote(profile, CompactSceneGpuToggle.IsChecked == true);
    }

    private void LoadCompactBoostModesAsync()
    {
        _ = Task.Run(() =>
        {
            var options = CpuPowerManager.GetBoostModeSnapshot().Options.ToList();
            try
            {
                Dispatcher.InvokeAsync(() =>
                {
                    _compactBoostModes = options;
                    var previousLoading = _compactSceneFieldsLoading;
                    _compactSceneFieldsLoading = true;
                    try
                    {
                        var selectedTag = CompactSceneTagOf<int>(CompactSceneCpuBoostBox);
                        CompactSceneCpuBoostBox.Items.Clear();
                        CompactSceneCpuBoostBox.Items.Add(new ComboBoxItem { Content = Loc.T("Leave unchanged"), Tag = -1 });
                        foreach (var mode in _compactBoostModes)
                            CompactSceneCpuBoostBox.Items.Add(new ComboBoxItem { Content = mode.Name, Tag = mode.Value });

                        CompactSceneSelectTag(CompactSceneCpuBoostBox,
                            _compactEditing is not null ? _compactEditing.CpuBoost : selectedTag);

                        var cpuAvailable = _compactBoostModes.Count > 0 || PawnIo.HasSupportedCpu;
                        CompactSceneCpuToggle.IsEnabled = cpuAvailable;
                        RefreshCompactSceneCpuToggleState();
                        CompactSceneCpuToggle.ToolTip = cpuAvailable
                            ? (PawnIo.HasAmdCpu
                                ? Loc.T("Set processor boost and AMD SMU package power / current limits.")
                                : Loc.T("Set processor boost and, on an Intel board, the package power limits."))
                            : Loc.T("This machine exposes no processor boost modes.");
                    }
                    finally
                    {
                        _compactSceneFieldsLoading = previousLoading;
                    }
                });
            }
            catch (InvalidOperationException) { }
        });
    }

    /// <summary>
    /// The thermal target and the clock cap are bounded by what the driver reports, and both reads
    /// return null rather than waking a sleeping GPU.
    /// </summary>
    private void UpdateCompactSceneGpuBounds()
    {
        var requestId = ++_compactGpuBoundsRequestId;
        _compactSceneFieldsLoading = true;
        try
        {
            CompactSceneGpuCoreSlider.Minimum = NvidiaGpuManager.MinCoreOffset;
            CompactSceneGpuMemorySlider.Minimum = NvidiaGpuManager.MinMemoryOffset;

            if (GpuPowerState.IsAsleep)
            {
                CompactSceneGpuThermalSlider.IsEnabled = false;
                _compactSceneGpuClockStock = 0;
                CompactSceneGpuClockSlider.IsEnabled = false;
                return;
            }
        }
        finally
        {
            _compactSceneFieldsLoading = false;
        }

        UpdateCompactSceneSliderLabels();

        _ = Task.Run(() =>
        {
            var thermal = GpuThermalTarget.Read();
            var maxClock = GpuClockLimit.MaximumMhz();
            try
            {
                Dispatcher.InvokeAsync(() =>
                {
                    if (requestId != _compactGpuBoundsRequestId) return;

                    _compactSceneFieldsLoading = true;
                    try
                    {
                        if (thermal is { } t)
                        {
                            CompactSceneGpuThermalSlider.Minimum = t.Min;
                            CompactSceneGpuThermalSlider.Maximum = t.Default;
                            CompactSceneGpuThermalSlider.IsEnabled = true;
                            if (!_compactGpuThermalTouched && _compactEditing is not null)
                            {
                                CompactSceneGpuThermalSlider.Value = _compactEditing.GpuThermal > 0
                                    ? _compactEditing.GpuThermal
                                    : CompactSceneGpuThermalSlider.Maximum;
                            }
                        }
                        else
                        {
                            CompactSceneGpuThermalSlider.IsEnabled = false;
                        }

                        if (maxClock is { } clock)
                        {
                            _compactSceneGpuClockStock = clock;
                            CompactSceneGpuClockSlider.Minimum = GpuClockLimit.FloorMhz;
                            CompactSceneGpuClockSlider.Maximum = CompactSceneClockCeiling();
                            CompactSceneGpuClockSlider.IsEnabled = true;
                            if (!_compactGpuClockTouched && _compactEditing is not null)
                            {
                                CompactSceneGpuClockSlider.Value = _compactEditing.GpuClock > 0
                                    ? _compactEditing.GpuClock
                                    : CompactSceneGpuClockSlider.Maximum;
                            }
                        }
                        else
                        {
                            _compactSceneGpuClockStock = 0;
                            CompactSceneGpuClockSlider.IsEnabled = false;
                        }
                    }
                    finally
                    {
                        _compactSceneFieldsLoading = false;
                    }

                    UpdateCompactSceneSliderLabels();
                });
            }
            catch (InvalidOperationException) { }
        });
    }

    private void CompactScenePl1_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) =>
        UpdateCompactSceneSliderLabels();

    private void CompactScenePl2_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) =>
        UpdateCompactSceneSliderLabels();

    private void CompactSceneTdc_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) =>
        UpdateCompactSceneSliderLabels();

    private int _compactSceneGpuClockStock;
    private int _compactGpuBoundsRequestId;
    private int _compactCpuLimitsRequestId;
    private bool _compactGpuThermalTouched;
    private bool _compactGpuClockTouched;

    private void CompactSceneGpuCore_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // The cap's top follows the scene's core offset, the same way the GPU card does.
        if (_compactSceneGpuClockStock > 0)
            CompactSceneGpuClockSlider.Maximum = CompactSceneClockCeiling();

        UpdateCompactSceneSliderLabels();
    }

    /// <summary>The cap's top in the editor: the driver's maximum plus the scene's core offset.</summary>
    private double CompactSceneClockCeiling() =>
        _compactSceneGpuClockStock > 0
            ? GpuClockLimit.CeilingFor(_compactSceneGpuClockStock, (int)Math.Round(CompactSceneGpuCoreSlider.Value))
            : CompactSceneGpuClockSlider.Maximum;

    private void CompactSceneGpuMemory_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) =>
        UpdateCompactSceneSliderLabels();

    private void CompactSceneGpuThermal_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_compactSceneFieldsLoading) _compactGpuThermalTouched = true;
        UpdateCompactSceneSliderLabels();
    }

    private void CompactSceneGpuClock_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_compactSceneFieldsLoading) _compactGpuClockTouched = true;
        UpdateCompactSceneSliderLabels();
    }

    private void UpdateCompactSceneSliderLabels()
    {
        // The sliders raise ValueChanged while the page is still being parsed.
        if (CompactScenePl1Text is null || CompactScenePl2Text is null || CompactSceneTdcText is null ||
            CompactSceneGpuCoreText is null || CompactSceneGpuMemoryText is null ||
            CompactSceneGpuThermalText is null || CompactSceneGpuClockText is null)
            return;

        if (PawnIo.HasAmdCpu)
        {
            CompactScenePl1Text.Text = Loc.F("{0} W", (int)Math.Round(CompactScenePl1Slider.Value));
            CompactScenePl2Text.Text = Loc.F("{0} A", (int)Math.Round(CompactScenePl2Slider.Value));
            CompactSceneTdcText.Text = Loc.F("{0} A", (int)Math.Round(CompactSceneTdcSlider.Value));
        }
        else
        {
            CompactScenePl1Text.Text = Loc.F("{0} W", (int)Math.Round(CompactScenePl1Slider.Value));
            CompactScenePl2Text.Text = Loc.F("{0} W", (int)Math.Round(CompactScenePl2Slider.Value));
        }
        CompactSceneGpuCoreText.Text = Loc.F("{0} MHz", NvidiaGpuManager.FormatOffset((int)Math.Round(CompactSceneGpuCoreSlider.Value)));
        CompactSceneGpuMemoryText.Text = Loc.F("{0} MHz", NvidiaGpuManager.FormatOffset((int)Math.Round(CompactSceneGpuMemorySlider.Value)));
        CompactSceneGpuThermalText.Text = AtSliderMaximum(CompactSceneGpuThermalSlider)
            ? Loc.T("Default")
            : Loc.F("{0} \u00b0C", (int)Math.Round(CompactSceneGpuThermalSlider.Value));
        CompactSceneGpuClockText.Text = AtSliderMaximum(CompactSceneGpuClockSlider)
            ? Loc.T("No cap")
            : Loc.F("{0} MHz", (int)Math.Round(CompactSceneGpuClockSlider.Value));
    }

    /// <summary>The top of a bounded range means "leave it to the driver", which is stored as zero.</summary>
    private static bool AtSliderMaximum(Slider slider) =>
        Math.Abs(slider.Value - slider.Maximum) < 0.5;

    private void RefreshCompactScenes()
    {
        _compactScenes = SceneStore.Load();
        BuildCompactSceneList();
    }

    private void BuildCompactSceneList()
    {
        CompactSceneList.Children.Clear();
        CompactScenesEmpty.Visibility = _compactScenes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var active = SceneStore.ActiveId;
        foreach (var scene in _compactScenes)
        {
            var name = new TextBlock
            {
                Text = scene.Name.ToUpperInvariant(),
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 210,
                VerticalAlignment = VerticalAlignment.Center
            };
            name.SetResourceReference(TextBlock.ForegroundProperty, scene.Id == active ? "AccentBrush" : "TextPrimaryBrush");

            var bar = new Border
            {
                Width = 3,
                Height = 11,
                CornerRadius = new CornerRadius(1.5),
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            bar.SetResourceReference(Border.BackgroundProperty, "AccentBrush");

            var title = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            title.Children.Add(bar);
            title.Children.Add(name);

            var titleRow = new Grid();
            titleRow.Children.Add(title);

            if (scene.Id == active)
            {
                var badge = new Border
                {
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Padding = new Thickness(6, 2, 6, 2),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(3)
                };
                badge.SetResourceReference(Border.BackgroundProperty, "AccentWashBrush");
                badge.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");

                var badgeText = new TextBlock
                {
                    Text = Loc.T("ACTIVE"),
                    FontSize = 7.5,
                    FontWeight = FontWeights.Bold
                };
                badgeText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");

                badge.Child = badgeText;
                titleRow.Children.Add(badge);
            }

            var summary = new TextBlock
            {
                Text = scene.Summary,
                FontSize = 9,
                Margin = new Thickness(0, 3, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            summary.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");

            var description = new TextBlock
            {
                Text = scene.Description,
                FontSize = 8.5,
                Margin = new Thickness(0, 3, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                Visibility = scene.Description.Length == 0 ? Visibility.Collapsed : Visibility.Visible
            };
            description.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");

            var edit = new Button
            {
                Content = Loc.T("EDIT"),
                Style = (Style)FindResource("GhostBtn"),
                FontSize = 9,
                FontWeight = FontWeights.Bold,
                Height = 28,
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            edit.Click += (_, _) => OpenCompactSceneEditor(scene);

            var apply = new Button
            {
                Content = scene.Id == active ? Loc.T("APPLIED") : Loc.T("APPLY"),
                Style = (Style)FindResource("SetupActionButtonStyle"),
                IsEnabled = scene.Id != active,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = Loc.T("Set every part of this scene now.")
            };
            if (scene.Id != active)
                apply.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "TextSecondaryBrush");
            apply.Click += (_, _) =>
            {
                SceneStore.SetActive(scene.Id);
                RefreshCompactScenes();
            };

            var separator = new Border
            {
                Height = 1,
                Margin = new Thickness(0, 8, 0, 8)
            };
            separator.SetResourceReference(Border.BackgroundProperty, "BorderSubtleBrush");

            var actions = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right
            };
            actions.Children.Add(edit);
            actions.Children.Add(apply);

            var body = new StackPanel();
            body.Children.Add(titleRow);
            body.Children.Add(summary);
            body.Children.Add(description);
            body.Children.Add(separator);
            body.Children.Add(actions);

            var card = new Border
            {
                Style = (Style)FindResource("SetupCardStyle"),
                Padding = new Thickness(12, 10, 12, 10),
                Child = body
            };

            // The running scene keeps an accent edge, so it reads at a glance in the list.
            if (scene.Id == active)
                card.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");

            CompactSceneList.Children.Add(card);
        }
    }

    private void CompactNewScene_Click(object sender, RoutedEventArgs e)
    {
        var name = "Scene";
        for (var i = 1; i < 50; i++)
        {
            var candidate = $"Scene {i}";
            if (_compactScenes.All(scene => !string.Equals(scene.Name, candidate, StringComparison.OrdinalIgnoreCase)))
            {
                name = candidate;
                break;
            }
        }

        OpenCompactSceneEditor(new Scene { Name = name });
    }

    private void OpenCompactSceneEditor(Scene scene)
    {
        _compactEditing = scene;
        _compactGpuThermalTouched = false;
        _compactGpuClockTouched = false;
        var saved = _compactScenes.Any(candidate => candidate.Id == scene.Id);

        if (_captureMode)
            CompactSceneEditor.Visibility = Visibility.Visible;
        else
            UiTransitions.SetExpanded(CompactSceneEditor, true);
        CompactSceneEditorTitle.Text = saved ? Loc.T("Editing a saved scene") : Loc.T("A new scene");
        CompactSceneDeleteButton.Visibility = saved ? Visibility.Visible : Visibility.Collapsed;

        _compactSceneFieldsLoading = true;
        try
        {
            CompactSceneNameBox.Text = scene.Name;
            CompactSceneDescriptionBox.Text = scene.Description;
            CompactSceneSelectTag(CompactSceneProfileBox, scene.Profile);
            CompactSceneSelectTag(CompactSceneFanBox, scene.SetFan ? scene.Fan : AppFanMode.Leave);
            CompactSceneSelectTag(CompactSceneCoolBoostBox,
                scene.SetCoolBoost ? (scene.CoolBoostOn ? 1 : 0) : -1);
            CompactSceneSelectTag(CompactSceneCpuBoostBox, scene.CpuBoost);
            CompactSceneSelectTag(CompactSceneAudioBox, scene.SetAudio ? scene.Audio : "");

            CompactSceneCpuToggle.IsChecked = scene.SetCpu && SettingsManager.Get("ManageCpuPower", 0) == 1;
            CompactSceneGpuToggle.IsChecked = scene.SetGpu;

            // The floor follows the negative-offsets policy, so set it before the values: a slider
            // coerces anything below its minimum, which would silently flatten a saved negative.
            CompactSceneGpuCoreSlider.Minimum = NvidiaGpuManager.MinCoreOffset;
            CompactSceneGpuMemorySlider.Minimum = NvidiaGpuManager.MinMemoryOffset;

            CompactSceneGpuCoreSlider.Value = scene.GpuCore;
            CompactSceneGpuMemorySlider.Value = scene.GpuMemory;
            CompactScenePl1Slider.Value = scene.CpuPl1 > 0 ? scene.CpuPl1 : CompactScenePl1Slider.Minimum;
            CompactScenePl2Slider.Value = scene.CpuPl2 > 0 ? scene.CpuPl2 : CompactScenePl2Slider.Minimum;
        }
        finally
        {
            _compactSceneFieldsLoading = false;
        }

        // The ceilings and the driver's ranges are read after the toggles are set.
        UpdateCompactSceneCpuLimits();
        UpdateCompactSceneFanLock();
        UpdateCompactSceneGpuBounds();

        CompactSceneGpuThermalSlider.Value = scene.GpuThermal > 0
            ? scene.GpuThermal
            : CompactSceneGpuThermalSlider.Maximum;
        CompactSceneGpuClockSlider.Value = scene.GpuClock > 0
            ? scene.GpuClock
            : CompactSceneGpuClockSlider.Maximum;

        CompactSceneCpuFields.Visibility = CompactSceneCpuToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        CompactSceneGpuFields.Visibility = scene.SetGpu ? Visibility.Visible : Visibility.Collapsed;
        UpdateCompactSceneSliderLabels();
        UpdateCompactSceneTuningNotes();

        CompactSceneEditor.BringIntoView();
        CompactSceneNameBox.Focus();
        CompactSceneNameBox.SelectAll();
    }

    private static void CompactSceneSelectTag(ComboBox box, object? tag)
    {
        box.SelectedIndex = -1;
        foreach (var item in box.Items.OfType<ComboBoxItem>())
        {
            if (Equals(item.Tag, tag))
            {
                box.SelectedItem = item;
                return;
            }
        }

        if (box.Items.Count > 0) box.SelectedIndex = 0;
    }

    private static T? CompactSceneTagOf<T>(ComboBox box) =>
        box.SelectedItem is ComboBoxItem { Tag: T value } ? value : default;

    private void CompactSaveScene_Click(object sender, RoutedEventArgs e)
    {
        if (_compactEditing is null) return;

        var name = (CompactSceneNameBox.Text ?? "").Trim();
        if (name.Length == 0)
        {
            CompactSceneEditorTitle.Text = Loc.T("A scene needs a name");
            CompactSceneNameBox.Focus();
            return;
        }

        if (_compactScenes.Any(scene => scene.Id != _compactEditing.Id &&
                                        string.Equals(scene.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            CompactSceneEditorTitle.Text = Loc.T("That name is already taken");
            CompactSceneNameBox.Focus();
            return;
        }

        _compactEditing.Name = name;
        _compactEditing.Description = (CompactSceneDescriptionBox.Text ?? "").Trim();
        _compactEditing.SetProfile = true;
        _compactEditing.Profile = CompactSceneTagOf<PowerProfile>(CompactSceneProfileBox);

        _compactEditing.Fan = CompactSceneTagOf<AppFanMode>(CompactSceneFanBox);
        _compactEditing.SetFan = _compactEditing.Fan != AppFanMode.Leave;

        var coolBoost = CompactSceneTagOf<int>(CompactSceneCoolBoostBox);
        _compactEditing.SetCoolBoost = coolBoost >= 0;
        _compactEditing.CoolBoostOn = coolBoost == 1;

        if (SettingsManager.Get("ManageCpuPower", 0) == 1)
        {
            _compactEditing.SetCpu = CompactSceneCpuToggle.IsChecked == true;
            _compactEditing.CpuBoost = CompactSceneTagOf<int>(CompactSceneCpuBoostBox);
            _compactEditing.CpuBoostName = _compactEditing.CpuBoost >= 0
                ? CpuPowerManager.CanonicalBoostModeName(
                    _compactEditing.CpuBoost,
                    (CompactSceneCpuBoostBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "")
                : "";

            if (PawnIo.HasAmdCpu)
            {
                if (_compactEditing.SetCpu && CompactSceneCpuLimitsFields.Visibility == Visibility.Visible)
                {
                    var ppt = (int)Math.Round(CompactScenePl1Slider.Value);
                    _compactEditing.CpuPl1 = AtSliderMaximum(CompactScenePl1Slider) ? 0 : ppt;
                    _compactEditing.CpuPl2 = CompactScenePl2Row.Visibility == Visibility.Visible &&
                                             !AtSliderMaximum(CompactScenePl2Slider)
                        ? (int)Math.Round(CompactScenePl2Slider.Value)
                        : 0;
                    _compactEditing.CpuTdc = CompactSceneTdcRow.Visibility == Visibility.Visible &&
                                             !AtSliderMaximum(CompactSceneTdcSlider)
                        ? (int)Math.Round(CompactSceneTdcSlider.Value)
                        : 0;
                }
                else
                {
                    _compactEditing.CpuPl1 = 0;
                    _compactEditing.CpuPl2 = 0;
                    _compactEditing.CpuTdc = 0;
                }
            }
            else if (PawnIo.HasIntelCpu)
            {
                var pl2 = (int)Math.Round(CompactScenePl2Slider.Value);
                var pl1 = Math.Min((int)Math.Round(CompactScenePl1Slider.Value), pl2);

                _compactEditing.CpuPl1 = _compactEditing.SetCpu ? pl1 : 0;
                _compactEditing.CpuPl2 = _compactEditing.SetCpu ? pl2 : 0;
                _compactEditing.CpuTdc = 0;
            }
            else
            {
                _compactEditing.CpuPl1 = 0;
                _compactEditing.CpuPl2 = 0;
                _compactEditing.CpuTdc = 0;
            }

        }

        var gpuOn = CompactSceneGpuToggle.IsChecked == true && NvidiaGpuManager.IsClockManagementEnabled();
        _compactEditing.SetGpu = gpuOn;
        _compactEditing.GpuCore = gpuOn ? (int)Math.Round(CompactSceneGpuCoreSlider.Value) : 0;
        _compactEditing.GpuMemory = gpuOn ? (int)Math.Round(CompactSceneGpuMemorySlider.Value) : 0;

        if (gpuOn && CompactSceneGpuThermalSlider.IsEnabled)
            _compactEditing.GpuThermal = AtSliderMaximum(CompactSceneGpuThermalSlider)
                ? 0
                : (int)Math.Round(CompactSceneGpuThermalSlider.Value);

        if (gpuOn && CompactSceneGpuClockSlider.IsEnabled)
            _compactEditing.GpuClock = AtSliderMaximum(CompactSceneGpuClockSlider)
                ? 0
                : (int)Math.Round(CompactSceneGpuClockSlider.Value);

        var audio = CompactSceneTagOf<string>(CompactSceneAudioBox) ?? "";
        _compactEditing.SetAudio = audio.Length > 0;
        _compactEditing.Audio = audio;

        if (_compactScenes.All(scene => scene.Id != _compactEditing.Id))
            _compactScenes.Add(_compactEditing);

        var wasActive = string.Equals(_compactEditing.Id, SceneStore.ActiveId, StringComparison.Ordinal);

        SceneStore.Save(_compactScenes);
        if (_captureMode)
            CompactSceneEditor.Visibility = Visibility.Collapsed;
        else
            UiTransitions.SetExpanded(CompactSceneEditor, false);
        _compactEditing = null;
        RefreshCompactScenes();

        // The scene that is running was just edited: re-apply it, or the machine keeps the bundle it
        // had before the change until something else happens to apply it.
        if (wasActive) SceneStore.SetActive(SceneStore.ActiveId);
    }

    private void CompactCancelScene_Click(object sender, RoutedEventArgs e)
    {
        if (_captureMode)
            CompactSceneEditor.Visibility = Visibility.Collapsed;
        else
            UiTransitions.SetExpanded(CompactSceneEditor, false);
        _compactEditing = null;
    }

    private void CompactDeleteScene_Click(object sender, RoutedEventArgs e)
    {
        if (_compactEditing is null) return;

        var answer = MessageBox.Show(
            Loc.F("Delete the scene \"{0}\"?", _compactEditing.Name),
            Loc.T("Scenes"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        _compactScenes.RemoveAll(scene => scene.Id == _compactEditing.Id);
        SceneStore.Save(_compactScenes);
        if (_captureMode)
            CompactSceneEditor.Visibility = Visibility.Collapsed;
        else
            UiTransitions.SetExpanded(CompactSceneEditor, false);
        _compactEditing = null;
        RefreshCompactScenes();
    }
    private void InitializeAppProfiles()
    {
        _appProfilesLoading = true;
        try
        {
            TogAppProfiles.IsChecked = AppProfileStore.Enabled;
        BuildNewAppSceneChoices();
            AppRunningBox.Items.Add(new ComboBoxItem
            {
                Content = Loc.T("Choose a running app"),
                IsEnabled = false
            });
            AppRunningBox.SelectedIndex = 0;
        }
        finally
        {
            _appProfilesLoading = false;
        }

        _appRules = AppProfileStore.Load();
        BuildAppProfileList();
        UpdateAppProfileActiveText();
    }

    /// <summary>The power modes this machine's firmware exposes, in Acer's order.</summary>
    private static PowerProfile[] AppProfileChoices() => AcerWmiManager.SupportedProfileChoices().ToArray();

    /// <summary>The scene a new rule applies; empty means the user has not picked one yet.</summary>
    private string SelectedNewScene() =>
        NewAppSceneBox.SelectedItem is ComboBoxItem { Tag: string sceneId } ? sceneId : "";

    private void BuildNewAppSceneChoices()
    {
        NewAppSceneBox.Items.Clear();
        NewAppSceneBox.Items.Add(new ComboBoxItem { Content = Loc.T("Choose a scene"), Tag = "" });
        foreach (var scene in SceneStore.Load())
            NewAppSceneBox.Items.Add(new ComboBoxItem { Content = scene.Name, Tag = scene.Id });

        // Default to the first saved scene so Add is one click, and never to the placeholder unless
        // the list is empty.
        NewAppSceneBox.SelectedIndex = NewAppSceneBox.Items.Count > 1 ? 1 : 0;
    }
    private void BuildAppProfileList()
    {
        _appProfilesLoading = true;
        try
        {
            AppProfileList.Children.Clear();

            if (_appRules.Count == 0)
            {
                var empty = new TextBlock
                {
                    Text = Loc.T("No rules yet. Add an app above."),
                    FontSize = 9.5,
                    Margin = new Thickness(0, 2, 0, 0)
                };
                empty.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");
                AppProfileList.Children.Add(empty);
                return;
            }

            for (var i = 0; i < _appRules.Count; i++)
                AppProfileList.Children.Add(CreateAppProfileRow(_appRules[i], i));
        }
        finally
        {
            _appProfilesLoading = false;
        }
    }

    private Border CreateAppProfileRow(AppProfileRule rule, int index)
    {
        // The bordered field is the only visible cue that the name is editable; a bare label was
        // read as text by testers.
        var name = new TextBox
        {
            Text = rule.DisplayName,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(5, 2, 5, 2),
            Tag = index,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = Loc.T("Click to rename this rule; the executable stays the same.")
        };
        name.SetResourceReference(TextBox.ForegroundProperty, "TextPrimaryBrush");
        name.SetResourceReference(TextBox.BorderBrushProperty, "BorderSubtleBrush");
        name.GotFocus += AppRuleName_GotFocus;
        name.LostFocus += AppRuleName_LostFocus;

        var executable = new TextBlock
        {
            Text = rule.Executable,
            FontSize = 8.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        executable.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");

        var remove = new Button
        {
            Content = "\u00d7",
            Style = (Style)FindResource("GhostBtn"),
            FontSize = 13,
            Padding = new Thickness(4, 0, 4, 0),
            Tag = index,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
            ToolTip = Loc.T("Remove this rule.")
        };
        remove.Click += AppRuleRemove_Click;

        var sceneChoices = SceneChoices();
        var scene = new ComboBox
        {
            Width = 190,
            Style = (Style)FindResource("CompactComboBoxStyle"),
            Tag = index,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = Loc.T("Apply a scene while this app runs. The scene carries the mode, fans, sound and any CPU/GPU tuning; the rule itself has none.")
        };
        foreach (var (id, label) in sceneChoices)
            scene.Items.Add(new ComboBoxItem { Content = label, Tag = id });
        scene.SelectedIndex = Math.Max(0, sceneChoices.FindIndex(c => c.Id == rule.SceneId));
        scene.SelectionChanged += AppRuleScene_Changed;

        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(name, 0);
        Grid.SetColumn(remove, 1);
        top.Children.Add(name);
        top.Children.Add(remove);

        var sceneRow = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        sceneRow.Children.Add(scene);

        var fileRow = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        fileRow.Children.Add(executable);

        var content = new StackPanel();
        content.Children.Add(top);
        content.Children.Add(sceneRow);
        content.Children.Add(fileRow);

        var border = new Border
        {
            Padding = new Thickness(8, 6, 6, 6),
            Margin = new Thickness(0, 4, 0, 0),
            Child = content
        };
        border.SetResourceReference(Border.BackgroundProperty, "SurfaceHoverBrush");
        border.SetResourceReference(Border.CornerRadiusProperty, "SurfaceCornerRadius");
        return border;
    }

    private void AppProfiles_Toggled(object sender, RoutedEventArgs e)
    {
        if (_appProfilesLoading) return;
        AppProfileStore.SetEnabled(TogAppProfiles.IsChecked == true);
        AppProfileChangeSignal.Notify();
    }

    /// <summary>The rule list's scene picker: empty means the rule's own mode, fans and sound.</summary>
    private static List<(string Id, string Label)> SceneChoices()
    {
        var choices = new List<(string Id, string Label)> { ("", Loc.T("Choose a scene")) };
        foreach (var scene in SceneStore.Load())
            choices.Add((scene.Id, Loc.F("{0} \u00b7 {1}", scene.Name, Loc.T(scene.Profile.ToString()))));
        return choices;
    }

    private void AppRuleScene_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_appProfilesLoading || sender is not ComboBox { Tag: int index } combo) return;
        if (index < 0 || index >= _appRules.Count) return;
        if (combo.SelectedItem is not ComboBoxItem { Tag: string sceneId }) return;

        _appRules[index].SceneId = sceneId;
        SaveAppRules();
        BuildAppProfileList();
    }

    private static void AppRuleName_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box) box.SetResourceReference(TextBox.BorderBrushProperty, "AccentBrush");
    }

    private void AppRuleName_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox field) field.SetResourceReference(TextBox.BorderBrushProperty, "BorderSubtleBrush");
        if (_appProfilesLoading || sender is not TextBox { Tag: int index } box) return;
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

        _appRules.RemoveAt(index);
        SaveAppRules();
        BuildAppProfileList();
        UpdateAppProfileStatus(Loc.T("Rule removed."));
    }

    private void AppBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Loc.T("Choose an app"),
            Filter = Loc.T("Applications (*.exe)|*.exe"),
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) != true) return;

        var executable = System.IO.Path.GetFileName(dialog.FileName);
        string? display = null;
        try { display = System.Diagnostics.FileVersionInfo.GetVersionInfo(dialog.FileName).ProductName; }
        catch { }

        AddAppRule(executable, display, SelectedNewScene());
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
                if (string.Equals(process.ProcessName, "Nitrous", StringComparison.OrdinalIgnoreCase))
                    continue;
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
            var item = new ComboBoxItem
            {
                Content = Loc.F("{0} \u00b7 {1}", app.Title, app.Executable),
                Tag = app
            };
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

        AddAppRule(app.Executable, app.Title, SelectedNewScene());
    }

    private void AddAppRule(string executable, string? displayName, string sceneId)
    {
        executable = System.IO.Path.GetFileName(executable);
        if (string.IsNullOrWhiteSpace(executable)) return;

        if (string.IsNullOrEmpty(sceneId))
        {
            UpdateAppProfileStatus(Loc.T("Pick a scene for the rule first."), warn: true);
            return;
        }

        if (_appRules.Exists(r => string.Equals(r.Executable, executable, StringComparison.OrdinalIgnoreCase)))
        {
            UpdateAppProfileStatus(Loc.F("{0} is already in the list.", executable), warn: true);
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
        BuildAppProfileList();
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
        AppProfileStatus.Visibility = string.IsNullOrWhiteSpace(message)
            ? Visibility.Collapsed
            : Visibility.Visible;
        AppProfileStatus.Foreground = (Brush)FindResource(warn ? "WarnBrush" : "SuccessBrush");
    }

    /// <summary>Shows which rule is holding the mode; the tray writes the value.</summary>
    private void UpdateAppProfileActiveText()
    {
        var active = SettingsManager.Get(AppProfileStore.ActiveKey, "");
        var text = string.IsNullOrWhiteSpace(active) ? Loc.T("No app rule active") : Loc.F("Active: {0}", active);

        if (AppProfileActiveText.Text != text)
            AppProfileActiveText.Text = text;

        AppProfileActiveText.Foreground = (Brush)FindResource(
            string.IsNullOrWhiteSpace(active) ? "TextDimBrush" : "AccentBrush");

        // The hotkey can flip the master switch from the tray; keep the dashboard in step.
        var enabled = AppProfileStore.Enabled;
        if (!_appProfilesLoading && TogAppProfiles.IsChecked != enabled)
        {
            _appProfilesLoading = true;
            TogAppProfiles.IsChecked = enabled;
            _appProfilesLoading = false;
        }
    }

    private void LoadUiScaleOptions(int saved)
    {
        _uiScaleLoading = true;
        try
        {
            var work = SystemParameters.WorkArea;
            var baseHeight = ReadWindowBaseHeight();
            UiScale110Item.IsEnabled = baseHeight * 1.10 <= work.Height - 24;
            UiScale125Item.IsEnabled = baseHeight * 1.25 <= work.Height - 24;

            var allowed = new List<int> { 90, 100 };
            if (UiScale110Item.IsEnabled) allowed.Add(110);
            if (UiScale125Item.IsEnabled) allowed.Add(125);

            var chosen = allowed.Contains(saved) ? saved : allowed[^1];
            UiScaleBox.SelectedIndex = chosen switch
            {
                90 => 0,
                110 => 2,
                125 => 3,
                _ => 1
            };

            ApplyUiScale(chosen);
            if (chosen != saved) SettingsManager.Save("UiScale", chosen);
        }
        finally
        {
            _uiScaleLoading = false;
        }
    }

    private void UiScale_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_uiScaleLoading || UiScaleBox.SelectedIndex < 0) return;

        var percent = UiScaleBox.SelectedIndex switch
        {
            0 => 90,
            2 => 110,
            3 => 125,
            _ => 100
        };

        SettingsManager.Save("UiScale", percent);
        ApplyUiScale(percent);
    }

    /// <summary>
    /// Scales the whole dashboard, not just its text: the window grows by the same factor and the
    /// root carries a LayoutTransform, so every card, plot and control stays proportional and crisp.
    /// ComboBox popups are separate windows and get the same transform through UiScaleTransform.
    /// </summary>
    private void ApplyUiScale(int percent)
    {
        var work = CurrentWorkArea();
        var baseHeight = ReadWindowBaseHeight();
        var maxScale = Math.Min((work.Height - 24) / (double)baseHeight, (work.Width - 24) / 375.0);
        var scale = percent / 100.0;

        if (scale > maxScale)
        {
            var fit = new[] { 125, 110, 100, 90 }.FirstOrDefault(p => p / 100.0 <= maxScale, 90);
            Logger.Info($"UI scale: {percent}% does not fit this screen; using {fit}%.");
            percent = fit;
            scale = percent / 100.0;

            _uiScaleLoading = true;
            try
            {
                UiScaleBox.SelectedIndex = percent switch
                {
                    90 => 0,
                    110 => 2,
                    125 => 3,
                    _ => 1
                };
            }
            finally
            {
                _uiScaleLoading = false;
            }

            SettingsManager.Save("UiScale", percent);
        }

        MinWidth = Math.Round(375 * scale);
        MaxWidth = MinWidth;
        Width = Math.Round(375 * scale);
        MinHeight = Math.Round(MinBaseHeight * scale);
        MaxHeight = Math.Max(MinHeight, work.Height - 16);
        Height = Math.Min(Math.Round(baseHeight * scale), MaxHeight);

        if (Content is FrameworkElement root)
            root.LayoutTransform = new ScaleTransform(scale, scale);

        Resources["UiScaleTransform"] = new ScaleTransform(scale, scale);
        ClampWindowToWorkArea();
    }

    private const int MinBaseHeight = 520;
    private const int MaxBaseHeight = 2000;

    private static int ReadWindowBaseHeight() =>
        Math.Clamp(SettingsManager.Get("WindowHeight", 660), MinBaseHeight, MaxBaseHeight);

    private void WindowResizeThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (Content is not FrameworkElement root ||
            root.LayoutTransform is not ScaleTransform transform)
        {
            return;
        }

        var scale = Math.Max(0.1, transform.ScaleY);
        var work = CurrentWorkArea();
        Height = Math.Clamp(Height + e.VerticalChange,
            MinBaseHeight * scale,
            Math.Max(MinBaseHeight * scale, work.Height - 16));
    }

    private void WindowResizeThumb_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (Content is not FrameworkElement root ||
            root.LayoutTransform is not ScaleTransform transform)
        {
            return;
        }

        var baseHeight = (int)Math.Round(Height / Math.Max(0.1, transform.ScaleY));
        SettingsManager.Save("WindowHeight", Math.Clamp(baseHeight, MinBaseHeight, MaxBaseHeight));
    }

    /// <summary>The work area of the screen the window is on, in WPF device-independent units.</summary>
    private Rect CurrentWorkArea()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var screen = handle != IntPtr.Zero
            ? System.Windows.Forms.Screen.FromHandle(handle)
            : System.Windows.Forms.Screen.PrimaryScreen;
        if (screen == null) return SystemParameters.WorkArea;

        var dpi = VisualTreeHelper.GetDpi(this);
        return new Rect(
            screen.WorkingArea.Left / dpi.DpiScaleX,
            screen.WorkingArea.Top / dpi.DpiScaleY,
            screen.WorkingArea.Width / dpi.DpiScaleX,
            screen.WorkingArea.Height / dpi.DpiScaleY);
    }

    private void ClampWindowToWorkArea()
    {
        if (double.IsNaN(Left) || double.IsNaN(Top)) return;

        var work = CurrentWorkArea();
        if (Width > work.Width) Width = work.Width;
        if (Height > work.Height) Height = work.Height;

        if (Left < work.Left) Left = work.Left;
        if (Top < work.Top) Top = work.Top;
        if (Left + Width > work.Right) Left = Math.Max(work.Left, work.Right - Width);
        if (Top + Height > work.Bottom) Top = Math.Max(work.Top, work.Bottom - Height);
    }

    private void OnThemeChanged()
    {
        ApplyNavColours();

        // The accent row shows the clamped accent, so it is rebuilt when the mode or accent moves.
        BuildAppearanceSwatches();
        AppearanceChangeSignal.Notify();

        // The GPU APPLY button's colour is a captured string, not a resource, so it has to be
        // re-read explicitly when the accent changes.
        if (DataContext is DashboardViewModel vm) vm.RefreshAccentColours();
    }

    /// <summary>
    /// NVML polling is only allowed while the GPU page is the visible page. Reading NVML wakes
    /// the dGPU, and no other page displays its values.
    /// </summary>
    private void UpdateGpuTelemetryScope()
    {
        if (DataContext is not DashboardViewModel vm) return;

        var visible = Visibility == Visibility.Visible && WindowState != WindowState.Minimized;

        // The Silicon page only shows GPU values on its Graphics tab; the Processor tab has no use
        // for NVAPI polling. The DASH card still needs it.
        var graphicsTab = _activeNavIndex == 1 && SiliconGraphicsTab?.IsChecked == true;
        vm.SetGpuTelemetryActive(visible && (_activeNavIndex == 0 || graphicsTab));

        // The clock plot lives on the Processor tab, and only that tab samples it.
        var processorTab = _activeNavIndex == 1 && SiliconProcessorTab?.IsChecked == true;
        vm.SetCpuTelemetryActive(visible && processorTab);
        vm.RefreshHistoryFromTray();
    }

    /// <summary>The SILICON page holds CPU and GPU tuning; the two tabs pick which one is on screen.</summary>
    private void SiliconTab_Checked(object sender, RoutedEventArgs e)
    {
        if (GpuProcessorPanel is null || GpuGraphicsPanel is null || GpuScroller is null) return;

        var processor = SiliconProcessorTab.IsChecked == true;
        GpuProcessorPanel.Visibility = processor ? Visibility.Visible : Visibility.Collapsed;
        GpuGraphicsPanel.Visibility = processor ? Visibility.Collapsed : Visibility.Visible;

        var tabIndex = processor ? 0 : 1;
        if (!_captureMode && _lastSiliconTabIndex >= 0 && tabIndex != _lastSiliconTabIndex)
            UiTransitions.SlideX(processor ? GpuProcessorPanel : GpuGraphicsPanel, tabIndex > _lastSiliconTabIndex ? 14 : -14, 150);
        _lastSiliconTabIndex = tabIndex;

        UpdateGpuTelemetryScope();
        GpuScroller.ScrollToTop();
    }

    private void NavDashBtn_Click(object sender, RoutedEventArgs e) => SetActiveNav(0);
    private void NavGpuBtn_Click(object sender, RoutedEventArgs e) => SetActiveNav(1);
    private void NavKeyboardBtn_Click(object sender, RoutedEventArgs e) => SetActiveNav(2);
    private void NavScenesBtn_Click(object sender, RoutedEventArgs e) => SetActiveNav(3);
    private void NavSetBtn_Click(object sender, RoutedEventArgs e) => SetActiveNav(4);

    private void OpenLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string url }) AppLinks.Open(url);
    }

    private void Window_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (DataContext is DashboardViewModel vm)
            vm.SetTelemetryEnabled(Visibility == Visibility.Visible && WindowState != WindowState.Minimized);

        UpdateGpuTelemetryScope();

        if (Visibility == Visibility.Visible)
        {
            RefreshDashboardState();
            SyncFnBrightnessHint();
        }
    }

    public void RefreshDashboardState()
    {
        var isOnline = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus ==
                       System.Windows.Forms.PowerLineStatus.Online;
        var powerColor = (Brush)FindResource(isOnline ? "DangerBrush" : "SuccessBrush");
        var powerText = isOnline ? Loc.T("AC POWER") : Loc.T("BATTERY");

        var acGeom = Geometry.Parse("M16,7V3H14V7H10V3H8V7C8,10 9.79,11.4 11,11.83V16H13V11.83C14.21,11.4 16,10 16,7M10,18H14V22H10V18Z");
        var battGeom = Geometry.Parse("M16.67,4H15V2H9V4H7.33A1.33,1.33 0 0,0 6,5.33V20.67C6,21.4 6.6,22 7.33,22H16.67A1.33,1.33 0 0,0 18,20.67V5.33C18,4.6 17.4,4 16.67,4Z");

        var powerChanged = _compactPillOnline.HasValue && _compactPillOnline.Value != isOnline;
        _compactPillOnline = isOnline;
        DashPowerPillBorder.BorderBrush = powerColor;
        DashPowerPillIcon.Fill = powerColor;
        DashPowerPillText.Foreground = powerColor;
        DashPowerPillText.Text = powerText;
        DashPowerPillIcon.Data = isOnline ? acGeom : battGeom;
        if (powerChanged) IconMotion.PlayEnter(DashPowerPillIcon);

        var activeMode = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);
        var activeFan = Enum.TryParse(SettingsManager.Get("LastFanMode", "Auto"), out FanProfile f) ? f : FanProfile.Auto;
        var activeRefresh = DisplayManager.GetMode();

        BtnPowerQuiet.IsChecked = activeMode == PowerProfile.Quiet;
        BtnPowerBal.IsChecked = activeMode == PowerProfile.Balanced;
        BtnPowerPerf.IsChecked = activeMode == PowerProfile.Performance;
        BtnPowerTurbo.IsChecked = activeMode == PowerProfile.Turbo;
        BtnPowerEco.IsChecked = activeMode == PowerProfile.Eco;

        BtnFanAuto.IsChecked = activeFan == FanProfile.Auto;
        BtnFanMax.IsChecked = activeFan == FanProfile.Max;
        BtnFanCustom.IsChecked = activeFan == FanProfile.Medium;

        SyncRefreshControls();

        if (DataContext is DashboardViewModel vm)
        {
            vm.RefreshPowerAvailability(isOnline);
            vm.ActivePowerProfile = activeMode;
            vm.IsCustomFanEnabled = activeFan == FanProfile.Medium;
            vm.WhisperModeActive = WhisperMode.IsActiveFor(activeMode);

            // The tray applies the new profile's offsets on a hotkey or AC/DC change.
            // Reflect the live values so the sliders match what is actually applied.
            if (vm.ManageGpuClocks)
                vm.RefreshGpuOffsets();
        }

        if (TxtHkCycle != null)
        {
            TxtHkCycle.Text = HotkeyBinding.Format(SettingsManager.Get("Hotkey_CyclePower", ""));
            TxtHkCycleScene.Text = HotkeyBinding.Format(SettingsManager.Get("Hotkey_CycleScene", ""));
            TxtHkDash.Text = HotkeyBinding.Format(SettingsManager.Get("Hotkey_Dashboard", ""));
            TxtHkAppProfiles.Text = HotkeyBinding.Format(SettingsManager.Get("Hotkey_AppProfiles", ""));
            TxtHkFan.Text = HotkeyBinding.Format(SettingsManager.Get("Hotkey_CycleFan", ""));
            TxtHkScreenSync.Text = HotkeyBinding.Format(SettingsManager.Get("Hotkey_ScreenSync", ""));
            TxtHkSoundSync.Text = HotkeyBinding.Format(SettingsManager.Get("Hotkey_SoundSync", ""));
            TxtHkEffect.Text = HotkeyBinding.Format(SettingsManager.Get("Hotkey_NextEffect", ""));
            TxtHkMute.Text = HotkeyBinding.Format(SettingsManager.Get("Hotkey_MuteMic", ""));
            TxtHkOverlay.Text = HotkeyBinding.Format(SettingsManager.Get("Hotkey_ToggleOverlay", ""));

            var nvidiaBinding = SettingsManager.Get("Hotkey_NvidiaApp", "");
            TxtHkNvidia.Text = HotkeyBinding.Format(nvidiaBinding);

            // The GPU page shows the same binding next to its OPEN button.
            if (DataContext is DashboardViewModel hotkeys)
                hotkeys.NvidiaHotkeyText = string.IsNullOrWhiteSpace(nvidiaBinding)
                    ? string.Empty
                    : Loc.F("Hotkey: {0}", HotkeyBinding.Format(nvidiaBinding));
        }

        var profileChanged =
            activeMode != _lastSyncedPowerMode || activeFan != _lastSyncedFanMode;

        _lastSyncedPowerMode = activeMode;
        _lastSyncedFanMode = activeFan;
        _lastSyncedRefreshMode = activeRefresh;

        // CoolBoost hides in Max, and a mode change can reset it, so show what the firmware holds.
        UpdateCoolBoostVisibility();
        if (_coolBoostAvailable && profileChanged) RefreshCoolBoost();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _savedWindowOpacity = Math.Clamp(SettingsManager.Get("WindowOpacity", 100), 90, 100) / 100.0;
        if (!_captureMode && WindowTransitionSettings.EffectiveEnabled)
        {
            Opacity = 0.0;
            _fadeInPending = true;
        }

        Topmost = SettingsManager.Get("IsPinned", false);

        var top = SettingsManager.Get("WindowTop", -9999);
        var left = SettingsManager.Get("WindowLeft", -9999);
        if (top != -9999 && left != -9999)
        {
            Top = top;
            Left = left;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        // The saved scale was applied before the window had a handle; re-apply it now that the real
        // screen and DPI are known, so a 125% choice cannot hang off a shorter display.
        ApplyUiScale(SettingsManager.Get("UiScale", 100));

        // The saved position can belong to a monitor that is no longer connected. Wait until
        // layout has produced a real window rect, then recover if necessary.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(EnsureWindowVisible));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out Win32Rect rect);

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr hWnd);

    // --- Sticky keys ---------------------------------------------------------------------
    // A Windows accessibility setting, not firmware: Acer's toggle flips SKF_STICKYKEYSON in the
    // same per-user preference. The two calls below are the documented way to read and change it.

    [StructLayout(LayoutKind.Sequential)]
    private struct StickyKeysState
    {
        public uint cbSize;
        public uint dwFlags;
    }

    private const uint SpiGetStickyKeys = 0x003A;
    private const uint SpiSetStickyKeys = 0x003B;
    private const uint SpifUpdateIniFile = 0x01;
    private const uint SpifSendChange = 0x02;
    private const uint SkfStickyKeySon = 0x00000001;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(
        uint uiAction, uint uiParam, ref StickyKeysState pvParam, uint fWinIni);

    private bool _stickyKeysLoading = true;

    private void InitializeStickyKeys()
    {
        _stickyKeysLoading = true;

        try
        {
            var state = new StickyKeysState { cbSize = (uint)Marshal.SizeOf<StickyKeysState>() };
            if (SystemParametersInfo(SpiGetStickyKeys, 0, ref state, 0))
            {
                TogStickyKeys.IsChecked = (state.dwFlags & SkfStickyKeySon) != 0;
            }
            else
            {
                TogStickyKeys.IsEnabled = false;
                TogStickyKeys.ToolTip = Loc.T("Windows did not report the sticky keys setting.");
                Logger.Warn("Sticky Keys: the setting could not be read.");
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("Sticky Keys: could not read the setting.", ex);
        }

        _stickyKeysLoading = false;
    }

    private void StickyKeys_Toggled(object sender, RoutedEventArgs e)
    {
        if (_stickyKeysLoading) return;

        try
        {
            // Read first: the flags carry other preferences (confirmation, sound) that must survive.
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
        if (_windowsKeyLockBusy) return;
        try
        {
            if (AcerWmiManager.GetWindowsKeyLock() is { } state) ApplyWindowsKeyLockState(state);
        }
        catch (Exception ex)
        {
            Logger.Warn("Windows key lock: could not read the setting.", ex);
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

    private void EnsureWindowVisible()
    {
        if (WindowState != WindowState.Normal) return;

        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out var rect)) return;

        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0) return;

        // The custom title bar is the top 50 px. Require a usable strip of it to be inside a
        // monitor's work area; a fully off-screen or mostly hidden window gets recentered.
        var titleHeight = Math.Min(50, height);
        var titleTop = rect.Top;

        foreach (var screen in System.Windows.Forms.Screen.AllScreens)
        {
            var area = screen.WorkingArea;
            var left = Math.Max(rect.Left, area.Left);
            var right = Math.Min(rect.Right, area.Right);
            var top = Math.Max(titleTop, area.Top);
            var bottom = Math.Min(titleTop + titleHeight, area.Bottom);

            if (right - left >= Math.Min(120, width) && bottom - top >= 24)
                return;
        }

        // Nothing usable is on screen. Center on the primary work area in WPF's DIP space.
        WindowStartupLocation = WindowStartupLocation.Manual;
        var workArea = SystemParameters.WorkArea;
        var windowWidth = ActualWidth > 0 ? ActualWidth : Width;
        var windowHeight = ActualHeight > 0 ? ActualHeight : Height;

        Left = workArea.Left + Math.Max(0, (workArea.Width - windowWidth) / 2);
        Top = workArea.Top + Math.Max(0, (workArea.Height - windowHeight) / 2);
        Logger.Info($"Dashboard: recovered the window from ({rect.Left},{rect.Top}) to ({Left:0},{Top:0}).");
    }

    /// <summary>
    /// Keeps the machine and screen awake. The saved value is what the tray applies on its own thread, so
    /// the request survives this window closing; this process applies it too for an instant response.
    /// </summary>
    private void KeepAwake_Toggled(object sender, RoutedEventArgs e)
    {
        if (_keepAwakeLoading) return;

        var on = BtnKeepAwake.IsChecked == true;
        SettingsManager.Save("KeepAwake", on ? 1 : 0);
        KeepAwake.Apply(on);
        IconMotion.PlayOn(BtnKeepAwake);
    }

    private void PinTop_Toggled(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) IconMotion.PlayOn(BtnPinTop);
    }

    /// <summary>Appearance: the binding has already updated the view model; the value is remembered here.</summary>
    private bool _setupTabLoading;

    /// <summary>
    /// SETUP shows one category at a time. The tabs are pinned above the scroller, so the header and the
    /// categories stay reachable however long the selected one is.
    /// </summary>
    private void SetupTab_Checked(object sender, RoutedEventArgs e)
    {
        if (SetupPowerPanel is null) return;

        var power = SetupPowerTab.IsChecked == true;
        var system = SetupSystemTab.IsChecked == true;
        var keyboard = SetupKeyboardTab.IsChecked == true;
        var sound = SetupSoundTab.IsChecked == true;
        var about = SetupAboutTab.IsChecked == true;

        SetupPowerPanel.Visibility = power ? Visibility.Visible : Visibility.Collapsed;
        SetupSystemPanel.Visibility = system ? Visibility.Visible : Visibility.Collapsed;
        SetupKeyboardPanel.Visibility = keyboard ? Visibility.Visible : Visibility.Collapsed;
        SetupSoundPanel.Visibility = sound ? Visibility.Visible : Visibility.Collapsed;
        SetupAboutPanel.Visibility = about ? Visibility.Visible : Visibility.Collapsed;
        SetupAppearancePanel.Visibility = !power && !system && !keyboard && !sound && !about
            ? Visibility.Visible
            : Visibility.Collapsed;

        var tabIndex = power ? 0 : system ? 1 : keyboard ? 2 : sound ? 3 : about ? 5 : 4;
        var activePanel = power ? SetupPowerPanel
            : system ? SetupSystemPanel
            : keyboard ? SetupKeyboardPanel
            : sound ? SetupSoundPanel
            : about ? SetupAboutPanel
            : SetupAppearancePanel;
        if (!_setupTabLoading && !_captureMode && _lastSetupTabIndex >= 0 && tabIndex != _lastSetupTabIndex)
            UiTransitions.SlideX(activePanel, tabIndex > _lastSetupTabIndex ? 14 : -14, 150);
        _lastSetupTabIndex = tabIndex;

        if (power)
        {
            RefreshBatteryCalibration();

            // The Auto-Switch pickers are built when the category is opened, not only when the ctor
            // happens to restore Power as the saved tab - otherwise they stayed empty in real use.
            BuildAutoSwitchSceneChoices();
        }

        if (_setupTabLoading) return;

        SettingsScroller.ScrollToTop();

        if (!_captureMode)
        {
            SettingsManager.Save("SetupTab",
                power ? "Power" : system ? "System" : keyboard ? "Keyboard" : sound ? "Sound" : about ? "About" : "Appearance");
        }
    }

    private int _calibrationTick;

    /// <summary>
    /// Shows the calibration card only where the controller reports the function. The mode runs in
    /// the controller: it drains the pack to empty and charges it back to full, then clears the flag.
    /// </summary>
    private void RefreshBatteryCalibration()
    {
        if (BatteryCalibrationCard is null) return;

        if (AcerWmiManager.GetBatteryCalibration() is not { Supported: true } calibration)
        {
            BatteryCalibrationCard.Visibility = Visibility.Collapsed;
            return;
        }

        var onAc = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus ==
                   System.Windows.Forms.PowerLineStatus.Online;

        BatteryCalibrationCard.Visibility = Visibility.Visible;
        BatteryCalibrationButton.Content = calibration.Active ? Loc.T("STOP CALIBRATION") : Loc.T("START CALIBRATION");
        BatteryCalibrationButton.IsEnabled = calibration.Active || onAc;
        BatteryCalibrationStatus.Text = calibration.Active
            ? Loc.T("Running. The controller stops on its own once the pack is full.")
            : onAc
                ? Loc.T("Not running. Start it when the machine can be left alone.")
                : Loc.T("Not running. Plug in the adapter to start a calibration.");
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
            BatteryCalibrationStatus.Text = Loc.T("The controller refused the request.");
        RefreshBatteryCalibration();
    }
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

    private void SelectSetupTab(string? name)
    {
        var tab = name switch
        {
            "System" => SetupSystemTab,
            "Keyboard" or "Keys" => SetupKeyboardTab,
            "Sound" or "Microphone" => SetupSoundTab,
            "Appearance" or "Theme" => SetupAppearanceTab,
            "About" => SetupAboutTab,
            _ => SetupPowerTab
        };

        tab.IsChecked = true;

        if (tab == SetupPowerTab) BuildAutoSwitchSceneChoices();
        if (tab == SetupKeyboardTab) RefreshWindowsKeyLock();
    }

    private void Scrollbars_Toggled(object sender, RoutedEventArgs e)
    {
        var show = TogScrollbars.IsChecked == true;
        SettingsManager.Save("ShowScrollbars", show ? 1 : 0);
        ApplyScrollbarMode(show);
    }

    /// <summary>
    /// Appearance: shows or hides the scrollbar on the four pages. Hidden only takes the bar away -
    /// the wheel, the keyboard and touch panning still scroll the page.
    /// </summary>
    private void ApplyScrollbarMode(bool show)
    {
        var mode = show ? System.Windows.Controls.ScrollBarVisibility.Auto
                        : System.Windows.Controls.ScrollBarVisibility.Hidden;

        DashPage.VerticalScrollBarVisibility = mode;
        GpuScroller.VerticalScrollBarVisibility = mode;
        KeyboardPage.VerticalScrollBarVisibility = mode;
        SettingsScroller.VerticalScrollBarVisibility = mode;

        Logger.Info($"Appearance: scrollbar {(show ? "shown" : "hidden")} on the four pages.");
    }

    private void Window_Activated(object sender, EventArgs e)
    {
        SyncFnBrightnessHint();
        RefreshWindowsKeyLock();

        // A monitor may have been plugged in, unplugged or switched while the window was in the background.
        RefreshDisplaySummary();

        // The DTS preset follows the audio jack, so the sound card may be showing another output now.
        if (SoundSection.Visibility == Visibility.Visible) RefreshTrueHarmony();
        RefreshMicrophone(force: true);
    }

    /// <summary>
    /// Reads the EC backlight level once, on LIGHT open or window activation, and explains a
    /// difference from the saved preset. This is deliberately not polled: each call opens the HID
    /// and performs three exchanges, which is too much to do continuously.
    /// </summary>
    private void SyncFnBrightnessHint()
    {
        if (KeyboardPage.Visibility != Visibility.Visible) return;

        if (!_keyboardAvailable || _syncEnabled)
        {
            HideFnBrightnessHints();
            return;
        }

        if (_fnBrightnessReading) return;
        if ((DateTime.UtcNow - _lastFnBrightnessReadUtc).TotalMilliseconds < 1500) return;

        _fnBrightnessReading = true;
        _lastFnBrightnessReadUtc = DateTime.UtcNow;

        _ = Task.Run(() =>
        {
            var level = AcerWmiManager.GetKeyboardBacklightTimeout()?.Brightness;

            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _fnBrightnessReading = false;
                    ApplyFnBrightnessHint(level);
                }));
            }
            catch (InvalidOperationException)
            {
                _fnBrightnessReading = false;
            }
            catch (TaskCanceledException)
            {
                _fnBrightnessReading = false;
            }
        });
    }

    private void ApplyFnBrightnessHint(int? level)
    {
        if (!_keyboardAvailable || _syncEnabled || level is not int value)
        {
            HideFnBrightnessHints();
            return;
        }

        _fnBrightnessLevel = value;

        var text = Loc.F("Fn keys are at {0}%. Moving this slider applies the saved preset.", value);
        GlobalFnBrightnessHint.Text = text;
        // The register only has the five steps, so compare like with like or a 43% slider would
        // keep reporting a difference after it has been applied.
        GlobalFnBrightnessHint.Visibility =
            value != AcerWmiManager.NearestKeyboardBrightness(_globalBrightness)
                ? Visibility.Visible
                : Visibility.Collapsed;

        AreaFnBrightnessHint.Text = text;
        AreaFnBrightnessHint.Visibility =
            value != AcerWmiManager.NearestKeyboardBrightness(_keyboardBrightness)
                ? Visibility.Visible
                : Visibility.Collapsed;
    }

    private void HideFnBrightnessHints()
    {
        if (GlobalFnBrightnessHint != null) GlobalFnBrightnessHint.Visibility = Visibility.Collapsed;
        if (AreaFnBrightnessHint != null) AreaFnBrightnessHint.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// The Fn register and the lighting controller's brightness are separate on a model with a
    /// controller: Fn writes the EC, the sliders write the controller. The hint promises that
    /// moving a slider applies the saved preset, so the EC level is written too; without this the
    /// hint returned on every reopen because the Fn level never changed.
    /// </summary>
    private void PushFnBrightness(int level)
    {
        if (IgnoreLightingChanges || _syncEnabled || !_keyboardAvailable) return;

        // Null means the EC register could not be read on this model, so there is nothing to keep
        // in step and no point paying for an HID open on every slider move.
        if (_fnBrightnessLevel is null) return;

        // The register has five steps; writing 43 stores 50, so compare and cache the snapped value.
        level = AcerWmiManager.NearestKeyboardBrightness(level);
        if (_fnBrightnessLevel == level) return;

        _fnBrightnessPending = level;
        _fnBrightnessTimer.Stop();
        _fnBrightnessTimer.Start();
    }

    private void FlushFnBrightness()
    {
        _fnBrightnessTimer.Stop();
        if (_fnBrightnessPending is not { } level) return;
        _fnBrightnessPending = null;

        // Each write opens the EC HID and takes ~60-100 ms, so keep it off the UI thread.
        _ = Task.Run(() =>
        {
            var written = AcerWmiManager.SetKeyboardBrightness(level);
            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!written) return;
                    _fnBrightnessLevel = level;
                    HideFnBrightnessHints();
                }));
            }
            catch (InvalidOperationException) { }
            catch (TaskCanceledException) { }
        });
    }

    private void Window_Deactivated(object sender, EventArgs e)
    {
        if (Topmost || _isDialogOpen) return;

        // A modal prompt (MessageBox, file dialog) disables its owner window while it is open.
        // Minimizing on that deactivation leaves the card hidden behind the prompt when it closes.
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero && !IsWindowEnabled(handle)) return;

        WindowState = WindowState.Minimized;
    }

    private void OnCompactClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_closeFadeDone && !_captureMode && WindowTransitionSettings.EffectiveEnabled &&
            IsVisible && WindowState != WindowState.Minimized)
        {
            e.Cancel = true;
            if (_closeFadeActive) return;

            _closeFadeActive = true;
            var startAlpha = (byte)Math.Clamp(Math.Round(Opacity * 255.0), 0.0, 255.0);
            _windowFade.Cancel();
            _windowFade.Start(
                startAlpha,
                0,
                showing: false,
                alpha => Opacity = alpha / 255.0,
                () =>
                {
                    _closeFadeDone = true;
                    _closeFadeActive = false;
                    Close();
                });
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _windowFade.Cancel();
        base.OnClosed(e);
        _overlayOpacityDebouncer.Flush();
        _overlayOpacityDebouncer.Dispose();
        _profileSyncTimer.Stop();
        _fnBrightnessTimer.Stop();
        SystemEvents.PowerModeChanged -= OnPowerStateChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        StateChanged -= Window_StateChanged;
        SettingsManager.Save("WindowTop", (int)Top);
        SettingsManager.Save("WindowLeft", (int)Left);
        SettingsManager.Save("IsPinned", Topmost);

        _windowsKeyLockWait?.Unregister(null);
        _windowsKeyLockWait = null;
        _windowsKeyLockSignal?.Dispose();
        _windowsKeyLockSignal = null;

        _activeCurveWindow?.Close();
        (DataContext as DashboardViewModel)?.Dispose();
    }

    private FanCurveWindow? _activeCurveWindow;

    private void OpenCurveEditor_Click(object sender, RoutedEventArgs e)
    {
        if (_activeCurveWindow is { IsLoaded: true })
        {
            _activeCurveWindow.Activate();
            return;
        }

        _activeCurveWindow = new FanCurveWindow((DashboardViewModel)DataContext)
        {
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.Manual
        };

        var currentLeft = double.IsNaN(Left)
            ? (SystemParameters.WorkArea.Width / 2) - (Width / 2)
            : Left;
        var currentTop = double.IsNaN(Top)
            ? (SystemParameters.WorkArea.Height / 2) - (Height / 2)
            : Top;

        var targetLeft = currentLeft - _activeCurveWindow.Width - 10;
        if (targetLeft < 0) targetLeft = currentLeft + Width + 10;

        _activeCurveWindow.Left = targetLeft;
        _activeCurveWindow.Top = currentTop;

        _activeCurveWindow.Closed += (s, args) =>
        {
            _isDialogOpen = false;
            _activeCurveWindow = null;
        };

        _isDialogOpen = true;
        _activeCurveWindow.Show();
    }

    private readonly KeyboardColor[] _zoneColors =
    {
        KeyboardColor.FromHex("#B388FF"),
        KeyboardColor.FromHex("#B388FF"),
        KeyboardColor.FromHex("#B388FF"),
        KeyboardColor.FromHex("#B388FF")
    };

    private int _keyboardBrightness = 100;
    private int _keyboardSpeed = 4;
    private KeyboardEffect _keyboardEffect = KeyboardEffect.Static;
    private bool _keyboardAvailable;
    private bool _keyboardZoned = true;
    private bool _keyboardLoading = true;

    // Global writes the same effect to both devices; the logo keeps its own values for Area.
    private KeyboardEffect _globalEffect = KeyboardEffect.Static;
    private KeyboardColor _globalColor = KeyboardColor.FromHex("#B388FF");
    private int _globalBrightness = 100;
    private int _globalSpeed = 4;

    /// <summary>Software screen/audio sync, run by the tray. The dashboard only owns the switches.</summary>
    private bool _syncEnabled;
    private string _syncSource = LightingSync.SourceScreen;
    private bool _fnBrightnessReading;
    private DateTime _lastFnBrightnessReadUtc = DateTime.MinValue;
    private string _syncTarget = LightingSync.TargetBoth;
    private bool _syncToggleUpdating;
    private bool _screenPulse;
    private bool _appearanceLoading;
    private bool _coolBoostAvailable;
    private bool _coolBoostLoading;

    private KeyboardEffect _logoEffect = KeyboardEffect.Static;
    private KeyboardColor _logoColor = KeyboardColor.FromHex("#B388FF");
    private int _logoBrightness = 100;
    private int _logoSpeed = 3;

    private bool _blinkOnModeChange;

    // The lid logo cannot be discovered from the protocol: one question settles it, and the answer
    // is remembered. -1 not answered yet, 0 absent, 1 present.
    private bool _logoCheckBusy;
    private bool _captureMode;

    private static int LogoAvailability => SettingsManager.Get("KbLogoAvailable", -1);

    /// <summary>Bumped when the test colour changes, so an old ambiguous answer is asked again.</summary>
    private const int LogoCheckRevision = 2;

    /// <summary>
    /// Only write to the lid once the user has confirmed it exists. Unknown is treated as "not
    /// yet", so a model without a logo never receives a pointless write.
    /// </summary>
    private static bool LogoIsUsable => AcerKeyboard.IsAvailable() && LogoAvailability == 1;

    // The lighting write switches the backlight back on, but the auto-off is a separate countdown
    // on the EC that only a write carrying it arms. Debounced so dragging the brightness slider
    // costs one EC exchange at the end rather than one per tick.
    private readonly DispatcherTimer _autoOffRearmTimer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(600)
    };

    /// <summary>
    /// The Fn backlight register is written from the LIGHT sliders too, but each write opens the
    /// EC HID (~60-100 ms), so a drag coalesces into one write.
    /// </summary>
    private readonly DispatcherTimer _fnBrightnessTimer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(350)
    };

    /// <summary>The level the Fn register was last seen or set to; null when it could not be read.</summary>
    private int? _fnBrightnessLevel;
    private int? _fnBrightnessPending;

    // The labels NitroSense shows, mapped onto the controller's own mode bytes. Three of them are
    // renamed by Acer: Ripple is Shifting (8), Snake is Meteor (10), Disco is Twinkling (11).
    private static readonly (string Name, KeyboardEffect Effect)[] KeyboardEffects =
    {
        ("Static", KeyboardEffect.Static),
        ("Breathing", KeyboardEffect.Breathing),
        ("Neon", KeyboardEffect.Neon),
        ("Wave", KeyboardEffect.Wave),
        ("Ripple", KeyboardEffect.Shifting),
        ("Zoom", KeyboardEffect.Zoom),
        ("Snake", KeyboardEffect.Meteor),
        ("Disco", KeyboardEffect.Twinkling)
    };

    /// <summary>
    /// The Dynamic panel's list. Static is not an animation and has its own panel, so it is not
    /// offered here, which is also how the OEM software presents it.
    /// </summary>
    private static readonly (string Name, KeyboardEffect Effect)[] DynamicEffects =
    {
        ("Breathing", KeyboardEffect.Breathing),
        ("Neon", KeyboardEffect.Neon),
        ("Wave", KeyboardEffect.Wave),
        ("Ripple", KeyboardEffect.Shifting),
        ("Zoom", KeyboardEffect.Zoom),
        ("Snake", KeyboardEffect.Meteor),
        ("Disco", KeyboardEffect.Twinkling)
    };

    /// <summary>
    /// The cover logo only implements three of them. Selecting anything else leaves it on its
    /// previous effect rather than sending a mode the firmware would silently ignore.
    /// </summary>
    private static readonly (string Name, KeyboardEffect Effect)[] LogoEffects =
    {
        ("Static", KeyboardEffect.Static),
        ("Breathing", KeyboardEffect.Breathing),
        ("Neon", KeyboardEffect.Neon)
    };

    /// <summary>The logo exposes five speed steps where the keyboard exposes nine.</summary>
    private const int LogoMaxSpeed = 5;

    /// <summary>Animated effects use the speed byte; Static ignores it in the firmware.</summary>
    private static bool IsAnimated(KeyboardEffect effect) => effect != KeyboardEffect.Static;

    /// <summary>Older builds saved Acer's internal names. Keep them meaning the same effect.</summary>
    private static string MigrateEffectName(string? saved) => saved switch
    {
        "Shifting" => "Ripple",
        "Meteor" => "Snake",
        "Twinkling" => "Disco",
        _ => saved ?? "Static"
    };

    /// <summary>Backlight auto-off choices, in seconds (0 = never).</summary>
    private static readonly (string Name, int Seconds)[] KeyboardTimeouts =
    {
        ("Never", 0),
        ("30 seconds", 30),
        ("1 minute", 60),
        ("5 minutes", 300)
    };

    private bool _keyboardTimeoutAvailable;
    private bool _keyboardAutoOffViaWmi;

    /// <summary>Brightness on models with no lighting controller: EC HID or APGeAction.</summary>
    private bool _keyboardBrightnessAvailable;
    private bool _keyboardBrightnessViaWmi;
    private int _keyboardBrightnessLevel = 100;
    private bool _brightnessSyncUpdating;

    /// <summary>
    /// The GPU thermal target and clock cap. Both are read on a background thread: NVAPI and NVML
    /// initialisation are driver calls that block for a moment, and doing them while switching to this page
    /// made that switch feel slow. The cards render when the reads land; until then they keep what they had.
    /// </summary>
    private void RefreshGpuThermalTarget()
    {
        if (_gpuLimitsReading) return;

        if (GpuPowerState.IsAsleep)
        {
            var mode = NvidiaGpuManager.TuningProfile();
            RenderGpuLimits(new GpuLimitState(
                mode,
                null,
                GpuThermalTarget.SavedFor(mode),
                GpuThermalTarget.Managing,
                null,
                null,
                GpuClockLimit.SavedFor(mode)));
            return;
        }

        _gpuLimitsReading = true;

        _ = Task.Run(() =>
        {
            GpuLimitState state;
            try
            {
                // The cards show the saved GPU tuning, which follows the tuning pointer, not the mode.
                var mode = NvidiaGpuManager.TuningProfile();
                state = new GpuLimitState(
                    mode,
                    GpuThermalTarget.Read(),
                    GpuThermalTarget.SavedFor(mode),
                    GpuThermalTarget.Managing,
                    GpuClockLimit.MaximumMhz(),
                    GpuClockLimit.CurrentCapMhz(),
                    GpuClockLimit.SavedFor(mode));
            }
            catch (Exception ex)
            {
                Logger.Warn("GPU: the limit state could not be read.", ex);
                state = new GpuLimitState(
                    NvidiaGpuManager.TuningProfile(),
                    null, 0, false, null, null, 0);
            }

            Dispatcher.InvokeAsync(() =>
            {
                _gpuLimitsReading = false;
                RenderGpuLimits(state);
            });
        });
    }

    /// <summary>
    /// Reads the BIOS MUX registers and the NVIDIA DDS status. On a DDS-capable machine the BIOS
    /// switch is not offered: the NVIDIA app changes the display live, and a stored BIOS mode would
    /// only apply at the next boot. Both reads are off the UI thread; neither writes anything.
    /// </summary>
    private void RefreshGpuMux()
    {
        if (_gpuMuxReading) return;
        _gpuMuxReading = true;

        _ = Task.Run(async () =>
        {
            GpuMuxState? state = null;
            bool? dds = null;
            try
            {
                state = await GpuMux.ReadAsync();

                // Only a mask that lists Automatic can be an Advanced Optimus machine. A mask of
                // Hybrid + Discrete is a BIOS MUX by definition (the ANV16-41 answers 3), so it is
                // shown without loading nvcpl.dll at all.
                if (state is { Supported: true, Automatic: true }) dds = NvidiaDds.IsSupported();
            }
            catch (Exception ex)
            {
                Logger.Warn("GPU MUX: the state could not be read.", ex);
            }

            await Dispatcher.InvokeAsync(() =>
            {
                _gpuMuxReading = false;
                if (DataContext is DashboardViewModel vm) vm.LoadGpuMux(state, dds);
            });
        });
    }

    private async void GpuMuxApply_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not DashboardViewModel vm || !vm.GpuMuxCanApply) return;

        var mode = vm.SelectedGpuMux;
        var answer = MessageBox.Show(
            Loc.F("Switch the GPU mode to {0}?\n\n{1}\n\nThis is stored in the firmware and only takes effect after a restart. Save your work before restarting.", GpuMux.Name(mode), GpuMux.Describe(mode)),
            Loc.T("Nitrous - GPU mode"),
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);

        if (answer != MessageBoxResult.Yes) return;

        vm.GpuMuxBusy = true;
        var result = await GpuMux.ApplyAsync(mode);
        vm.ShowGpuMuxResult(result);
    }

    private void GpuMuxRestart_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(
            Loc.T("Restart now to apply the stored GPU mode?\n\nSave your work first."),
            Loc.T("Nitrous - Restart"),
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

    private readonly record struct GpuLimitState(
        PowerProfile Mode,
        GpuThermalTarget.Limits? Thermal,
        int SavedThermal,
        bool Managing,
        int? MaximumMhz,
        int? CurrentCapMhz,
        int SavedCap);

    /// <summary>
    /// Paints the two limit sliders from a state that was read off the UI thread. The sliders are staged:
    /// nothing is written until Apply, so a slider position is a choice, not a command.
    /// </summary>
    private void RenderGpuLimits(GpuLimitState state)
    {
        if (DataContext is DashboardViewModel vm)
        {
            if (state.Thermal is { } policy)
            {
                vm.GpuThermalTargetNow = policy.Current;
                vm.GpuThermalMinimum = policy.Min;
                vm.GpuThermalMaximum = policy.Default;
                vm.GpuThermalLimit = state.SavedThermal == 0
                    ? policy.Default
                    : Math.Clamp(state.SavedThermal, policy.Min, policy.Default);
            }
            else
            {
                // Asleep or no policy: the slider cannot describe a range, so it is disabled and blank.
                vm.GpuThermalTargetNow = 0;
                vm.GpuThermalMinimum = 0;
                vm.GpuThermalMaximum = 0;
                vm.GpuThermalLimit = 0;
            }

            vm.GpuClockCapNow = state.CurrentCapMhz ?? 0;

            if (state.MaximumMhz is { } ceiling && ceiling > GpuClockLimit.FloorMhz)
            {
                vm.GpuClockMinimum = GpuClockLimit.FloorMhz;
                vm.GpuClockMaximum = ceiling;
                // The ceiling now includes the profile's offset, so a saved cap above the stock
                // maximum is a real cap and must not be flattened to the top.
                vm.GpuClockCap = state.SavedCap > 0 ? Math.Min(state.SavedCap, vm.GpuClockMaximum) : vm.GpuClockMaximum;
            }
            else
            {
                vm.GpuClockMinimum = 0;
                vm.GpuClockMaximum = 0;
                vm.GpuClockCap = 0;
            }

            vm.UpdateGpuLimitSummary();
        }

        GpuThermalHint.Text = state.Thermal is { } thermal
            ? Loc.F("Allowed {0}\u2013{1}; {1} is the driver default. Lower runs cooler and quieter at the cost of boost.", TemperatureDisplay.Short(thermal.Min), TemperatureDisplay.Short(thermal.Default))
            : Loc.T("The GPU is asleep, so the target cannot be read or set.");

        // GpuClockLimitHint is bound to GpuClockHintText: it follows the staged offset as it is dragged,
        // which is the number that used to look stale.
    }

    /// <summary>The shared "Manage GPU tuning" switch changed: apply the profile's values, then re-read.</summary>
    private void GpuTuning_Toggled(object sender, RoutedEventArgs e)
    {
        if (GpuThermalTarget.Managing && !GpuPowerState.IsAsleep)
        {
            GpuThermalTarget.Reassert(NvidiaGpuManager.TuningProfile());
            GpuClockLimit.Reassert(NvidiaGpuManager.TuningProfile());
        }

        RefreshGpuThermalTarget();
    }

    /// <summary>The profile the settings point at, falling back to what the EC reports.</summary>
    private static Nitrous.Enums.PowerProfile ActiveProfile() =>
        AcerWmiManager.GetEcPowerMode()
        ?? (Nitrous.Enums.PowerProfile)SettingsManager.Get("LastPowerMode", (int)Nitrous.Enums.PowerProfile.Performance);

    private void CpuPowerCapSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) =>
        _cpuLimits?.OnSustainedChanged();

    private void CpuPowerCapBurstSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) =>
        _cpuLimits?.OnBurstChanged();

    private void CpuPowerCapTdcSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) =>
        _cpuLimits?.OnTdcChanged();

    private async void CpuPowerCapApply_Click(object sender, RoutedEventArgs e)
    {
        if (_cpuLimits is not null) await _cpuLimits.ApplyAsync();
    }

    private async void CpuPowerCapReset_Click(object sender, RoutedEventArgs e)
    {
        if (_cpuLimits is not null) await _cpuLimits.ResetAsync();
    }

    /// <summary>
    /// Loads the saved lighting state and shows it. The keyboard's lighting interface is a
    /// separate HID device; models without it keep the card visible but disabled.
    /// </summary>
    private void InitializeKeyboardLighting()
    {
        // The old red test was ambiguous with the Performance mode. A Yes from it is cleared once;
        // the green test (revision 2) asks again, and anything but an explicit Yes falls back to
        // Keyboard for the sync target.
        if (SettingsManager.Get("KbLogoCheckRevision", 1) < LogoCheckRevision)
        {
            SettingsManager.Save("KbLogoCheckRevision", LogoCheckRevision);
            // Absent means "not answered", which is what the green test needs to run again.
            if (SettingsManager.Get("KbLogoAvailable", -1) == 1)
                SettingsManager.Delete("KbLogoAvailable");
        }

        _keyboardAvailable = KeyboardLighting.IsAvailable();

        // A model with no lighting controller gets no LIGHT tab at all. A page that can only say it
        // cannot do anything is worse than no page: it invites a click that can never work.
        if (!_keyboardAvailable)
        {
            NavKeyboardBtn.Visibility = Visibility.Collapsed;
            NavKeyboardColumn.Width = new GridLength(0);
        }

        // SMBIOS says whether the keyboard has one colour or RGB. A single-colour keyboard can
        // still have a backlight, so only the zones are withheld: offering four swatches on a
        // keyboard that cannot light them is what made this look broken on an unlisted model.
        _keyboardZoned = AcerCapabilitiesProvider.Current.Smbios.KeyboardColor is not 1;

        for (var i = 0; i < AcerKeyboard.ZoneCount; i++)
            _zoneColors[i] = KeyboardColor.FromHex(SettingsManager.Get($"KbZone{i + 1}", _zoneColors[i].ToHex()));

        _keyboardBrightness = Math.Clamp(SettingsManager.Get("KbBrightness", 100), 0, 100);

        _dynamicEffects = DynamicEffects.Where(e => KeyboardLighting.SupportsEffect(e.Effect)).ToArray();
        _keyboardEffects = KeyboardEffects.Where(e => KeyboardLighting.SupportsEffect(e.Effect)).ToArray();

        foreach (var (name, _) in _dynamicEffects)
            KeyboardEffectBox.Items.Add(Loc.T(name));

        foreach (var (name, _) in _keyboardEffects)
            GlobalEffectBox.Items.Add(Loc.T(name));

        foreach (var (name, _) in LogoEffects)
            LogoEffectBox.Items.Add(Loc.T(name));

        _keyboardEffect = LoadEffect(KeyboardEffectBox, _dynamicEffects, "KbEffect");
        _globalEffect = LoadEffect(GlobalEffectBox, _keyboardEffects, "KbGlobal_Effect");
        _logoEffect = LoadEffect(LogoEffectBox, LogoEffects, "KbLogo_Effect");

        _keyboardSpeed = Math.Clamp(
            SettingsManager.Get("KbSpeed", 4), AcerKeyboard.MinSpeed, AcerKeyboard.MaxSpeed);
        KbSpeed.Value = _keyboardSpeed;
        KbSpeedText.Text = _keyboardSpeed.ToString();

        _globalColor = KeyboardColor.FromHex(
            SettingsManager.Get("KbGlobal_Color", _zoneColors[0].ToHex()));
        _globalBrightness = Math.Clamp(SettingsManager.Get("KbGlobal_Brightness", 100), 0, 100);

        // Global speed is five steps, matching the OEM software: keyboard 1/3/5/7/9 and logo 1/2/3/4/5.
        _globalSpeed = Math.Clamp(SettingsManager.Get("KbGlobal_Speed", 3), 1, LogoMaxSpeed);
        GlobalBrightness.Value = _globalBrightness;
        GlobalBrightnessText.Text = $"{_globalBrightness}%";
        GlobalSpeed.Value = _globalSpeed;
        GlobalSpeedText.Text = _globalSpeed.ToString();

        _logoColor = KeyboardColor.FromHex(
            SettingsManager.Get("KbLogo_Color", _zoneColors[0].ToHex()));
        _logoBrightness = Math.Clamp(SettingsManager.Get("KbLogo_Brightness", 100), 0, 100);
        _logoSpeed = Math.Clamp(SettingsManager.Get("KbLogo_Speed", 3), 1, LogoMaxSpeed);
        LogoBrightness.Value = _logoBrightness;
        LogoBrightnessText.Text = $"{_logoBrightness}%";
        LogoSpeed.Value = _logoSpeed;
        LogoSpeedText.Text = _logoSpeed.ToString();

        _blinkOnModeChange = SettingsManager.Get("KbBlinkOnMode", true);
        TogBlinkOnMode.IsChecked = _blinkOnModeChange;

        // The worker lives in the tray; these switches only write the request.
        var syncEnabled = SettingsManager.Get("KbSyncEnabled", -1);
        if (syncEnabled < 0)
        {
            // Migration from the screen-only prototype.
            syncEnabled = SettingsManager.Get("KbScreenSync", 0) == 1 ? 1 : 0;
            SettingsManager.Save("KbSyncEnabled", syncEnabled);
            if (syncEnabled == 1) SettingsManager.Save("KbSyncSource", LightingSync.SourceScreen);
        }

        _syncEnabled = syncEnabled == 1;
        _syncSource = LightingSync.Normalize(
            SettingsManager.Get("KbSyncSource", LightingSync.SourceScreen));
        _syncTarget = LightingSync.NormalizeTarget(
            SettingsManager.Get("KbSyncTarget", LightingSync.TargetBoth));

        _screenPulse = SettingsManager.Get("KbScreenPulse", 0) == 1;
        TogScreenPulse.IsChecked = _screenPulse;

        var floor = Math.Clamp(SettingsManager.Get("KbSyncFloor", 0), 0, 10);
        ScreenFloor.Value = floor;
        ScreenFloorText.Text = $"{floor}%";

        var sensitivity = Math.Clamp(SettingsManager.Get("KbSoundSensitivity", 4), 1, 10);
        SoundSensitivity.Value = sensitivity;
        SoundSensitivityText.Text = sensitivity.ToString();

        var saturation = Math.Clamp(SettingsManager.Get("KbSyncSaturation", 100), 0, 200);
        ScreenSaturation.Value = saturation;
        ScreenSaturationText.Text = $"{saturation}%";

        var soundMode = SettingsManager.Get("KbSoundMode", LightingSync.SoundModeSpectrum) switch
        {
            var m when string.Equals(m, LightingSync.SoundModePeak, StringComparison.OrdinalIgnoreCase)
                => LightingSync.SoundModePeak,
            var m when string.Equals(m, LightingSync.SoundModeBeat, StringComparison.OrdinalIgnoreCase)
                => LightingSync.SoundModeBeat,
            var m when string.Equals(m, LightingSync.SoundModeVibe, StringComparison.OrdinalIgnoreCase)
                => LightingSync.SoundModeVibe,
            _ => LightingSync.SoundModeSpectrum
        };

        SoundModeBox.Items.Add(Loc.T("Peak"));
        SoundModeBox.Items.Add(Loc.T("Spectrum"));
        SoundModeBox.Items.Add(Loc.T("Beat"));
        SoundModeBox.Items.Add(Loc.T("Vibe"));
        SoundModeBox.SelectedIndex = soundMode == LightingSync.SoundModePeak ? 0
            : soundMode == LightingSync.SoundModeBeat ? 2
            : soundMode == LightingSync.SoundModeVibe ? 3
            : 1;

        SyncTargetBox.Items.Add(Loc.T("Keyboard"));
        SyncTargetBox.Items.Add(Loc.T("Keyboard + lid logo"));
        SyncTargetBox.SelectedIndex = _syncTarget == LightingSync.TargetKeyboard ? 0 : 1;

        TogScreenSync.IsChecked = _syncEnabled && _syncSource == LightingSync.SourceScreen;
        TogSoundSync.IsChecked = _syncEnabled && _syncSource == LightingSync.SourceSound;

        // The source is restored below from the saved tab. Opening the dashboard must not record
        // the tab it happens to start on: doing so overwrote a saved Area preset with Global, so
        // the next sync frame switched the keyboard back to the Global effect.

        // Restore which half of the keyboard card was last in use, before the first apply below.
        if (SettingsManager.Get("KbStyle", "Static") == "Dynamic")
            KbDynamicTab.IsChecked = true;

        PaintColourButton(GlobalColorBtn, _globalColor);
        PaintColourButton(LogoColorBtn, _logoColor);

        KeyboardBrightness.Value = _keyboardBrightness;
        KeyboardBrightnessText.Text = $"{_keyboardBrightness}%";

        // The auto-off lives on the embedded controller, not the lighting controller, so it can be
        // missing even where the zones work.
        if (SettingsManager.GetValueNames().Contains("KbTimeoutRefused"))
            SettingsManager.Delete("KbTimeoutRefused");
        var controllerTimeout = AcerWmiManager.GetKeyboardBacklightTimeout();
        _keyboardTimeoutAvailable = controllerTimeout is not null;

        // Where there is no EC HID, the same setting is a firmware timeout reachable over
        // APGeAction. It is only a 30-second on/off there, so the list is trimmed to those two.
        _keyboardAutoOffViaWmi = false;
        bool? firmwareAutoOff = null;
        if (!_keyboardTimeoutAvailable)
        {
            firmwareAutoOff = AcerWmiManager.GetKeyboardAutoOff();
            _keyboardAutoOffViaWmi = firmwareAutoOff.HasValue;
        }

        var usable = _keyboardTimeoutAvailable || _keyboardAutoOffViaWmi;

        var offeredTimeouts = _keyboardAutoOffViaWmi
            ? KeyboardTimeouts.Take(2).ToArray()
            : KeyboardTimeouts;

        foreach (var (name, _) in offeredTimeouts)
            KeyboardTimeoutBox.Items.Add(Loc.T(name));

        // The controller is the truth. NitroSense, a firmware reset or another tool can change the
        // auto-off without Nitrous knowing, and showing the saved value would then claim a state the
        // keyboard is not in. An answer that is not one of the offered values is kept as the saved
        // preference and logged rather than silently rounded to "Never".
        var savedTimeout = SettingsManager.Get("KbBacklightTimeout", 0);
        if (controllerTimeout is { } reported &&
            Array.Exists(KeyboardTimeouts, t => t.Seconds == reported.TimeoutSeconds))
        {
            savedTimeout = reported.TimeoutSeconds;
            if (savedTimeout != SettingsManager.Get("KbBacklightTimeout", 0))
                SettingsManager.Save("KbBacklightTimeout", savedTimeout);
        }
        else if (controllerTimeout is { } unexpected)
        {
            Logger.Info($"Keyboard: controller reports an auto-off of {unexpected.TimeoutSeconds}s, " +
                        "which is not one of the offered values; keeping the saved preference.");
        }
        else if (firmwareAutoOff is { } on)
        {
            savedTimeout = on ? 30 : 0;
        }

        var timeoutIndex = Array.FindIndex(KeyboardTimeouts, t => t.Seconds == savedTimeout);
        KeyboardTimeoutBox.SelectedIndex = timeoutIndex >= 0 ? timeoutIndex : 0;

        KeyboardTimeoutBox.IsEnabled = usable;
        KeyboardTimeoutBox.ToolTip = usable
            ? null
            : Loc.T("Nitrous cannot reach this setting on this model; the OEM software may still offer it.");

        // Brightness on a model with no lighting controller. The EC HID keeps it on the newer units;
        // APGeAction keeps it on the WMI-only ones. ENEK models already have it on the LIGHT page.
        var wmiBrightness = _keyboardTimeoutAvailable ? null : AcerWmiManager.GetWmiKeyboardBacklight();
        _keyboardBrightnessViaWmi = wmiBrightness is not null;

        // Learn which steps this keyboard keeps, once. henry's ANV15-41 takes off, 50 and 100 and
        // refuses 25 and 75, so the box and the beat effect were writing levels it discards.
        if (_keyboardBrightnessViaWmi)
            AcerWmiManager.ProbeKeyboardBrightnessLevels();

        _keyboardBrightnessAvailable = !_keyboardAvailable &&
            !(_keyboardBrightnessViaWmi && AcerWmiManager.KeyboardBrightnessStepsReduced) &&
            (_keyboardTimeoutAvailable || _keyboardBrightnessViaWmi);

        var savedBrightness = SettingsManager.Get("KbBrightLevel", 100);
        if (_keyboardBrightnessViaWmi && !AcerWmiManager.BacklightLevelReadbackBlind &&
            wmiBrightness is { } wmiReported &&
            AcerWmiManager.KeyboardBrightnessLevels.Contains(wmiReported.Brightness))
        {
            // The firmware's own level is the truth where it reports one of the steps.
            savedBrightness = wmiReported.Brightness;
        }

        _keyboardBrightnessLevel = AcerWmiManager.NearestKeyboardBrightness(savedBrightness);

        var brightnessLevels = AcerWmiManager.KeyboardBrightnessLevels;
        foreach (var level in brightnessLevels)
            KeyboardBrightnessBox.Items.Add(level == 0 ? Loc.T("Off") : Loc.F("{0}%", level));

        for (var i = 0; i < brightnessLevels.Count; i++)
        {
            if (brightnessLevels[i] != _keyboardBrightnessLevel) continue;

            KeyboardBrightnessBox.SelectedIndex = i;
            break;
        }

        KeyboardBrightnessCard.Visibility = _keyboardBrightnessAvailable
            ? Visibility.Visible
            : Visibility.Collapsed;
        KeyboardBrightnessBox.IsEnabled = _keyboardBrightnessAvailable;

        var brightnessSyncOn = _keyboardBrightnessAvailable
            && SettingsManager.Get("KbSyncEnabled", 0) == 1
            && string.Equals(SettingsManager.Get("KbSyncSource", ""),
                LightingSync.SourceSound, StringComparison.OrdinalIgnoreCase);

        _brightnessSyncUpdating = true;
        try
        {
            TogBrightnessSync.IsChecked = brightnessSyncOn;
            TogBrightnessAtStartup.IsChecked = SettingsManager.Get("KbBrightStartup", 0) == 1;

            var brightnessMode = SettingsManager.Get(
                "KbBrightSyncMode", LightingSync.SoundModeVibe);
            BrightnessSyncModeBox.SelectedIndex =
                string.Equals(brightnessMode, LightingSync.SoundModePeak, StringComparison.OrdinalIgnoreCase)
                    ? 2
                    : string.Equals(brightnessMode, LightingSync.SoundModeBeat, StringComparison.OrdinalIgnoreCase)
                        ? 1
                        : 0;

            var brightnessSensitivity = Math.Clamp(SettingsManager.Get("KbSoundSensitivity", 4), 1, 10);
            BrightnessSyncSensitivity.Value = brightnessSensitivity;
            BrightnessSyncSensitivityText.Text = brightnessSensitivity.ToString();
        }
        finally
        {
            _brightnessSyncUpdating = false;
        }

        UpdateBrightnessSyncUi();

        // A one-zone keyboard has no effects or colour sync to cycle; sound sync through the
        // five-step backlight is the only lighting hotkey it can offer.
        var zonedLighting = _keyboardAvailable && _keyboardZoned;
        HkScreenSyncRow.Visibility = zonedLighting ? Visibility.Visible : Visibility.Collapsed;
        HkEffectRow.Visibility = zonedLighting ? Visibility.Visible : Visibility.Collapsed;
        HkSoundSyncRow.Visibility = zonedLighting || _keyboardBrightnessAvailable
            ? Visibility.Visible
            : Visibility.Collapsed;

        UpdateZoneButtons();

        KeyboardLightingStatus.Text = !_keyboardAvailable
            ? Loc.T("Colours not reachable")
            : !_keyboardZoned
                ? Loc.T("Single-colour keyboard")
                : string.Empty;

        UpdateLightingInteractivity();
        UpdateLogoAvailability();

        // The tabs are a preset toggle: open the one that was last used, and apply it below.
        var source = SettingsManager.Get("KbLightingSource", "Area");
        if (source == "Area") LightingAreaTab.IsChecked = true;

        _keyboardLoading = false;

        // The tray applies the saved preset once at startup. Opening the dashboard must not
        // rewrite the hardware brightness: the user may have changed it with the Fn keys since,
        // and showing a window should not undo that. The controls apply on user changes below.

        // The tab/mode controls may have been initialised after the first pass; apply the final
        // sync gating once more so disabled colours and zone swatches match the loaded state.
        UpdateLightingInteractivity();
    }

    /// <summary>
    /// Selects a saved effect by its display name, tolerating the names older builds saved.
    /// </summary>
    private static KeyboardEffect LoadEffect(
        System.Windows.Controls.ComboBox box,
        IReadOnlyList<(string Name, KeyboardEffect Effect)> table,
        string settingKey)
    {
        var saved = MigrateEffectName(SettingsManager.Get(settingKey, "Static"));
        var index = 0;
        for (var i = 0; i < table.Count; i++)
        {
            if (table[i].Name != saved) continue;
            index = i;
            break;
        }

        box.SelectedIndex = index;
        return table[index].Effect;
    }

    private bool IgnoreLightingChanges => _keyboardLoading;

    /// <summary>
    /// Paints a colour chip so it shows the colour it selects. The text flips to black on light
    /// colours, because white on yellow is unreadable and the chip is the only feedback there is.
    /// </summary>
    private static void PaintColourButton(
        System.Windows.Controls.Button button, KeyboardColor color, string? text = null)
    {
        button.Background = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B));
        var luma = (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255.0;
        button.Foreground = luma > 0.55
            ? System.Windows.Media.Brushes.Black
            : System.Windows.Media.Brushes.White;
        button.Content = text ?? color.ToHex();
    }

    private void UpdateZoneButtons()
    {
        var buttons = new[] { Zone1Btn, Zone2Btn, Zone3Btn, Zone4Btn };
        for (var i = 0; i < buttons.Length; i++)
        {
            buttons[i].Background = new SolidColorBrush(
                Color.FromRgb(_zoneColors[i].R, _zoneColors[i].G, _zoneColors[i].B));
        }

        // The ALL tile shows the four zones side by side, so it reads as "the whole keyboard"
        // rather than as a fifth zone.
        ZoneAllBtn.Background = BuildZonePreview();

        // Single-colour keyboards get one chip instead of the four swatches.
        PaintColourButton(KbSingleColorBtn, _zoneColors[0]);
    }

    private System.Windows.Media.Brush BuildZonePreview()
    {
        var first = _zoneColors[0];
        var uniform = true;
        foreach (var color in _zoneColors)
        {
            if (color.R != first.R || color.G != first.G || color.B != first.B)
            {
                uniform = false;
                break;
            }
        }

        if (uniform)
            return new SolidColorBrush(Color.FromRgb(first.R, first.G, first.B));

        var brush = new LinearGradientBrush
        {
            StartPoint = new System.Windows.Point(0, 0),
            EndPoint = new System.Windows.Point(1, 0)
        };

        for (var i = 0; i < _zoneColors.Length; i++)
        {
            var color = _zoneColors[i];
            brush.GradientStops.Add(new GradientStop(
                Color.FromRgb(color.R, color.G, color.B),
                i / (double)(_zoneColors.Length - 1)));
        }

        return brush;
    }

    /// <summary>Zone colours only mean anything in the keyboard's Static panel.</summary>
    private void UpdateZoneInteractivity()
    {
        var screenSync = _syncEnabled && _syncSource == LightingSync.SourceScreen;
        var enabled = _keyboardAvailable && _keyboardZoned && KbStaticTab.IsChecked == true &&
                      !screenSync;

        Zone1Btn.IsEnabled = Zone2Btn.IsEnabled = Zone3Btn.IsEnabled = Zone4Btn.IsEnabled = enabled;
        ZoneAllBtn.IsEnabled = enabled;

        ZoneRow.Opacity = screenSync ? 0.4 : 1.0;
        SingleColourRow.Opacity = screenSync ? 0.4 : 1.0;

        // A single-colour keyboard still has a colour; offering four disabled swatches left no way
        // to set it at all.
        ZoneRow.Visibility = _keyboardZoned ? Visibility.Visible : Visibility.Collapsed;
        SingleColourRow.Visibility = _keyboardZoned ? Visibility.Collapsed : Visibility.Visible;
        KbSingleColorBtn.IsEnabled = _keyboardAvailable && !screenSync;

        var hint = screenSync
            ? Loc.T("Screen sync uses the screen's colours.")
            : null;
        Zone1Btn.ToolTip = hint ?? Loc.T("Zone 1 colour");
        Zone2Btn.ToolTip = hint ?? Loc.T("Zone 2 colour");
        Zone3Btn.ToolTip = hint ?? Loc.T("Zone 3 colour");
        Zone4Btn.ToolTip = hint ?? Loc.T("Zone 4 colour");
        ZoneAllBtn.ToolTip = hint ?? Loc.T("Set all four zones to one colour.");
        KbSingleColorBtn.ToolTip = hint ?? Loc.T("The keyboard's colour");

        ZoneHint.Text = Loc.T("This keyboard has a single colour, so one colour applies to the whole keyboard.");
        ZoneHint.Visibility = !_keyboardZoned ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Enables only what can act. Screen sync owns the colours and disables the effect list;
    /// sound sync keeps it editable so the selected effect can run with audio-driven brightness.
    /// The speed row disappears for Static because the firmware ignores it there, and the logo's
    /// colour greys to "Auto" for the two modes that cycle their own palette rather than using the
    /// colour sent.
    /// </summary>
    private void UpdateLightingInteractivity()
    {
        var syncOn = _syncEnabled;
        var screenSync = syncOn && _syncSource == LightingSync.SourceScreen;
        var soundSync = syncOn && _syncSource == LightingSync.SourceSound;

        // Screen sync owns the colours and disables the list; sound sync leaves it editable so its
        // selected effect can run while the audio drives brightness.
        var globalAnimated = IsAnimated(_globalEffect);
        var globalHasColour = _globalEffect == KeyboardEffect.Static;

        // A WMI BIOS that declares the record's input as a number still takes zone colours, but
        // has no byte for the effect or the brightness. Offering either would look like it worked.
        GlobalEffectBox.IsEnabled = _keyboardAvailable && !screenSync && KeyboardLighting.EffectsWritable;
        GlobalBrightness.IsEnabled = _keyboardAvailable && KeyboardLighting.EffectsWritable;
        GlobalEffectBox.ToolTip = KeyboardLighting.EffectsWritable
            ? null
            : Loc.T("This model's lighting takes zone colours only.");
        GlobalSpeed.IsEnabled = _keyboardAvailable && globalAnimated && (!syncOn || soundSync) &&
                                KeyboardLighting.EffectsWritable;
        GlobalSpeedRow.Visibility = globalAnimated ? Visibility.Visible : Visibility.Collapsed;

        var syncAvailable = _keyboardAvailable && _keyboardZoned;
        TogScreenSync.IsEnabled = syncAvailable;
        TogSoundSync.IsEnabled = syncAvailable;

        SoundModeRow.Visibility = syncOn && _syncSource == LightingSync.SourceSound
            ? Visibility.Visible
            : Visibility.Collapsed;
        SoundSensitivityRow.Visibility =
            (syncOn && _syncSource == LightingSync.SourceSound) ||
            (screenSync && _screenPulse)
                ? Visibility.Visible
                : Visibility.Collapsed;
        ScreenSaturationRow.Visibility = syncOn && _syncSource == LightingSync.SourceScreen
            ? Visibility.Visible
            : Visibility.Collapsed;
        ScreenPulseRow.Visibility = screenSync ? Visibility.Visible : Visibility.Collapsed;
        ScreenFloorRow.Visibility = screenSync && _screenPulse
            ? Visibility.Visible
            : Visibility.Collapsed;
        TogScreenPulse.IsEnabled = screenSync;
        SyncTargetRow.Visibility = syncOn ? Visibility.Visible : Visibility.Collapsed;

        // A model without a lid cannot follow it; fall back to the keyboard rather than writing
        // logo packets that go nowhere.
        if (!LogoIsUsable && _syncTarget == LightingSync.TargetBoth)
        {
            _syncTarget = LightingSync.TargetKeyboard;
            SyncTargetBox.SelectedIndex = 0;
            SettingsManager.Save("KbSyncTarget", _syncTarget);
        }

        SoundModeBox.IsEnabled = syncOn;
        SyncTargetBox.IsEnabled = syncOn && LogoIsUsable;
        TogScreenSync.ToolTip = !_keyboardAvailable
            ? Loc.T("This model has no lighting controller.")
            : !_keyboardZoned
                ? Loc.T("Screen sync needs the four-zone lighting controller.")
                : null;
        TogSoundSync.ToolTip = !_keyboardAvailable
            ? Loc.T("This model has no lighting controller.")
            : !_keyboardZoned
                ? Loc.T("Sound sync needs the four-zone lighting controller.")
                : null;

        // The animated effects run their own palette, so a chosen colour does nothing for either
        // device. It is greyed to "Auto" rather than left looking usable. Screen sync owns the
        // colour entirely; Sound sync uses the preset colour as its base.
        var globalColourEditable = globalHasColour && !screenSync;
        GlobalColorBtn.IsEnabled = _keyboardAvailable && globalColourEditable;
        GlobalColorBtn.ToolTip = screenSync
            ? Loc.T("Screen sync uses the screen's colours.")
            : syncOn
                ? Loc.T("Sound sync uses this as its base colour.")
                : globalHasColour
                    ? Loc.T("Keyboard and cover-logo colour")
                    : Loc.T("Only Static uses a chosen colour; the animated effects run their own palette.");
        if (globalColourEditable) PaintColourButton(GlobalColorBtn, _globalColor);
        else PaintColourButton(GlobalColorBtn, new KeyboardColor(60, 60, 60), Loc.T("Auto"));

        KbStaticTab.IsEnabled = !screenSync;
        KbDynamicTab.IsEnabled = !screenSync;
        ScreenSyncKeyboardHint.Text = screenSync
            ? Loc.T("Screen sync controls the colours; brightness is the cap.")
            : Loc.T("Sound sync follows the selected effect; the lid stays static.");
        ScreenSyncKeyboardHint.Visibility = screenSync || soundSync
            ? Visibility.Visible
            : Visibility.Collapsed;

        KeyboardEffectBox.IsEnabled = _keyboardAvailable && !screenSync && KeyboardLighting.EffectsWritable;
        KeyboardBrightness.IsEnabled = _keyboardAvailable && KeyboardLighting.EffectsWritable;
        KeyboardEffectBox.ToolTip = KeyboardLighting.EffectsWritable
            ? null
            : Loc.T("This model's lighting takes zone colours only.");
        KbSpeed.IsEnabled = _keyboardAvailable && IsAnimated(_keyboardEffect) && !screenSync &&
                            KeyboardLighting.EffectsWritable;
        KbSpeedRow.Visibility = KbDynamicTab.IsChecked == true && IsAnimated(_keyboardEffect)
            ? Visibility.Visible
            : Visibility.Collapsed;

        var logoHasColour = _logoEffect == KeyboardEffect.Static;
        var logoOwnedBySync = syncOn && _syncTarget == LightingSync.TargetBoth;
        LogoEffectBox.IsEnabled = _keyboardAvailable && !logoOwnedBySync;
        LogoBrightness.IsEnabled = _keyboardAvailable && !logoOwnedBySync;
        LogoSpeed.IsEnabled = _keyboardAvailable && IsAnimated(_logoEffect) && !logoOwnedBySync;
        LogoSpeedRow.Visibility = IsAnimated(_logoEffect) ? Visibility.Visible : Visibility.Collapsed;
        LogoColorBtn.IsEnabled = _keyboardAvailable && logoHasColour && !logoOwnedBySync;
        LogoColorBtn.ToolTip = logoOwnedBySync
            ? Loc.T("Sync is controlling the lid.")
            : logoHasColour
                ? Loc.T("Cover-logo colour")
                : Loc.T("Breathing and Neon cycle their own colours; the firmware ignores the one sent.");
        LogoCheckBtn.IsEnabled = _keyboardAvailable && !logoOwnedBySync;
        LogoCheckBtn.ToolTip = logoOwnedBySync ? Loc.T("Sync is controlling the lid.") : null;
        LogoSyncHint.Visibility = logoOwnedBySync ? Visibility.Visible : Visibility.Collapsed;

        if (logoHasColour) PaintColourButton(LogoColorBtn, _logoColor);
        else PaintColourButton(LogoColorBtn, new KeyboardColor(60, 60, 60), Loc.T("Auto"));

        UpdateZoneInteractivity();
    }

    /// <summary>
    /// Global and Area are two presets shown one at a time. Switching between them applies the one
    /// being opened, the way a preset toggle works: Global writes both devices, Area writes each
    /// device from its own saved settings.
    /// </summary>
    private void LightingTab_Checked(object sender, RoutedEventArgs e)
    {
        if (GlobalPanel == null || AreaPanel == null) return;

        var global = LightingGlobalTab.IsChecked == true;
        GlobalPanel.Visibility = global ? Visibility.Visible : Visibility.Collapsed;
        AreaPanel.Visibility = global ? Visibility.Collapsed : Visibility.Visible;

        // Not during load: the first apply is done deliberately at the end of initialisation.
        if (IgnoreLightingChanges || !_keyboardAvailable) return;

        if (!_captureMode)
            UiTransitions.SlideX(global ? GlobalPanel : AreaPanel, global ? -14 : 14, 150);

        // Lighting sync owns the LEDs while Global is open. Opening Area suspends it but keeps the
        // switches: the tray stops and the Area preset is applied. Returning to Global resumes it.
        // Sync owns the LEDs while it runs. Switching tabs only records which preset will return
        // when it is turned off; applying one now would be overwritten within a frame.
        if (_syncEnabled)
        {
            SettingsManager.Save("KbLightingSource", global ? "Global" : "Area");
            return;
        }

        if (global) ApplyGlobalLighting();
        else ApplyAreaLighting();
    }

    /// <summary>Applies both Area device configurations: keyboard and cover logo.</summary>
    private void ApplyAreaLighting(bool reportLogoFailure = true)
    {
        HideFnBrightnessHints();
        ApplyKeyboardLighting();
        ApplyLogoLighting(reportLogoFailure);
    }

    /// <summary>Area splits into the two devices the controller actually exposes.</summary>
    private void AreaTab_Checked(object sender, RoutedEventArgs e)
    {
        if (AreaKeyboardPanel == null || AreaLogoPanel == null) return;

        var keyboard = AreaKeyboardTab.IsChecked == true;
        AreaKeyboardPanel.Visibility = keyboard ? Visibility.Visible : Visibility.Collapsed;
        AreaLogoPanel.Visibility = keyboard ? Visibility.Collapsed : Visibility.Visible;

        if (!IgnoreLightingChanges && !_captureMode)
            UiTransitions.SlideX(keyboard ? AreaKeyboardPanel : AreaLogoPanel, keyboard ? -14 : 14, 140);
    }

    /// <summary>
    /// Static and Dynamic are presets too: switching applies the selected one straight away, so it
    /// does not need an unrelated edit to take effect.
    /// </summary>
    private void KbMode_Checked(object sender, RoutedEventArgs e)
    {
        if (KbStaticPanel == null || KbDynamicPanel == null) return;

        var isStatic = KbStaticTab.IsChecked == true;
        KbStaticPanel.Visibility = isStatic ? Visibility.Visible : Visibility.Collapsed;
        KbDynamicPanel.Visibility = isStatic ? Visibility.Collapsed : Visibility.Visible;

        if (!_keyboardLoading && !IgnoreLightingChanges && !_captureMode)
            UiTransitions.SlideX(isStatic ? KbStaticPanel : KbDynamicPanel, isStatic ? -14 : 14, 140);

        // Saved, because the next launch re-applies the lighting from this choice: without it a
        // Dynamic effect would come back as the Static zone colours.
        if (!_keyboardLoading) SettingsManager.Save("KbStyle", isStatic ? "Static" : "Dynamic");

        UpdateLightingInteractivity();

        if (!IgnoreLightingChanges && _keyboardAvailable && !_syncEnabled) ApplyKeyboardLighting();
    }

    private void ScreenSync_Toggled(object sender, RoutedEventArgs e)
    {
        if (!IgnoreLightingChanges && !_syncToggleUpdating)
            SetSyncToggle(LightingSync.SourceScreen, TogScreenSync.IsChecked == true);
    }

    private void ScreenPulse_Toggled(object sender, RoutedEventArgs e)
    {
        if (IgnoreLightingChanges) return;

        _screenPulse = TogScreenPulse.IsChecked == true;
        SettingsManager.Save("KbScreenPulse", _screenPulse ? 1 : 0);
        UpdateLightingInteractivity();
    }

    private void SoundSync_Toggled(object sender, RoutedEventArgs e)
    {
        if (!IgnoreLightingChanges && !_syncToggleUpdating)
            SetSyncToggle(LightingSync.SourceSound, TogSoundSync.IsChecked == true);
    }

    /// <summary>The two switches are one source: turning one on turns the other off.</summary>
    private void SetSyncToggle(string source, bool on)
    {
        _syncToggleUpdating = true;
        try
        {
            _syncEnabled = on;
            if (on) _syncSource = source;

            SettingsManager.Save("KbSyncEnabled", on ? 1 : 0);
            if (on)
            {
                SettingsManager.Save("KbSyncSource", source);
                SettingsManager.Save("KbLightingSource",
                    LightingGlobalTab.IsChecked == true ? "Global" : "Area");

                // A zero brightness would make either sync look broken; the active preset's slider
                // is the effect's cap.
                if (LightingAreaTab.IsChecked == true)
                {
                    if (_keyboardBrightness == 0)
                    {
                        _keyboardBrightness = 100;
                        KeyboardBrightness.Value = 100;
                        KeyboardBrightnessText.Text = "100%";
                        SettingsManager.Save("KbBrightness", 100);
                    }
                }
                else if (_globalBrightness == 0)
                {
                    _globalBrightness = 100;
                    GlobalBrightness.Value = 100;
                    GlobalBrightnessText.Text = "100%";
                    SettingsManager.Save("KbGlobal_Brightness", 100);
                }
            }

            TogScreenSync.IsChecked = on && source == LightingSync.SourceScreen;
            TogSoundSync.IsChecked = on && source == LightingSync.SourceSound;
        }
        finally
        {
            _syncToggleUpdating = false;
        }

        UpdateLightingInteractivity();

        KeyboardLightingStatus.Text = on
            ? source == LightingSync.SourceSound
                ? Loc.T("Sound sync — the tray follows the audio")
                : Loc.T("Screen sync — the tray follows the screen")
            : string.Empty;
    }

    private void SoundSensitivity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        var value = (int)Math.Round(e.NewValue);
        if (SoundSensitivityText != null) SoundSensitivityText.Text = value.ToString();
        if (IgnoreLightingChanges) return;

        SettingsManager.Save("KbSoundSensitivity", value);
    }

    private void ScreenSaturation_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        var value = (int)Math.Round(e.NewValue);
        if (ScreenSaturationText != null) ScreenSaturationText.Text = Loc.F("{0}%", value);
        if (IgnoreLightingChanges) return;

        SettingsManager.Save("KbSyncSaturation", value);
    }

    private void ScreenFloor_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        var value = (int)Math.Round(e.NewValue);
        if (ScreenFloorText != null) ScreenFloorText.Text = Loc.F("{0}%", value);
        if (IgnoreLightingChanges) return;

        SettingsManager.Save("KbSyncFloor", value);
    }

    private void SoundMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (IgnoreLightingChanges || SoundModeBox.SelectedIndex < 0) return;

        SettingsManager.Save("KbSoundMode", SoundModeBox.SelectedIndex switch
        {
            0 => LightingSync.SoundModePeak,
            2 => LightingSync.SoundModeBeat,
            3 => LightingSync.SoundModeVibe,
            _ => LightingSync.SoundModeSpectrum
        });
    }

    private void SyncTarget_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (IgnoreLightingChanges || SyncTargetBox.SelectedIndex < 0) return;

        _syncTarget = SyncTargetBox.SelectedIndex == 0
            ? LightingSync.TargetKeyboard
            : LightingSync.TargetBoth;
        SettingsManager.Save("KbSyncTarget", _syncTarget);
        UpdateLightingInteractivity();
    }

    private void GlobalEffect_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (IgnoreLightingChanges || GlobalEffectBox.SelectedIndex < 0)
            return;

        _globalEffect = _keyboardEffects[GlobalEffectBox.SelectedIndex].Effect;
        SettingsManager.Save("KbGlobal_Effect", _keyboardEffects[GlobalEffectBox.SelectedIndex].Name);
        UpdateLightingInteractivity();
        if (!_syncEnabled) ApplyGlobalLighting();
    }

    private void GlobalBrightness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _globalBrightness = (int)Math.Round(e.NewValue);
        if (GlobalBrightnessText != null) GlobalBrightnessText.Text = $"{_globalBrightness}%";
        if (!IgnoreLightingChanges) HideFnBrightnessHints();
        if (IgnoreLightingChanges || !_keyboardAvailable) return;

        SettingsManager.Save("KbGlobal_Brightness", _globalBrightness);
        if (_syncEnabled) return;

        ApplyGlobalLighting();
        PushFnBrightness(_globalBrightness);
    }

    private void GlobalSpeed_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _globalSpeed = (int)Math.Round(e.NewValue);
        if (GlobalSpeedText != null) GlobalSpeedText.Text = _globalSpeed.ToString();
        if (IgnoreLightingChanges || !_keyboardAvailable) return;

        SettingsManager.Save("KbGlobal_Speed", _globalSpeed);
        if (_syncEnabled) return;

        ApplyGlobalLighting();
    }

    private void GlobalColor_Click(object sender, RoutedEventArgs e)
    {
        if (_syncEnabled && _syncSource == LightingSync.SourceScreen) return;
        if (!_keyboardAvailable || (!_syncEnabled && _globalEffect != KeyboardEffect.Static)) return;
        if (PickColour(_globalColor) is not { } chosen) return;

        _globalColor = chosen;
        SettingsManager.Save("KbGlobal_Color", chosen.ToHex());
        PaintColourButton(GlobalColorBtn, chosen);

        // While sync runs it reads the colour live; a firmware write would be overwritten.
        if (!_syncEnabled) ApplyGlobalLighting();
    }

    private void LogoEffect_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (IgnoreLightingChanges || LogoEffectBox.SelectedIndex < 0) return;

        _logoEffect = LogoEffects[LogoEffectBox.SelectedIndex].Effect;
        SettingsManager.Save("KbLogo_Effect", LogoEffects[LogoEffectBox.SelectedIndex].Name);
        UpdateLightingInteractivity();
        ApplyLogoLighting();
    }

    private void LogoBrightness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _logoBrightness = (int)Math.Round(e.NewValue);
        if (LogoBrightnessText != null) LogoBrightnessText.Text = $"{_logoBrightness}%";
        if (IgnoreLightingChanges || !_keyboardAvailable) return;

        SettingsManager.Save("KbLogo_Brightness", _logoBrightness);
        ApplyLogoLighting();
    }

    private void LogoSpeed_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _logoSpeed = (int)Math.Round(e.NewValue);
        if (LogoSpeedText != null) LogoSpeedText.Text = _logoSpeed.ToString();
        if (IgnoreLightingChanges || !_keyboardAvailable) return;

        SettingsManager.Save("KbLogo_Speed", _logoSpeed);
        ApplyLogoLighting();
    }

    private void LogoColor_Click(object sender, RoutedEventArgs e)
    {
        if (!_keyboardAvailable || _logoEffect != KeyboardEffect.Static) return;
        if (PickColour(_logoColor) is not { } chosen) return;

        _logoColor = chosen;
        SettingsManager.Save("KbLogo_Color", chosen.ToHex());
        PaintColourButton(LogoColorBtn, chosen);
        ApplyLogoLighting();
    }

    private void LogoCheck_Click(object sender, RoutedEventArgs e) => RunLogoCheck();

    /// <summary>
    /// The one question the protocol cannot answer: does this model have the lid logo? Nitrous
    /// writes a conspicuous colour to the logo device and asks. The answer is remembered, and a
    /// wrong answer can be revisited from the Cover logo panel at any time.
    /// </summary>
    private void RunLogoCheck()
    {
        if (!AcerKeyboard.IsAvailable() || _logoCheckBusy || _captureMode) return;

        _logoCheckBusy = true;
        try
        {
            AcerKeyboard.SetEffect(
                KeyboardEffect.Static, 100, 0, leftwards: false,
                new KeyboardColor(0, 255, 0), AcerKeyboard.LidDevice);

            var answer = MessageBox.Show(
                Loc.T("Did the 'N' logo on the lid change to green (or another colour that is not the power mode's colour)?\n\nThe power mode colours the logo white, orange, red or violet. If it stayed on the power mode's colour, choose No.\n\nChoose Cancel and it will ask again the next time you open Lighting."),
                Loc.T("Lid logo"),
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);

            if (answer == MessageBoxResult.Yes) SettingsManager.Save("KbLogoAvailable", 1);
            else if (answer == MessageBoxResult.No) SettingsManager.Save("KbLogoAvailable", 0);
            SettingsManager.Save("KbLogoCheckRevision", LogoCheckRevision);

            UpdateLogoAvailability();

            if (LogoIsUsable) ApplyLogoLighting();
        }
        finally
        {
            _logoCheckBusy = false;
        }
    }

    /// <summary>Shows the logo controls only when the lid is known to have one.</summary>
    private void UpdateLogoAvailability()
    {
        // A WMI lighting controller has no lid device at all, so there is nothing to ask about or
        // to re-test: the panel says so and the check button is gone.
        var usable = AcerKeyboard.IsAvailable() && LogoAvailability != 0;
        LogoControlsPanel.Visibility = usable ? Visibility.Visible : Visibility.Collapsed;
        LogoUnavailablePanel.Visibility = usable ? Visibility.Collapsed : Visibility.Visible;
        LogoRecheckBtn.Visibility = AcerKeyboard.IsAvailable() ? Visibility.Visible : Visibility.Collapsed;
    }

    private void KbSpeed_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _keyboardSpeed = (int)Math.Round(e.NewValue);
        if (KbSpeedText != null) KbSpeedText.Text = _keyboardSpeed.ToString();
        if (IgnoreLightingChanges || !_keyboardAvailable) return;

        SettingsManager.Save("KbSpeed", _keyboardSpeed);
        if (!_syncEnabled) ApplyKeyboardLighting();
    }

    private void KbColor_Click(object sender, RoutedEventArgs e)
    {
        if (_syncEnabled && _syncSource == LightingSync.SourceScreen) return;
        if (!_keyboardAvailable || PickColour(_zoneColors[0]) is not { } chosen) return;

        // Dynamic sends one colour across all four zones, so the chip writes all four rather than
        // leaving the keyboard showing a gradient the chosen effect cannot express.
        for (var i = 0; i < _zoneColors.Length; i++)
        {
            _zoneColors[i] = chosen;
            SettingsManager.Save($"KbZone{i + 1}", chosen.ToHex());
        }

        UpdateZoneButtons();
        if (!_syncEnabled) ApplyKeyboardLighting();
    }

    private void BlinkOnMode_Toggled(object sender, RoutedEventArgs e)
    {
        if (IgnoreLightingChanges) return;

        _blinkOnModeChange = TogBlinkOnMode.IsChecked == true;
        SettingsManager.Save("KbBlinkOnMode", _blinkOnModeChange);
    }

    private static KeyboardColor? PickColour(KeyboardColor current)
    {
        using var dialog = CreateColourDialog(
            System.Drawing.Color.FromArgb(current.R, current.G, current.B));

        try
        {
            return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK
                ? new KeyboardColor(dialog.Color.R, dialog.Color.G, dialog.Color.B)
                : null;
        }
        finally
        {
            RememberCustomColours(dialog);
        }
    }

    /// <summary>
    /// A colour dialog with the user's saved custom colours restored. Windows keeps the "Add to
    /// Custom Colors" slots only for the lifetime of the dialog, so they are stored here.
    /// </summary>
    private static System.Windows.Forms.ColorDialog CreateColourDialog(System.Drawing.Color initial)
    {
        var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true, Color = initial };

        var saved = LoadCustomColours();
        if (saved.Length > 0)
            dialog.CustomColors = saved;

        return dialog;
    }

    private const string CustomColoursKey = "ColorCustoms";
    private const int CustomColourSlots = 16;

    private static int[] LoadCustomColours()
    {
        var saved = SettingsManager.Get(CustomColoursKey, string.Empty);
        var values = new List<int>();

        foreach (var part in saved.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (values.Count >= CustomColourSlots) break;

            if (int.TryParse(part, System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out var value))
            {
                values.Add(value);
            }
        }

        return values.ToArray();
    }

    /// <summary>
    /// Stores the dialog's palette after it closes, whatever the result: a colour added and then
    /// cancelled is still a colour the user chose and would expect to find next time.
    /// </summary>
    private static void RememberCustomColours(System.Windows.Forms.ColorDialog dialog)
    {
        var colours = dialog.CustomColors ?? Array.Empty<int>();
        SettingsManager.Save(CustomColoursKey, string.Join(",",
            colours.Take(CustomColourSlots).Select(value => value.ToString("X8"))));
    }

    private void Zone_Click(object sender, RoutedEventArgs e)
    {
        if (_syncEnabled && _syncSource == LightingSync.SourceScreen) return;
        if (!_keyboardAvailable || !_keyboardZoned ||
            sender is not System.Windows.Controls.Button { Tag: string tag } ||
            !int.TryParse(tag, out var zone))
        {
            return;
        }

        // Tag 0 is the ALL tile: one colour for every zone, which is the common case.
        var allZones = zone == 0;
        var index = zone - 1;
        if (!allZones && (index < 0 || index >= _zoneColors.Length)) return;

        var current = _zoneColors[allZones ? 0 : index];
        if (PickColour(current) is not { } chosen) return;

        if (allZones)
        {
            for (var i = 0; i < _zoneColors.Length; i++)
            {
                _zoneColors[i] = chosen;
                SettingsManager.Save($"KbZone{i + 1}", chosen.ToHex());
            }
        }
        else
        {
            _zoneColors[index] = chosen;
            SettingsManager.Save($"KbZone{zone}", chosen.ToHex());
        }

        UpdateZoneButtons();

        // The zone chips only exist in the keyboard's Static panel, so the write is the static one.
        if (!_syncEnabled) ApplyKeyboardLighting();
    }

    private void KeyboardEffect_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (IgnoreLightingChanges || KeyboardEffectBox.SelectedIndex < 0) return;

        _keyboardEffect = _dynamicEffects[KeyboardEffectBox.SelectedIndex].Effect;
        SettingsManager.Save("KbEffect", _dynamicEffects[KeyboardEffectBox.SelectedIndex].Name);
        UpdateLightingInteractivity();
        if (!_syncEnabled) ApplyKeyboardLighting();
    }

    private void KeyboardBrightness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _keyboardBrightness = (int)Math.Round(e.NewValue);
        if (KeyboardBrightnessText != null) KeyboardBrightnessText.Text = $"{_keyboardBrightness}%";
        if (!IgnoreLightingChanges) HideFnBrightnessHints();
        if (IgnoreLightingChanges || !_keyboardAvailable) return;

        SettingsManager.Save("KbBrightness", _keyboardBrightness);
        if (!_syncEnabled) ApplyKeyboardLighting();

        PushFnBrightness(_keyboardBrightness);
    }

    private void KeyboardBrightness_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_keyboardLoading || KeyboardBrightnessBox.SelectedIndex < 0) return;

        var levels = AcerWmiManager.KeyboardBrightnessLevels;
        var index = Math.Clamp(KeyboardBrightnessBox.SelectedIndex, 0, levels.Count - 1);
        var level = levels[index];

        _keyboardBrightnessLevel = level;
        SettingsManager.Save("KbBrightLevel", level);

        KeyboardBrightnessStatus.Text = AcerWmiManager.SetKeyboardBrightness(level)
            ? string.Empty
            : Loc.T("Brightness refused");
    }

    private void BrightnessStartup_Toggled(object sender, RoutedEventArgs e)
    {
        if (_keyboardLoading || _brightnessSyncUpdating || !_keyboardBrightnessAvailable) return;
        SettingsManager.Save("KbBrightStartup", TogBrightnessAtStartup.IsChecked == true ? 1 : 0);
    }

    /// <summary>
    /// Sound sync on a model whose only backlight control is the five-step brightness path. The
    /// tray worker owns the writes; this is the switch and its options.
    /// </summary>
    private void BrightnessSync_Toggled(object sender, RoutedEventArgs e)
    {
        if (_keyboardLoading || _brightnessSyncUpdating || !_keyboardBrightnessAvailable) return;

        var on = TogBrightnessSync.IsChecked == true;

        if (on && _keyboardBrightnessLevel == 0)
        {
            // A zero backlight would make the pulse invisible; 100 is also the level restored later.
            _keyboardBrightnessLevel = 100;
            SettingsManager.Save("KbBrightLevel", 100);
            KeyboardBrightnessBox.SelectedIndex = AcerWmiManager.KeyboardBrightnessLevels.Count - 1;
        }

        SettingsManager.Save("KbSyncEnabled", on ? 1 : 0);
        if (on) SettingsManager.Save("KbSyncSource", LightingSync.SourceSound);

        UpdateBrightnessSyncUi();
    }

    private void BrightnessSyncMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_keyboardLoading || _brightnessSyncUpdating) return;

        SettingsManager.Save("KbBrightSyncMode",
            BrightnessSyncModeBox.SelectedIndex switch
            {
                2 => LightingSync.SoundModePeak,
                1 => LightingSync.SoundModeBeat,
                _ => LightingSync.SoundModeVibe
            });
    }

    private void BrightnessSyncSensitivity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        var value = (int)Math.Round(e.NewValue);
        if (BrightnessSyncSensitivityText != null) BrightnessSyncSensitivityText.Text = value.ToString();
        if (_keyboardLoading || _brightnessSyncUpdating) return;

        SettingsManager.Save("KbSoundSensitivity", value);
    }

    /// <summary>
    /// Whether the five-step backlight is driven by ACPI rather than the EC HID. Cached: the probe
    /// opens the HID device and asks the firmware, which is not something to repeat per repaint.
    /// </summary>
    private bool? _brightnessBacklightIsAcpi;

    private bool BrightnessBacklightIsAcpi() => _brightnessBacklightIsAcpi ??=
        AcerWmiManager.GetKeyboardBacklightPath() == AcerWmiManager.KeyboardBacklightPath.Wmi;

    private void UpdateBrightnessSyncUi()
    {
        var on = _keyboardBrightnessAvailable && TogBrightnessSync.IsChecked == true;

        BrightnessSyncOptions.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        KeyboardBrightnessBox.IsEnabled = _keyboardBrightnessAvailable && !on;
        BrightnessSyncStatus.Text = on
            ? Loc.T("The tray is pulsing the backlight with the system audio.")
            : string.Empty;

        // Ace Knight, ANV15-51: ten of ten LatencyMon runs flagged audio latency with this effect
        // on, one or two of ten without it. The firmware traffic is the trigger there, so the
        // toggle says so instead of being a trap.
        BrightnessSyncLatencyHint.Visibility = BrightnessBacklightIsAcpi()
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private async void KeyboardTimeout_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_keyboardLoading || KeyboardTimeoutBox.SelectedIndex < 0) return;

        var seconds = KeyboardTimeouts[KeyboardTimeoutBox.SelectedIndex].Seconds;
        var previous = SettingsManager.Get("KbBacklightTimeout", 0);
        if (!Array.Exists(KeyboardTimeouts, t => t.Seconds == previous)) previous = 0;

        if (!_keyboardTimeoutAvailable)
        {
            if (!_keyboardAutoOffViaWmi) return;

            // This model keeps the setting as a firmware timeout reachable over APGeAction, and it
            // only offers 30 seconds or never. SetKeyboardAutoOff reads the value back, so a write
            // the firmware ignores is reported rather than shown as applied.
            if (AcerWmiManager.SetKeyboardAutoOff(
                    seconds != 0, _keyboardBrightnessAvailable ? _keyboardBrightnessLevel : null))
            {
                SettingsManager.Save("KbBacklightTimeout", seconds);
                KeyboardTimeoutStatus.Text = string.Empty;
            }
            else
            {
                KeyboardTimeoutStatus.Text = Loc.T("Auto-off refused");
                RestoreKeyboardTimeoutSelection(null, previous);
            }

            return;
        }

        try
        {
            if (!AcerWmiManager.SetKeyboardBacklightTimeout(
                    seconds, _keyboardBrightnessAvailable ? _keyboardBrightnessLevel : null))
            {
                KeyboardTimeoutStatus.Text = Loc.T("Auto-off refused");
                RestoreKeyboardTimeoutSelection(null, previous);
                return;
            }

            // The controller answers "done" even where it has nowhere to store an auto-off, so
            // the value it reports afterwards is the only proof the change was applied.
            var applied = await ReadKeyboardTimeoutAfterWriteAsync(seconds);

            if (applied is { } state && state.TimeoutSeconds == seconds)
            {
                SettingsManager.Save("KbBacklightTimeout", seconds);
                KeyboardTimeoutStatus.Text = string.Empty;
                return;
            }

            if (applied is { } reported)
                Logger.Warn($"Keyboard: auto-off write mismatch: attempted {seconds}s, controller reports {reported.TimeoutSeconds}s.");
            else
                Logger.Warn("Keyboard: could not read the auto-off back.");

            KeyboardTimeoutStatus.Text = Loc.T("This controller did not store the value.");
            RestoreKeyboardTimeoutSelection(applied?.TimeoutSeconds, previous);
        }
        catch (Exception ex)
        {
            Logger.Warn("Keyboard: could not set the backlight auto-off.", ex);
            KeyboardTimeoutStatus.Text = Loc.T("Auto-off change failed");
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

        _keyboardLoading = true;
        try { KeyboardTimeoutBox.SelectedIndex = index; }
        finally { _keyboardLoading = false; }
    }

    /// <summary>
    /// Reads the auto-off back until it agrees with what was written, or the attempts run out.
    /// </summary>
    private static async Task<(int Brightness, int TimeoutSeconds)?> ReadKeyboardTimeoutAfterWriteAsync(
        int wantedSeconds)
    {
        (int Brightness, int TimeoutSeconds)? last = null;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var state = AcerWmiManager.GetKeyboardBacklightTimeout();
            if (state is { } value && value.TimeoutSeconds == wantedSeconds) return state;
            if (state != null) last = state;
            if (attempt < 2) await Task.Delay(80);
        }

        return last;
    }

    private bool _usbChargingLoading = true;
    private bool _usbChargingAvailable;
    private int _usbChargingFloor = 30;

    /// <summary>
    /// Power-off USB charging is an APGeAction setting, not a misc register, and some BIOSes only
    /// implement part of that class. When it does not answer the controls stay disabled.
    /// </summary>
    private void InitializeUsbCharging()
    {
        foreach (var floor in AcerWmiProtocol.UsbChargingFloors)
            UsbChargingFloorBox.Items.Add(Loc.F("{0}%", floor));

        var state = AcerWmiManager.GetUsbCharging();
        _usbChargingAvailable = state.HasValue;

        TogUsbCharging.IsEnabled = _usbChargingAvailable;
        UsbChargingFloorBox.IsEnabled = _usbChargingAvailable;

        if (state is { } current)
        {
            _usbChargingFloor = current.Floor ?? 30;
            TogUsbCharging.IsChecked = current.On;
            UsbChargingFloorBox.SelectedIndex =
                Array.IndexOf(AcerWmiProtocol.UsbChargingFloors, _usbChargingFloor);
        }
        else
        {
            UsbChargingFloorBox.SelectedIndex =
                Array.IndexOf(AcerWmiProtocol.UsbChargingFloors, 30);
            TogUsbCharging.ToolTip =
                Loc.T("Nitrous cannot reach this setting on this model; the OEM software may still offer it.");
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
            Logger.Warn("USB charging: could not apply the setting.", ex);
        }
    }

    private bool _lcdOverdriveLoading = true;
    private bool _lcdOverdriveBusy;
    private bool _lcdOverdriveAvailable;

    /// <summary>
    /// LCD overdrive is a panel property, not a model one: the firmware answers 0xFF for panels
    /// that do not have it, so the control is hidden rather than disabled. A control that can
    /// never do anything is clutter, and a disabled one still invites a click.
    ///
    /// A panel without overdrive can also answer 0, which is exactly what a panel that has it and
    /// has it switched off reports. The two cannot be told apart by reading, so the question is
    /// settled the first time a change is asked for: the firmware is written, then read back, and
    /// a panel that ignores the write is remembered as not supporting it.
    /// </summary>
    private void InitializeLcdOverdrive()
    {
        var state = AcerWmiManager.GetLcdOverdrive();

        // Reporting overdrive on is proof the panel has it, so a stale refusal is cleared.
        if (state is { Supported: true, On: true })
            SettingsManager.Save("LcdOverdriveRefused", 0);

        if (state is { } reported)
            Logger.Info($"LCD overdrive: firmware reports supported={reported.Supported}, " +
                        $"on={reported.On}.");
        else
            Logger.Warn("LCD overdrive: the firmware did not answer.");

        var refused = SettingsManager.Get("LcdOverdriveRefused", 0) == 1;
        _lcdOverdriveAvailable = state is { Supported: true } && !refused;

        if (state is { Supported: true, On: var on })
            TogLcdOverdrive.IsChecked = on;

        // The control exists only when it can actually work. A panel with no overdrive, a firmware
        // that does not answer, and a write the panel ignored all leave the row showing the
        // refresh list alone, rather than a control that cannot do anything.
        SetLcdOverdriveVisible(_lcdOverdriveAvailable);

        _lcdOverdriveLoading = false;
    }

    private void SetLcdOverdriveVisible(bool visible)
    {
        // The row is collapsed as a whole, so the card closes up rather than leaving a gap where
        // the control would have been. Nothing else has to move: each row owns its own line.
        LcdOverdriveRow.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// The card exists only where the firmware advertises the feature (SMBIOS 0x0D or the misc 8
    /// switch). The probe touches WMI, so it runs off the UI thread.
    /// </summary>
    private void InitializeBootLogo()
    {
        _ = Task.Run(() =>
        {
            if (!BootLogo.IsSupported) return;

            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    BootLogoCard.Visibility = Visibility.Visible;
                    RefreshBootLogo();
                }));
            }
            catch (InvalidOperationException) { }
        });
    }

    /// <summary>
    /// CoolBoost, the fan switch Acer's software offers on some models. It appears only where
    /// APGeAction function 7 says that function is CoolBoost, and hides in Max, which already runs
    /// the fans at full speed.
    /// </summary>
    private void InitializeCoolBoost()
    {
        _coolBoostAvailable = AcerWmiManager.CoolBoostSupported;
        if (!_coolBoostAvailable) return;

        RefreshCoolBoost();
        UpdateCoolBoostVisibility();
    }

    private void RefreshCoolBoost()
    {
        if (!_coolBoostAvailable) return;

        var state = AcerWmiManager.GetCoolBoost();
        if (state is null)
        {
            _coolBoostAvailable = false;
            UpdateCoolBoostVisibility();
            return;
        }

        _coolBoostLoading = true;
        try
        {
            TogCoolBoost.IsChecked = state;
        }
        finally
        {
            _coolBoostLoading = false;
        }
    }

    private void UpdateCoolBoostVisibility()
    {
        CoolBoostCard.Visibility = _coolBoostAvailable && BtnFanMax.IsChecked != true
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void CoolBoost_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_coolBoostAvailable || _coolBoostLoading) return;

        var on = TogCoolBoost.IsChecked == true;
        if (AcerWmiManager.SetCoolBoost(on)) return;

        // Show what the firmware actually kept rather than a state it refused.
        Logger.Warn($"CoolBoost: the firmware refused to turn it {(on ? "on" : "off")}.");
        RefreshCoolBoost();
    }

    private void RefreshBootLogo(string? overrideStatus = null)
    {
        if (overrideStatus is not null)
            BootLogoStatus.Text = overrideStatus;

        _ = Task.Run(() =>
        {
            var current = BootLogo.Read();
            var preview = current?.Data is { } data ? LoadLogoImage(data) : null;
            try
            {
                Dispatcher.InvokeAsync(() =>
                {
                    BootLogoPreview.Source = preview;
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
            Filter = Loc.T("Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif|All files|*.*"),
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;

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
            catch (InvalidOperationException) { }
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
            catch (InvalidOperationException) { }
        });
    }

    private void SetLcdOverdriveToggle(bool on)
    {
        _lcdOverdriveLoading = true;
        TogLcdOverdrive.IsChecked = on;
        _lcdOverdriveLoading = false;
    }

    /// <summary>
    /// Reads the setting back until it agrees with what was written, or the attempts run out. The
    /// firmware can lag a write, and one early read would look like a refusal.
    /// </summary>
    private static async Task<(bool Supported, bool On)?> ReadLcdOverdriveAfterWriteAsync(bool wanted)
    {
        (bool Supported, bool On)? last = null;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var state = AcerWmiManager.GetLcdOverdrive();
            if (state is { Supported: true, On: var on } && on == wanted) return state;
            if (state != null) last = state;
            if (attempt < 2) await Task.Delay(80);
        }

        return last;
    }

    private sealed record RefreshChoice(string Label, int? Hz);

    private sealed record DisplayChoice(string Label, DisplayManager.DisplayTarget Target)
    {
        public string GdiName => Target.GdiName;
    }

    private bool _refreshControlsLoading;
    private bool _keepAwakeLoading;

    /// <summary>
    /// Fills the monitor list - shown only when more than one display is attached - then the rate
    /// dropdown with Auto and the rates that monitor declares. The current rate is shown
    /// separately, so the dropdown says what was chosen and the label says what is running.
    /// </summary>
    private void SyncRefreshControls()
    {
        _refreshControlsLoading = true;

        var displays = DisplayManager.GetDisplays();
        var choices = new List<DisplayChoice>();

        for (var i = 0; i < displays.Count; i++)
        {
            var display = displays[i];
            var name = string.IsNullOrWhiteSpace(display.Monitor) ? Loc.F("Display {0}", i + 1) : display.Monitor;
            var label = display.IsPrimary ? Loc.F("{0} \u00b7 Primary", name) : name;
            choices.Add(new DisplayChoice(label, display));
        }

        // Keep the monitor the user is looking at across a re-sync; fall back to the primary,
        // which GetDisplays lists first.
        var remembered = (DisplaySelectBox.SelectedItem as DisplayChoice)?.GdiName
                         ?? SettingsManager.Get("RefreshDisplay", "");

        DisplaySelectBox.ItemsSource = choices;
        DisplaySelectBox.DisplayMemberPath = nameof(DisplayChoice.Label);

        var selected = choices.FirstOrDefault(c =>
                           string.Equals(c.GdiName, remembered, StringComparison.OrdinalIgnoreCase))
                       ?? choices.FirstOrDefault();

        DisplaySelectRow.Visibility = choices.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        DisplaySelectBox.SelectedItem = selected;

        PopulateRefreshChoices(selected);
        RefreshDisplaySummary();

        _refreshControlsLoading = false;
    }

    /// <summary>Auto and the rates one monitor declares at its current resolution.</summary>
    private void PopulateRefreshChoices(DisplayChoice? display)
    {
        var choices = new List<RefreshChoice> { new(Loc.T("Auto"), null) };
        foreach (var hz in display?.Target.Rates ?? Array.Empty<int>())
            choices.Add(new RefreshChoice(Loc.F("{0} Hz", hz), hz));

        RefreshModeBox.ItemsSource = choices;
        RefreshModeBox.DisplayMemberPath = nameof(RefreshChoice.Label);

        var gdi = display?.GdiName;
        var mode = DisplayManager.GetMode(gdi);
        var chosen = DisplayManager.GetChosenRefreshRate(gdi);

        var selected = choices[0];
        if (mode != RefreshMode.Auto)
        {
            foreach (var choice in choices)
            {
                if (choice.Hz == chosen)
                {
                    selected = choice;
                    break;
                }
            }
        }

        RefreshModeBox.SelectedItem = selected;
    }

    private void DisplaySelect_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshControlsLoading || DisplaySelectBox.SelectedItem is not DisplayChoice choice) return;

        SettingsManager.Save("RefreshDisplay", choice.GdiName);

        _refreshControlsLoading = true;
        PopulateRefreshChoices(choice);
        _refreshControlsLoading = false;

        RefreshDisplaySummary();
    }

    private void RefreshMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshControlsLoading || RefreshModeBox.SelectedItem is not RefreshChoice choice) return;

        // The rate belongs to the monitor on screen, so the other display keeps its own.
        var gdi = (DisplaySelectBox.SelectedItem as DisplayChoice)?.GdiName;

        if (choice.Hz is { } hz)
            DisplayManager.SetFixedRate(hz, gdi);
        else
            DisplayManager.SetAuto(gdi);

        RefreshDisplaySummary();
    }

    /// <summary>
    /// The selected monitor's own label: the name from its EDID, the rate it is running at, and -
    /// for the built-in panel, the only path whose depth is read - the signal depth Windows reports:
    /// "27G64 @ 144 Hz · 10-bit". Parts the machine does not answer are left out.
    /// </summary>
    private void RefreshDisplaySummary()
    {
        var gdi = (DisplaySelectBox.SelectedItem as DisplayChoice)?.GdiName;
        var displays = DisplayManager.GetDisplays();

        var display = displays.FirstOrDefault(d =>
                          string.Equals(d.GdiName, gdi, StringComparison.OrdinalIgnoreCase))
                      ?? displays.FirstOrDefault();

        if (display is null)
        {
            DisplayCurrentText.Text = string.Empty;
            DisplayCurrentText.ToolTip = null;
            return;
        }

        var bits = display.IsPrimary ? DisplayManager.GetBitsPerColorChannel() : 0;
        var name = string.IsNullOrWhiteSpace(display.Monitor) ? display.Adapter : display.Monitor;

        var text = name;
        if (display.CurrentHz > 0)
            text = text.Length == 0 ? Loc.F("{0} Hz", display.CurrentHz) : Loc.F("{0} @ {1} Hz", text, display.CurrentHz);
        if (bits > 0)
            text = text.Length == 0 ? Loc.F("{0}-bit", bits) : Loc.F("{0} \u00b7 {1}-bit", text, bits);

        DisplayCurrentText.Text = text;
        DisplayCurrentText.ToolTip = text.Length > 0 ? text : null;

        // The profile sync compares the primary rate, because that is what Windows reports for the
        // default display; a secondary selection must not make that check fail every tick.
        _lastSyncedRefreshHz = displays.FirstOrDefault(d => d.IsPrimary)?.CurrentHz ?? display.CurrentHz;
    }

    private sealed record SoundChoice(string Label, string Key);

    private bool _soundLoading;
    private DtsTrueHarmony.State? _soundState;

    /// <summary>
    /// Acer TrueHarmony, which is the DTS APO4 preset. The controller is COM and can take a moment,
    /// so the first read runs off the UI thread; the card appears only when it answers with a real
    /// endpoint and presets.
    /// </summary>
    private void InitializeTrueHarmony()
    {
        // The card is part of the page from the first frame. The last state DTS reported is cached,
        // so a machine that has answered before draws instantly; a first run shows a reading state
        // until the helper replies, and a machine known to have no controller starts without it.
        var cached = DtsTrueHarmony.ReadCached();
        if (cached is not null)
        {
            ApplySoundState(cached, null);
        }
        else if (SettingsManager.Get("DtsAvailable", -1) != 0)
        {
            SoundPresetBox.IsEnabled = false;
            SoundCurrentText.Text = Loc.T("Reading the audio controller\u2026");
            TrueHarmonyCard.Visibility = Visibility.Visible;
            UpdateSoundSectionVisibility();
        }

        _ = Task.Run(() =>
        {
            var state = DtsTrueHarmony.Read();
            if (state is null)
            {
                // Remembered so the next launch does not show the card on this machine at all.
                SettingsManager.Save("DtsAvailable", 0);

                try
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        TrueHarmonyCard.Visibility = Visibility.Collapsed;
                        UpdateSoundSectionVisibility();
                    }));
                }
                catch (InvalidOperationException) { }

                return;
            }

            SettingsManager.Save("DtsAvailable", 1);

            try
            {
                Dispatcher.BeginInvoke(new Action(() => ApplySoundState(state, null)));
            }
            catch (InvalidOperationException) { }
        });
    }

    /// <summary>The preset follows the audio jack, so re-read on activation and after a change.</summary>
    private void RefreshTrueHarmony()
    {
        _ = Task.Run(() =>
        {
            var state = DtsTrueHarmony.Read();
            if (state is null) return;

            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    // A change in flight owns the dropdown; its read-back will land next.
                    if (!_soundLoading) ApplySoundState(state, null);
                }));
            }
            catch (InvalidOperationException) { }
        });
    }

    private void ApplySoundState(DtsTrueHarmony.State state, string? message)
    {
        _soundState = state;

        var choices = state.Bases
            .Select(key => new SoundChoice(DtsTrueHarmony.LabelFor(key), key))
            .ToList();

        // DTS can report a mode the endpoint no longer lists (an older preset); show it rather
        // than leaving the dropdown blank.
        if (!choices.Any(c => string.Equals(c.Key, state.CurrentBase, StringComparison.OrdinalIgnoreCase)))
            choices.Insert(0, new SoundChoice(DtsTrueHarmony.LabelFor(state.CurrentBase), state.CurrentBase));

        _soundLoading = true;
        SoundPresetBox.IsEnabled = true;
        SoundPresetBox.ItemsSource = choices;
        SoundPresetBox.DisplayMemberPath = nameof(SoundChoice.Label);
        SoundPresetBox.SelectedItem = choices.FirstOrDefault(c =>
            string.Equals(c.Key, state.CurrentBase, StringComparison.OrdinalIgnoreCase));
        _soundLoading = false;

        SoundCurrentText.Text = message ?? DtsTrueHarmony.OutputLabel(state.OutputSuffix);
        SoundCurrentText.ToolTip = Loc.F("{0} \u00b7 {1}", state.FriendlyName, state.OutputSuffix);
        TrueHarmonyCard.Visibility = choices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateSoundSectionVisibility();

        // DTS only processes its own endpoint. Say so when Windows is playing somewhere else,
        // otherwise a preset change looks broken while the audio is on Bluetooth or HDMI.
        var offEndpoint = !state.IsDefaultEndpoint && !string.IsNullOrWhiteSpace(state.DefaultEndpoint);
        SoundOutputHint.Text = offEndpoint
            ? Loc.F("TrueHarmony only affects the {0}. Windows is playing on {1}.", DtsTrueHarmony.OutputLabel(state.OutputSuffix), state.DefaultEndpoint)
            : string.Empty;
        SoundOutputHint.Visibility = offEndpoint ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void SoundPreset_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_soundLoading || SoundPresetBox.SelectedItem is not SoundChoice choice) return;

        _soundLoading = true;
        try
        {
            var (applied, message) = await Task.Run(() => DtsTrueHarmony.Set(choice.Key));

            if (applied is not null)
            {
                Logger.Info($"TrueHarmony: {message}");
                ApplySoundState(applied, null);

                // A rule that owns the sound must see a manual change as the new restore target.
                AppProfileChangeSignal.Notify();
            }
            else
            {
                Logger.Warn($"TrueHarmony: {message}");
                // Put the dropdown back on what DTS is actually running.
                if (_soundState is not null) ApplySoundState(_soundState, message);
            }
        }
        finally
        {
            _soundLoading = false;
        }
    }

    private bool _micLoading;
    private DateTime _micLastRefresh;
    private readonly Dictionary<string, MicRow> _micRows = new(StringComparer.OrdinalIgnoreCase);

    private sealed record MicRow(Slider Level, TextBlock Percent, CheckBox Mute, CheckBox Keep);

    /// <summary>
    /// The input devices and their levels. Every active capture endpoint gets a row, because a laptop
    /// with a headset or a USB interface has more than one and each keeps its own value.
    /// </summary>
    private void InitializeMicrophone()
    {
        MicrophoneManager.MigrateLegacyPin();
        RefreshMicrophone(force: true);
    }

    private void RefreshMicrophone(bool force = false)
    {
        if (!force && (DateTime.UtcNow - _micLastRefresh).TotalMilliseconds < 2000) return;
        _micLastRefresh = DateTime.UtcNow;

        var devices = MicrophoneManager.Enumerate();
        var sameDevices = devices.Count == _micRows.Count &&
                          devices.All(device => _micRows.ContainsKey(device.Id));
        if (!sameDevices)
        {
            BuildMicrophoneList(devices);
            return;
        }

        _micLoading = true;
        try
        {
            foreach (var device in devices)
            {
                if (!_micRows.TryGetValue(device.Id, out var row)) continue;

                row.Percent.Text = Loc.F("{0:0}%", device.Level * 100);
                if (!row.Level.IsMouseCaptureWithin)
                    row.Level.Value = Math.Round(device.Level * 100, 1);
                row.Mute.IsChecked = device.Muted;
                row.Keep.IsChecked = MicrophoneManager.PinLevel(device.Id) >= 0;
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

            for (var index = 0; index < devices.Count; index++)
            {
                if (index > 0)
                {
                    var divider = new Border { Height = 1, Margin = new Thickness(0, 9, 0, 9) };
                    divider.SetResourceReference(Border.BackgroundProperty, "BorderSubtleBrush");
                    MicDeviceList.Children.Add(divider);
                }

                MicDeviceList.Children.Add(CreateMicDeviceRow(devices[index]));
            }

            MicSummaryText.Text = devices.Count switch
            {
                0 => "",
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

    private StackPanel CreateMicDeviceRow(MicrophoneManager.State device)
    {
        var name = new TextBlock
        {
            Text = device.Name,
            FontSize = 10.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

        var percent = new TextBlock
        {
            Text = Loc.F("{0:0}%", device.Level * 100),
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        percent.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(name);
        Grid.SetColumn(percent, 1);
        header.Children.Add(percent);

        var level = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            Value = Math.Round(device.Level * 100, 1),
            Style = (Style)FindResource("ModernSliderStyle"),
            Tag = device.Id,
            Margin = new Thickness(0, 2, 0, 0)
        };
        level.ValueChanged += MicRowLevel_Changed;

        var muteLabel = SmallLabel(Loc.T("Mute"));
        var mute = new CheckBox
        {
            Style = (Style)FindResource("ModernToggleStyle"),
            IsChecked = device.Muted,
            Tag = device.Id,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        mute.Checked += MicRowMute_Toggled;
        mute.Unchecked += MicRowMute_Toggled;

        var keepLabel = SmallLabel(Loc.T("Keep at this level"));
        var keep = new CheckBox
        {
            Style = (Style)FindResource("ModernToggleStyle"),
            IsChecked = MicrophoneManager.PinLevel(device.Id) >= 0,
            Tag = device.Id,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = Loc.T("Puts this level back if another program lowers it, and logs the change.")
        };
        keep.Checked += MicRowKeep_Toggled;
        keep.Unchecked += MicRowKeep_Toggled;

        var muteRow = TwoColumnRow(muteLabel, mute, new Thickness(0, 6, 0, 0));
        var keepRow = TwoColumnRow(keepLabel, keep, new Thickness(0, 6, 0, 0));

        var row = new StackPanel();
        row.Children.Add(header);
        row.Children.Add(level);
        row.Children.Add(muteRow);
        row.Children.Add(keepRow);

        _micRows[device.Id] = new MicRow(level, percent, mute, keep);
        return row;
    }

    private TextBlock SmallLabel(string text)
    {
        var label = new TextBlock
        {
            Text = text,
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextBodyBrush");
        return label;
    }

    private static Grid TwoColumnRow(UIElement left, UIElement right, Thickness margin)
    {
        var grid = new Grid { Margin = margin };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(left);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return grid;
    }

    private void UpdateSoundSectionVisibility()
    {
        SoundSection.Visibility = TrueHarmonyCard.Visibility == Visibility.Visible
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void MicRowLevel_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_micLoading || sender is not Slider { Tag: string id } slider) return;
        if (!_micRows.TryGetValue(id, out var row)) return;

        row.Percent.Text = Loc.F("{0:0}%", slider.Value);
        if (!MicrophoneManager.SetLevel(id, slider.Value / 100.0)) return;

        // A moved slider on a pinned device is the new target: keep follows the user.
        if (MicrophoneManager.PinLevel(id) >= 0)
            MicrophoneManager.SavePin(id, slider.Value / 100.0);
    }

    private void MicRowMute_Toggled(object sender, RoutedEventArgs e)
    {
        if (_micLoading || sender is not CheckBox { Tag: string id } check) return;
        if (!MicrophoneManager.SetMute(id, check.IsChecked == true))
            Logger.Warn("Microphone: the mute switch did not take.");
    }

    private void MicRowKeep_Toggled(object sender, RoutedEventArgs e)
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
    }

    private async void LcdOverdrive_Toggled(object sender, RoutedEventArgs e)    {
        if (_lcdOverdriveLoading || _lcdOverdriveBusy || !_lcdOverdriveAvailable) return;

        var wanted = TogLcdOverdrive.IsChecked == true;
        _lcdOverdriveBusy = true;

        try
        {
            if (!AcerWmiManager.SetLcdOverdrive(wanted))
            {
                Logger.Warn("LCD overdrive: the firmware refused the change.");
                SetLcdOverdriveToggle(!wanted);
                return;
            }

            var applied = await ReadLcdOverdriveAfterWriteAsync(wanted);

            if (applied is { Supported: true, On: var on } && on == wanted)
                return;

            if (applied == null)
            {
                // The read failed, which says nothing about the panel. Leave the toggle usable.
                Logger.Warn("LCD overdrive: could not read the setting back.");
                return;
            }

            // Either the firmware now calls the panel unsupported, or it accepted the write and
            // did not apply it. Both mean this panel cannot do overdrive.
            Logger.Warn($"LCD overdrive: wrote {wanted}, firmware reports " +
                        $"supported={applied.Value.Supported}, on={applied.Value.On}.");

            SettingsManager.Save("LcdOverdriveRefused", 1);
            _lcdOverdriveAvailable = false;
            SetLcdOverdriveToggle(false);
            SetLcdOverdriveVisible(false);
        }
        catch (Exception ex)
        {
            Logger.Warn("LCD overdrive: could not apply the change.", ex);
            SetLcdOverdriveToggle(!wanted);
        }
        finally
        {
            _lcdOverdriveBusy = false;
        }
    }

    /// <summary>
    /// Area → Keyboard. The Static panel writes one colour per zone; the Dynamic panel writes one
    /// effect across all four, so only the first zone's colour is carried.
    /// </summary>
    private void ApplyKeyboardLighting()
    {
        if (!_keyboardAvailable) return;

        try
        {
            var applied = KbDynamicTab.IsChecked == true
                ? KeyboardLighting.SetEffect(
                    _keyboardEffect, _keyboardBrightness, _keyboardSpeed, leftwards: false, _zoneColors[0])
                : KeyboardLighting.SetZoneColors(_zoneColors, _keyboardBrightness);

            KeyboardLightingStatus.Text = applied ? string.Empty : Loc.T("The keyboard refused the change");
        }
        catch (Exception ex)
        {
            Logger.Warn("Keyboard: lighting change failed.", ex);
            KeyboardLightingStatus.Text = Loc.T("Lighting change failed");
        }

        SettingsManager.Save("KbLightingSource", "Area");
        ScheduleAutoOffRearm();
    }

    /// <summary>
    /// Area → Cover logo. Static honours the colour; Breathing and Neon cycle their own palette and
    /// ignore it, which is why the colour chip reads "Auto" for those two.
    /// </summary>
    private void ApplyLogoLighting(bool reportFailure = true)
    {
        if (!_keyboardAvailable || !LogoIsUsable) return;

        try
        {
            var applied = AcerKeyboard.SetEffect(
                _logoEffect, _logoBrightness, Math.Clamp(_logoSpeed, 1, LogoMaxSpeed),
                leftwards: false, _logoColor, AcerKeyboard.LidDevice);

            // A model without a lid simply refuses this; at launch that is not worth a message.
            if (reportFailure)
                KeyboardLightingStatus.Text = applied ? string.Empty : Loc.T("The cover logo refused the change");
        }
        catch (Exception ex)
        {
            Logger.Warn("Keyboard: cover-logo change failed.", ex);
            if (reportFailure) KeyboardLightingStatus.Text = Loc.T("Cover-logo change failed");
        }

        SettingsManager.Save("KbLightingSource", "Area");
    }

    /// <summary>
    /// Global. There is no "all devices" byte on this controller, so the same effect is written to
    /// both device ids. A mode the logo does not implement (Wave, Ripple, Zoom, Snake, Disco) is
    /// left out of the logo write entirely, which is what the OEM software does too.
    /// </summary>
    private void ApplyGlobalLighting()
    {
        if (!_keyboardAvailable) return;

        HideFnBrightnessHints();

        try
        {
            // The Global control is five steps, as the OEM software's is. Each step is a matched
            // pair: keyboard 1/3/5/7/9 with logo 1/2/3/4/5.
            var step = Math.Clamp(_globalSpeed, 1, LogoMaxSpeed);
            var keyboardSpeed = KeyboardSpeedFor(step);

            var keyboardApplied = _globalEffect == KeyboardEffect.Static
                ? KeyboardLighting.SetZoneColors(
                    Enumerable.Repeat(_globalColor, AcerKeyboard.ZoneCount).ToArray(), _globalBrightness)
                : KeyboardLighting.SetEffect(
                    _globalEffect, _globalBrightness, keyboardSpeed, leftwards: false, _globalColor);

            var logoApplied = true;
            var logoState = "not supported";
            if (LogoIsUsable && LogoEffectFor(_globalEffect) is { } logoEffect)
            {
                logoApplied = AcerKeyboard.SetEffect(
                    logoEffect, _globalBrightness, step,
                    leftwards: false, _globalColor, AcerKeyboard.LidDevice);
                logoState = logoApplied ? "applied" : "refused";
            }

            KeyboardLightingStatus.Text = keyboardApplied && logoApplied
                ? string.Empty
                : Loc.T("A device refused the change");

            Logger.Info($"Keyboard: global {_globalEffect} at {_globalBrightness}%, step {step} " +
                        $"(keyboard {keyboardSpeed}, logo {step}) - " +
                        $"keyboard {(keyboardApplied ? "applied" : "refused")}, cover logo {logoState}.");
        }
        catch (Exception ex)
        {
            Logger.Warn("Keyboard: global lighting change failed.", ex);
            KeyboardLightingStatus.Text = Loc.T("Lighting change failed");
        }

        SettingsManager.Save("KbLightingSource", "Global");
        ScheduleAutoOffRearm();
    }

    private static KeyboardEffect? LogoEffectFor(KeyboardEffect effect) =>
        effect is KeyboardEffect.Static or KeyboardEffect.Breathing or KeyboardEffect.Neon
            ? effect
            : null;

    /// <summary>
    /// Maps a Global speed step (1-5) onto the keyboard's nine speeds. The OEM software's Global
    /// slider has five positions and sends matched pairs: step 1 -> keyboard 1 / logo 1, step 5 ->
    /// keyboard 9 / logo 5 (captured). Sending the same number to both does not work, because the
    /// keyboard has nine steps and the logo five.
    /// </summary>
    private static int KeyboardSpeedFor(int step) =>
        AcerKeyboard.MinSpeed + (step - 1) * 2;

    /// <summary>
    /// Maps a keyboard speed (1-9) onto the cover logo's five steps, for the paths that only have a
    /// keyboard speed to start from.
    /// </summary>
    private static int LogoSpeedFor(int keyboardSpeed) =>
        Math.Clamp(1 + (keyboardSpeed - AcerKeyboard.MinSpeed) / 2, 1, LogoMaxSpeed);

    /// <summary>
    /// The lighting write switches the backlight back on, but the auto-off is a separate countdown
    /// on the embedded controller, armed only by a write that carries it. Without re-arming,
    /// opening the dashboard leaves the backlight on until the timeout is picked again.
    /// </summary>
    private void ScheduleAutoOffRearm()
    {
        if (!_keyboardTimeoutAvailable) return;

        _autoOffRearmTimer.Stop();
        _autoOffRearmTimer.Start();
    }

    private void RearmKeyboardAutoOff()
    {
        _autoOffRearmTimer.Stop();

        var seconds = SettingsManager.Get("KbBacklightTimeout", 0);
        if (seconds <= 0) return;

        try
        {
            // Brightness comes from the UI rather than a read: the write carries both fields, and
            // the level Nitrous just applied is the one that should be preserved.
            if (AcerWmiManager.SetKeyboardBacklightTimeout(seconds, _keyboardBrightness))
            {
                Logger.Info($"Keyboard: auto-off re-armed for {seconds}s at {_keyboardBrightness}% " +
                            "after a lighting change.");
            }
            else
            {
                Logger.Warn("Keyboard: could not re-arm the auto-off after a lighting change.");
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("Keyboard: could not re-arm the auto-off.", ex);
        }
    }

    private async void ExportDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        if (_isDiagnosticsExporting) return;

        _isDiagnosticsExporting = true;
        ExportDiagnosticsButton.IsEnabled = false;
        ExportDiagnosticsStatus.Text = Loc.T("Collecting diagnostics...");

        try
        {
            var progress = new Progress<string>(message => ExportDiagnosticsStatus.Text = message);
            var result = DataContext is DashboardViewModel vm
                ? await DiagnosticsCollector.ExportAsync(vm.GetGpuDiagnosticsAsync, progress)
                : await DiagnosticsCollector.ExportAsync(progress: progress);

            ExportDiagnosticsStatus.Text = result.ErrorCount == 0
                ? Loc.T("Diagnostics exported.")
                : Loc.F("Diagnostics exported with {0} section error(s); see errors.txt.", result.ErrorCount);

            DiagnosticsCollector.OpenInExplorer(result.ZipPath);
        }
        catch (Exception ex)
        {
            Logger.Warn("Diagnostics: export failed.", ex);
            ExportDiagnosticsStatus.Text = Loc.T("Export failed. See the log for details.");
            MessageBox.Show(
                Loc.F("Could not export diagnostics:\n\n{0}", ex.Message),
                Loc.T("Nitrous Diagnostics"), MessageBoxButton.OK, MessageBoxImage.Warning);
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
        ExportDiagnosticsStatus.Text = Loc.T("Reading Acer firmware interface...");

        try
        {
            var result = await EcProbe.RunAsync();

            ExportDiagnosticsStatus.Text = result.ErrorCount == 0
                ? Loc.T("EC probe written.")
                : Loc.F("EC probe written with {0} section error(s); see the report.", result.ErrorCount);

            DiagnosticsCollector.OpenInExplorer(result.SummaryPath);
        }
        catch (Exception ex)
        {
            Logger.Warn("EC probe: failed.", ex);
            ExportDiagnosticsStatus.Text = Loc.T("EC probe failed. See the log for details.");
            MessageBox.Show(
                Loc.F("Could not run the EC probe:\n\n{0}", ex.Message),
                Loc.T("Nitrous Diagnostics"), MessageBoxButton.OK, MessageBoxImage.Warning);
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
            MessageBox.Show(
                Loc.F("Could not open the log folder:\n\n{0}", ex.Message),
                Loc.T("Nitrous Diagnostics"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Hotkey_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        var key = HotkeyBinding.ResolveKey(e.Key, e.SystemKey);

        // Tab/Shift+Tab navigate; pass through without marking handled.
        if (HotkeyBinding.IsTabKey(key)) return;

        e.Handled = true; // Prevent standard typing

        if (sender is not TextBox txt || txt.Tag == null) return;

        // Ignore modifier keys pressed on their own.
        if (HotkeyBinding.IsBareModifier(key))
            return;

        var settingKey = (string)txt.Tag;

        // ESC clears the hotkey.
        if (key == Key.Escape)
        {
            txt.Text = Loc.T("None");
            SettingsManager.Save(settingKey, "");
            HotkeyChangeSignal.Notify();
            Keyboard.ClearFocus();
            return;
        }

        var virtualKey = (uint)KeyInterop.VirtualKeyFromKey(key);

        uint modifiers = 0;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) modifiers |= HotkeyBinding.ModAlt;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) modifiers |= HotkeyBinding.ModControl;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) modifiers |= HotkeyBinding.ModShift;

        // Require at least one modifier to prevent binding simple letters like "W".
        if (modifiers == 0) return;

        var savedValue = HotkeyBinding.Create(modifiers, virtualKey);
        SettingsManager.Save(settingKey, savedValue);
        HotkeyChangeSignal.Notify();

        txt.Text = HotkeyBinding.Format(savedValue);
        Keyboard.ClearFocus();
    }

    /// <summary>
    /// Normalizes a typed offset when the box loses focus. A valid entry is re-rendered in the
    /// signed form ("+50"); an entry that never reached the view model (letters, empty text) is
    /// replaced with the last valid value. Typing a negative number clamps to 0 in the setter.
    /// </summary>
    private void GpuOffsetInput_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox box) return;

        // The text boxes commit on LostFocus so typing does not fight with the "+" formatting.
        // Push the typed value through the setter first, then render the canonical value back.
        var binding = box.GetBindingExpression(TextBox.TextProperty);
        binding?.UpdateSource();
        binding?.UpdateTarget();

        if (DataContext is DashboardViewModel viewModel)
        {
            box.Text = box switch
            {
                _ when box == GpuMemoryInput => viewModel.GpuMemoryOffsetText,
                _ when box == GpuClockInput => viewModel.GpuClockLimitText,
                _ => viewModel.GpuCoreOffsetText,
            };
        }
    }
}
