using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Nitrous.Enums;
using Nitrous.Helpers;
using Nitrous.Localization;
using Nitrous.Managers;
using Nitrous.Ui.Theme;

using Point = System.Windows.Point;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Button = System.Windows.Controls.Button;
using RadioButton = System.Windows.Controls.RadioButton;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Panel = System.Windows.Controls.Panel;
using Cursors = System.Windows.Input.Cursors;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Clipboard = System.Windows.Clipboard;
using Size = System.Windows.Size;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using VerticalAlignment = System.Windows.VerticalAlignment;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace Nitrous.Ui;

public sealed partial class FanCurveWindow : Window
{
    private const double MinTemp = FanCurveHelper.MinTemp;
    private const double MaxTemp = FanCurveHelper.MaxTemp;
    private const double PlotPad = 14.0;
    private const int MaxUndoDepth = 50;
    private const int AuditionSeconds = 10;

    private static readonly PowerProfile[] EditableProfiles =
    [
        PowerProfile.Quiet,
        PowerProfile.Balanced,
        PowerProfile.Performance,
        PowerProfile.Turbo
    ];

    private sealed class ProfileCurvePair
    {
        public List<Point> Cpu { get; set; } = new();
        public List<Point> Gpu { get; set; } = new();
    }

    private sealed record UndoSnapshot(
        PowerProfile Profile,
        bool IsCpu,
        Dictionary<PowerProfile, ProfileCurvePair> Curves,
        bool EnableCurve,
        string RampDown,
        string Response,
        string GpuSleepPolicy,
        int GpuSleepFixedSpeed,
        bool Monotonic,
        int SelectedIndex);

    private sealed class PresetChoice
    {
        public string Id { get; init; } = "";
        public string Label { get; set; } = "";
        public FanCurvePreset? Preset { get; init; }
        public override string ToString() => Label;
    }

    private readonly DashboardViewModel _viewModel;
    private readonly Dictionary<PowerProfile, ProfileCurvePair> _draftCurves = new();
    private readonly Dictionary<PowerProfile, ProfileCurvePair> _baselineCurves = new();

    private readonly List<UndoSnapshot> _undoStack = new();
    private readonly List<UndoSnapshot> _redoStack = new();

    private readonly List<UIElement> _pointHandles = new();
    private readonly List<Button> _waypointChips = new();

    private PowerProfile _selectedProfile;
    private bool _editingCpu = true;
    private int _selectedIndex;
    private int _hoveredIndex = -1;
    private int _draggingIndex = -1;
    private UndoSnapshot? _dragStartSnapshot;
    private bool _dragModified;

    // Transactional option drafts (nothing writes to ViewModel / registry until Save).
    private bool _draftEnableCurve;
    private string _draftRampDown = FanRamp.Balanced;
    private string _draftResponse = FanCurveResponse.Instant;
    private string _draftGpuSleepPolicy = GpuSleepFanPolicy.FollowCpu;
    private int _draftGpuSleepFixedSpeed = GpuSleepFanPolicy.DefaultFixedSpeed;
    private bool _draftMonotonic = true;

    private bool _baselineEnableCurve;
    private string _baselineRampDown = FanRamp.Balanced;
    private string _baselineResponse = FanCurveResponse.Instant;
    private string _baselineGpuSleepPolicy = GpuSleepFanPolicy.FollowCpu;
    private int _baselineGpuSleepFixedSpeed = GpuSleepFanPolicy.DefaultFixedSpeed;
    private bool _baselineMonotonic = true;

    private bool _suppressEvents = true;
    private bool _closingAfterSave;
    private bool _closeConfirmed;
    private bool _isAuditioning;
    private int _auditionRemaining;
    private int _auditionPercent;
    private readonly DispatcherTimer _auditionTimer;
    private readonly DispatcherTimer _flashTimer;
    private bool _syncingPresetCombo;

    internal bool SuppressPrompts { get; set; }

    public static readonly DependencyProperty ProfileWarningProperty =
        DependencyProperty.RegisterAttached(
            "ProfileWarning",
            typeof(Visibility),
            typeof(FanCurveWindow),
            new PropertyMetadata(Visibility.Collapsed));

    public static Visibility GetProfileWarning(DependencyObject element) =>
        (Visibility)element.GetValue(ProfileWarningProperty);

    public static void SetProfileWarning(DependencyObject element, Visibility value) =>
        element.SetValue(ProfileWarningProperty, value);

    public FanCurveWindow(DashboardViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = _viewModel;

        _auditionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _auditionTimer.Tick += AuditionTimer_Tick;

        _flashTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.6) };
        _flashTimer.Tick += (_, _) =>
        {
            _flashTimer.Stop();
            StatusFlashText.Visibility = Visibility.Collapsed;
        };

        LoadBaselineAndDrafts();

        TogSnapToGrid.IsChecked = SettingsManager.Get(FanCurveHelper.SnapToGridSettingKey, 1) == 1;
        TogShowGhost.IsChecked = SettingsManager.Get(FanCurveHelper.ShowGhostSettingKey, 1) == 1;

        _selectedProfile = EditableProfiles.Contains(_viewModel.ActivePowerProfile)
            ? _viewModel.ActivePowerProfile
            : PowerProfile.Balanced;

        ApplyCornerStyle();
        ApplyTemperatureUnit();
        ApplyThemeVisuals();
        ApplyWindowOpacity(SettingsProfile.Get("WindowOpacity", 100));
        PopulatePresetCombo();
        SyncControlsFromDrafts();
        UpdateProfileIndicators();
        UpdateDirtyState();

        Activated += (_, _) =>
        {
            ApplyCornerStyle();
            ApplyTemperatureUnit();
            ApplyThemeVisuals();
            ApplyWindowOpacity(SettingsProfile.Get("WindowOpacity", 100));
            UpdateProfileIndicators();
            UpdateLiveTelemetryUI();
            RedrawAll();
        };

        ThemeManager.Changed += OnThemeChanged;
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        Loaded += (_, _) =>
        {
            UpdateLiveTelemetryUI();
            RedrawAll();
        };
        Closing += Window_Closing;
        _suppressEvents = false;
    }

    internal bool IsDirty
    {
        get
        {
            if (_draftEnableCurve != _baselineEnableCurve ||
                !string.Equals(_draftRampDown, _baselineRampDown, StringComparison.Ordinal) ||
                !string.Equals(_draftResponse, _baselineResponse, StringComparison.Ordinal) ||
                !string.Equals(_draftGpuSleepPolicy, _baselineGpuSleepPolicy, StringComparison.Ordinal) ||
                _draftGpuSleepFixedSpeed != _baselineGpuSleepFixedSpeed ||
                _draftMonotonic != _baselineMonotonic)
                return true;

            foreach (var profile in EditableProfiles)
            {
                if (!FanCurveHelper.CurvesEqual(_draftCurves[profile].Cpu, _baselineCurves[profile].Cpu) ||
                    !FanCurveHelper.CurvesEqual(_draftCurves[profile].Gpu, _baselineCurves[profile].Gpu))
                    return true;
            }

            return false;
        }
    }

    internal IReadOnlyList<Point> GetDraftCurve(PowerProfile profile, bool isCpu)
    {
        if (!_draftCurves.TryGetValue(profile, out var pair))
            return Array.Empty<Point>();
        return isCpu ? new List<Point>(pair.Cpu) : new List<Point>(pair.Gpu);
    }

    private List<Point> ActivePoints
    {
        get => _editingCpu ? _draftCurves[_selectedProfile].Cpu : _draftCurves[_selectedProfile].Gpu;
        set
        {
            if (_editingCpu)
                _draftCurves[_selectedProfile].Cpu = value;
            else
                _draftCurves[_selectedProfile].Gpu = value;
        }
    }

    private List<Point> OtherPoints
    {
        get => _editingCpu ? _draftCurves[_selectedProfile].Gpu : _draftCurves[_selectedProfile].Cpu;
        set
        {
            if (_editingCpu)
                _draftCurves[_selectedProfile].Gpu = value;
            else
                _draftCurves[_selectedProfile].Cpu = value;
        }
    }

    private void LoadBaselineAndDrafts()
    {
        foreach (var profile in EditableProfiles)
        {
            var suffix = profile.ToString();
            var cpu = FanCurveHelper.LoadCurveFromRegistry($"CpuCurve_{suffix}", FanCurveHelper.GetDefaultCpuCurve(profile));
            var gpu = FanCurveHelper.LoadCurveFromRegistry($"GpuCurve_{suffix}", FanCurveHelper.GetDefaultGpuCurve(profile));

            _baselineCurves[profile] = new ProfileCurvePair
            {
                Cpu = cpu.OrderBy(p => p.X).ToList(),
                Gpu = gpu.OrderBy(p => p.X).ToList()
            };
            _draftCurves[profile] = new ProfileCurvePair
            {
                Cpu = cpu.OrderBy(p => p.X).ToList(),
                Gpu = gpu.OrderBy(p => p.X).ToList()
            };
        }

        _baselineEnableCurve = SettingsManager.Get("IsCurveModeEnabled", 0) == 1;
        _baselineRampDown = FanRamp.Options.Contains(_viewModel.FanRampDown) ? _viewModel.FanRampDown : FanRamp.Balanced;
        _baselineResponse = FanCurveResponse.Normalize(_viewModel.FanCurveResponse);
        _baselineGpuSleepPolicy = GpuSleepFanPolicy.Normalize(_viewModel.FanCurveGpuSleepPolicy);
        _baselineGpuSleepFixedSpeed = FanSafety.Clamp(_viewModel.FanCurveGpuSleepFixedSpeed);
        _baselineMonotonic = SettingsManager.Get(FanCurveHelper.MonotonicSettingKey, 1) == 1;

        _draftEnableCurve = _baselineEnableCurve;
        _draftRampDown = _baselineRampDown;
        _draftResponse = _baselineResponse;
        _draftGpuSleepPolicy = _baselineGpuSleepPolicy;
        _draftGpuSleepFixedSpeed = _baselineGpuSleepFixedSpeed;
        _draftMonotonic = _baselineMonotonic;
    }

    private void SyncControlsFromDrafts()
    {
        var prev = _suppressEvents;
        _suppressEvents = true;

        ProfileQuietBtn.IsChecked = _selectedProfile == PowerProfile.Quiet;
        ProfileBalancedBtn.IsChecked = _selectedProfile == PowerProfile.Balanced;
        ProfilePerformanceBtn.IsChecked = _selectedProfile == PowerProfile.Performance;
        ProfileTurboBtn.IsChecked = _selectedProfile == PowerProfile.Turbo;

        TabCpu.IsChecked = _editingCpu;
        TabGpu.IsChecked = !_editingCpu;

        TogEnableCurve.IsChecked = _draftEnableCurve;
        TogMonotonic.IsChecked = _draftMonotonic;

        RampOff.IsChecked = _draftRampDown == FanRamp.Off;
        RampGentle.IsChecked = _draftRampDown == FanRamp.Gentle;
        RampBalanced.IsChecked = _draftRampDown == FanRamp.Balanced;
        RampFast.IsChecked = _draftRampDown == FanRamp.Fast;

        RespInstant.IsChecked = _draftResponse == FanCurveResponse.Instant;
        Resp3s.IsChecked = _draftResponse == FanCurveResponse.Smooth3s;
        Resp5s.IsChecked = _draftResponse == FanCurveResponse.Smooth5s;

        SleepFollowCpu.IsChecked = _draftGpuSleepPolicy == GpuSleepFanPolicy.FollowCpu;
        SleepMinimum.IsChecked = _draftGpuSleepPolicy == GpuSleepFanPolicy.Minimum;
        SleepFixed.IsChecked = _draftGpuSleepPolicy == GpuSleepFanPolicy.Fixed;
        SleepFixedBox.Text = _draftGpuSleepFixedSpeed.ToString(CultureInfo.InvariantCulture);

        UpdateContextLabels();
        UpdateSaveButtonLabel();
        UpdateBannerVisibility();
        UpdateUndoRedoButtons();

        _suppressEvents = prev;
    }

    private void UpdateContextLabels()
    {
        BtnCopyOther.Content = _editingCpu ? Loc.T("CPU → GPU") : Loc.T("GPU → CPU");
        BtnCopyOther.ToolTip = _editingCpu
            ? Loc.T("Copy the current CPU curve over to the GPU curve for this profile.")
            : Loc.T("Copy the current GPU curve over to the CPU curve for this profile.");
        ShowGhostText.Text = _editingCpu ? Loc.T("Show GPU") : Loc.T("Show CPU");
        GpuSleepPanel.Visibility = _editingCpu ? Visibility.Collapsed : Visibility.Visible;

        var showFixed = !_editingCpu && _draftGpuSleepPolicy == GpuSleepFanPolicy.Fixed;
        SleepFixedBox.Visibility = showFixed ? Visibility.Visible : Visibility.Collapsed;
        SleepFixedUnit.Visibility = showFixed ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateSaveButtonLabel()
    {
        BtnSave.Content = _draftEnableCurve ? Loc.T("SAVE & APPLY") : Loc.T("SAVE CURVE");
    }

    private void UpdateBannerVisibility()
    {
        DisabledBanner.Visibility = _draftEnableCurve ? Visibility.Collapsed : Visibility.Visible;
        CurveLine.Opacity = _draftEnableCurve ? 1.0 : 0.48;
        CurveAreaFill.Opacity = _draftEnableCurve ? 1.0 : 0.35;

        var hotWarning = FanCurveHelper.HasHotZoneWarning(ActivePoints);
        HotZoneWarningBanner.Visibility = hotWarning ? Visibility.Visible : Visibility.Collapsed;
        UpdateProfileWarnings();
    }

    private void UpdateProfileWarnings()
    {
        UpdateProfileWarning(ProfileQuietBtn, PowerProfile.Quiet);
        UpdateProfileWarning(ProfileBalancedBtn, PowerProfile.Balanced);
        UpdateProfileWarning(ProfilePerformanceBtn, PowerProfile.Performance);
        UpdateProfileWarning(ProfileTurboBtn, PowerProfile.Turbo);
    }

    private void UpdateProfileWarning(RadioButton pill, PowerProfile profile)
    {
        var pair = _draftCurves[profile];
        var warn = FanCurveHelper.HasHotZoneWarning(pair.Cpu) || FanCurveHelper.HasHotZoneWarning(pair.Gpu);
        SetProfileWarning(pill, warn ? Visibility.Visible : Visibility.Collapsed);
        pill.ToolTip = warn ? Loc.T("Fan speed is below 60% above 90°C — heavy loads may throttle.") : null;
    }

    private void UpdateProfileIndicators()
    {
        var active = _viewModel.ActivePowerProfile;
        ProfileQuietBtn.Tag = active == PowerProfile.Quiet ? Visibility.Visible : Visibility.Collapsed;
        ProfileBalancedBtn.Tag = active == PowerProfile.Balanced ? Visibility.Visible : Visibility.Collapsed;
        ProfilePerformanceBtn.Tag = active == PowerProfile.Performance ? Visibility.Visible : Visibility.Collapsed;
        ProfileTurboBtn.Tag = active == PowerProfile.Turbo ? Visibility.Visible : Visibility.Collapsed;

        var ecoLocked = _viewModel.FansLocked;
        EcoLockBadge.Visibility = ecoLocked ? Visibility.Visible : Visibility.Collapsed;
        BtnTest.IsEnabled = !ecoLocked;
        BtnTest.ToolTip = ecoLocked
            ? Loc.T("Eco locks fans to Auto")
            : Loc.T("Temporarily hold the selected waypoint speed for 10 seconds to hear its noise level.");
    }

    private void UpdateDirtyState()
    {
        var dirty = IsDirty;
        UnsavedBadge.Visibility = dirty ? Visibility.Visible : Visibility.Collapsed;
        BtnSave.IsEnabled = dirty;
    }

    internal void ApplyCornerStyle()
    {
        var radii = CornerStyles.Radii(CornerStyles.Current);
        Resources["FrameCornerRadius"] = new CornerRadius(radii.Frame);
        Resources["HeroCornerRadius"] = new CornerRadius(radii.Hero);
        Resources["SurfaceCornerRadius"] = new CornerRadius(radii.Surface);
        Resources["ChipCornerRadius"] = new CornerRadius(radii.Chip);
        Resources["MicroCornerRadius"] = new CornerRadius(radii.Micro);
    }

    internal void ApplyWindowOpacity(int percent)
    {
        Opacity = Math.Clamp(percent, 90, 100) / 100.0;
    }

    private void OnThemeChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.InvokeAsync(OnThemeChanged);
            return;
        }

        ApplyCornerStyle();
        ApplyThemeVisuals();
        UpdateLiveTelemetryUI();
        RedrawAll();
    }

    private void ApplyTemperatureUnit()
    {
        TogSnapToGrid.Content =
            Loc.F("Snap to Grid (5% / {0}{1})", TemperatureDisplay.Delta(5), TemperatureDisplay.Unit);
        WaypointTempUnit.Text = TemperatureDisplay.Unit;
    }

    private void ApplySurfaceTokens()
    {
        var isDesktop = string.Equals(SettingsProfile.Prefix, "Desktop", StringComparison.OrdinalIgnoreCase);
        Resources["CurveBgBrush"] = FindResource(isDesktop ? "DesktopBgBrush" : "WindowBgBrush");
        Resources["CurveSectionBrush"] = FindResource(isDesktop ? "DesktopPanelBrush" : "CardBgBrush");
        Resources["CurveInnerBrush"] = FindResource(isDesktop ? "DesktopPanelInnerBrush" : "PanelDeepBrush");
        Resources["CurveHoverBrush"] = FindResource(isDesktop ? "DesktopPanelHoverBrush" : "SurfaceHoverBrush");
        Resources["CurveBorderBrush"] = FindResource(isDesktop ? "DesktopLineBrush" : "BorderSubtleBrush");
        Resources["CurveBorder2Brush"] = FindResource(isDesktop ? "DesktopLine2Brush" : "DividerBrush");
    }

    private void ApplyThemeVisuals()
    {
        ApplySurfaceTokens();

        // Built dynamically so live accent/theme switches recolour cleanly (no frozen Freezables).
        var light = ThemeManager.IsLight;
        MainCardBorder.Effect = new DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = 24,
            ShadowDepth = light ? 6 : 8,
            Opacity = light ? 0.22 : 0.58
        };

        var accent = ThemeManager.Accent;
        var glow = new DropShadowEffect
        {
            Color = accent,
            BlurRadius = 11,
            ShadowDepth = 1.5,
            Opacity = light ? 0.25 : 0.45
        };

        CurveLine.Effect = glow;
        NodeTooltip.Effect = glow.Clone();

        var fill = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1)
        };
        fill.GradientStops.Add(new GradientStop(Color.FromArgb(light ? (byte)36 : (byte)48, accent.R, accent.G, accent.B), 0.0));
        fill.GradientStops.Add(new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 1.0));
        CurveAreaFill.Fill = fill;
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DashboardViewModel.ActivePowerProfile) or nameof(DashboardViewModel.FansLocked))
        {
            // Keep unsaved drafts intact; only update the active-machine indicator dot and Eco badge.
            UpdateProfileIndicators();
            if (_viewModel.FansLocked && _isAuditioning)
                StopAudition(restoreFans: false);
        }
        else if (e.PropertyName == nameof(DashboardViewModel.TemperatureUnitText))
        {
            ApplyTemperatureUnit();
            UpdateLiveTelemetryUI();
            RedrawAll();
        }
        else if (e.PropertyName is nameof(DashboardViewModel.LiveCpuTempC)
                 or nameof(DashboardViewModel.LiveGpuTempC)
                 or nameof(DashboardViewModel.LiveCpuRpm)
                 or nameof(DashboardViewModel.LiveGpuRpm)
                 or nameof(DashboardViewModel.GpuAsleep))
        {
            UpdateLiveTelemetryUI();
            RedrawLiveOverlay();
        }
    }

    private void UpdateLiveTelemetryUI()
    {
        var cpuTemp = _viewModel.LiveCpuTempC;
        var gpuTemp = _viewModel.LiveGpuTempC;
        var cpuRpm = _viewModel.LiveCpuRpm;
        var gpuRpm = _viewModel.LiveGpuRpm;
        var gpuAsleep = _viewModel.GpuAsleep || (gpuTemp <= 0 && cpuTemp > 0);

        TabCpuText.Text = cpuTemp > 0
            ? $"{Loc.T("CPU")} · {TemperatureDisplay.Short(cpuTemp)}"
            : Loc.T("CPU");
        TabGpuText.Text = gpuAsleep
            ? $"{Loc.T("GPU")} · D3"
            : gpuTemp > 0
                ? $"{Loc.T("GPU")} · {TemperatureDisplay.Short(gpuTemp)}"
                : Loc.T("GPU");

        var cpuCurve = _draftCurves[_selectedProfile].Cpu;
        var gpuCurve = _draftCurves[_selectedProfile].Gpu;

        if (_editingCpu)
        {
            if (cpuTemp <= 0)
            {
                LiveTelemetryText.Text = Loc.T("Waiting for telemetry");
                LiveDot.Fill = (Brush)FindResource("TextMutedBrush");
            }
            else
            {
                var target = FanCurveHelper.InterpolateSpeed(cpuCurve, cpuTemp);
                var rpmText = cpuRpm > 0 ? $" · {cpuRpm:N0} RPM" : "";
                LiveTelemetryText.Text = Loc.F("Live {0} → {1}%{2}", TemperatureDisplay.Short(cpuTemp), target, rpmText);
                LiveDot.Fill = (Brush)FindResource(cpuTemp >= FanRamp.NeverRampDownAtOrAbove ? "HotBrush" : "SuccessBrush");
            }
        }
        else if (gpuAsleep)
        {
            var cpuTarget = cpuTemp > 0 ? FanCurveHelper.InterpolateSpeed(cpuCurve, cpuTemp) : 0;
            var policySummary = _draftGpuSleepPolicy switch
            {
                GpuSleepFanPolicy.Minimum => Loc.T("Minimum (1%)"),
                GpuSleepFanPolicy.Fixed => Loc.F("Fixed ({0}%)", _draftGpuSleepFixedSpeed),
                _ => cpuTemp > 0
                    ? Loc.F("Following CPU ({0}%)", cpuTarget)
                    : Loc.T("Following CPU")
            };
            LiveTelemetryText.Text = Loc.F("dGPU asleep (D3) · {0}", policySummary);
            LiveDot.Fill = (Brush)FindResource("TextMutedBrush");
        }
        else if (gpuTemp <= 0)
        {
            LiveTelemetryText.Text = Loc.T("Waiting for telemetry");
            LiveDot.Fill = (Brush)FindResource("TextMutedBrush");
        }
        else
        {
            var target = FanCurveHelper.InterpolateSpeed(gpuCurve, gpuTemp);
            var rpmText = gpuRpm > 0 ? $" · {gpuRpm:N0} RPM" : "";
            LiveTelemetryText.Text = Loc.F("Live {0} → {1}%{2}", TemperatureDisplay.Short(gpuTemp), target, rpmText);
            LiveDot.Fill = (Brush)FindResource(gpuTemp >= FanRamp.NeverRampDownAtOrAbove ? "HotBrush" : "SuccessBrush");
        }

        if (_isAuditioning)
            UpdateAuditionButtonText();
    }

    // --- Window Events ---

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (IsLoaded)
            RedrawAll();
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

    private void CancelBtn_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_closingAfterSave || _closeConfirmed)
            return;

        if (IsDirty && !SuppressPrompts)
        {
            e.Cancel = true;
            UnsavedPrompt.Visibility = Visibility.Visible;
            return;
        }

        StopAudition(restoreFans: true);
    }

    private void PromptCancelBtn_Click(object sender, RoutedEventArgs e) =>
        UnsavedPrompt.Visibility = Visibility.Collapsed;

    private void PromptDiscardBtn_Click(object sender, RoutedEventArgs e)
    {
        _closeConfirmed = true;
        Close();
    }

    private void PromptSaveBtn_Click(object sender, RoutedEventArgs e)
    {
        CommitSave();
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        StopAudition(restoreFans: !_closingAfterSave);
        _auditionTimer.Stop();
        _flashTimer.Stop();
        ThemeManager.Changed -= OnThemeChanged;
        _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        base.OnClosed(e);
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        // Let TextBoxes handle normal typing/editing keys.
        if (Keyboard.FocusedElement is TextBox)
            return;

        if (e.Key == Key.Escape)
        {
            if (SavePresetBar.Visibility == Visibility.Visible)
            {
                SavePresetBar.Visibility = Visibility.Collapsed;
                e.Handled = true;
                return;
            }
            if (UnsavedPrompt.Visibility == Visibility.Visible)
            {
                UnsavedPrompt.Visibility = Visibility.Collapsed;
                e.Handled = true;
                return;
            }
            if (_isAuditioning)
            {
                StopAudition(restoreFans: true);
                e.Handled = true;
                return;
            }
            Close();
            e.Handled = true;
            return;
        }

        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

        if (ctrl && e.Key == Key.Z)
        {
            if (shift) RedoBtn_Click(this, new RoutedEventArgs());
            else UndoBtn_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.Y)
        {
            RedoBtn_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Tab)
        {
            var count = ActivePoints.Count;
            if (count > 0)
            {
                _selectedIndex = shift
                    ? (_selectedIndex - 1 + count) % count
                    : (_selectedIndex + 1) % count;
                RedrawAll();
            }
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Delete)
        {
            RemovePointAt(_selectedIndex);
            e.Handled = true;
            return;
        }

        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            var step = shift
                ? (TogSnapToGrid.IsChecked == true ? 1.0 : 5.0)
                : (TogSnapToGrid.IsChecked == true ? 5.0 : 1.0);

            var dx = e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0.0;
            var dy = e.Key == Key.Up ? step : e.Key == Key.Down ? -step : 0.0;
            NudgeSelectedPoint(dx, dy);
            e.Handled = true;
        }
    }

    // --- Profile, Tab, and Option Handlers ---

    private void ProfileTab_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;

        var profile = sender == ProfileQuietBtn ? PowerProfile.Quiet
            : sender == ProfilePerformanceBtn ? PowerProfile.Performance
            : sender == ProfileTurboBtn ? PowerProfile.Turbo
            : PowerProfile.Balanced;

        if (profile == _selectedProfile) return;
        _selectedProfile = profile;
        ClearPresetSelection();
        _selectedIndex = Math.Clamp(_selectedIndex, 0, Math.Max(0, ActivePoints.Count - 1));
        _hoveredIndex = -1;

        UpdateLiveTelemetryUI();
        RedrawAll();
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;

        _editingCpu = sender == TabCpu;
        _selectedIndex = Math.Clamp(_selectedIndex, 0, Math.Max(0, ActivePoints.Count - 1));
        _hoveredIndex = -1;

        UpdateContextLabels();
        UpdateLiveTelemetryUI();
        RedrawAll();
    }

    private void Sync_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;

        if (TogSync.IsChecked == true)
        {
            PushUndoSnapshot();
            OtherPoints = new List<Point>(ActivePoints);
            RefreshPresetSelectionLabel();
            ShowFlash(Loc.T("Synced CPU & GPU curves"));
            UpdateDirtyState();
            RedrawAll();
        }
    }

    private void ShowGhost_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        SettingsManager.Save(FanCurveHelper.ShowGhostSettingKey, TogShowGhost.IsChecked == true ? 1 : 0);
        RedrawGraph();
    }

    private void SnapToGrid_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        SettingsManager.Save(FanCurveHelper.SnapToGridSettingKey, TogSnapToGrid.IsChecked == true ? 1 : 0);
    }

    private void EnableCurve_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        var value = TogEnableCurve.IsChecked == true;
        if (value != _draftEnableCurve)
            PushUndoSnapshot();
        _draftEnableCurve = value;
        UpdateSaveButtonLabel();
        UpdateBannerVisibility();
        UpdateDirtyState();
    }

    private void BannerEnableBtn_Click(object sender, RoutedEventArgs e)
    {
        TogEnableCurve.IsChecked = true;
    }

    private void Monotonic_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        var value = TogMonotonic.IsChecked == true;
        if (value != _draftMonotonic)
            PushUndoSnapshot();
        _draftMonotonic = value;
        if (_draftMonotonic)
        {
            ActivePoints = FanCurveHelper.NormalizeMonotonic(ActivePoints);
            if (TogSync.IsChecked == true)
                OtherPoints = new List<Point>(ActivePoints);
            RefreshPresetSelectionLabel();
            RedrawAll();
        }
        UpdateDirtyState();
    }

    private void Ramp_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        if (sender is RadioButton { Tag: string value })
        {
            if (!string.Equals(value, _draftRampDown, StringComparison.Ordinal))
                PushUndoSnapshot();
            _draftRampDown = value;
            UpdateDirtyState();
        }
    }

    private void Response_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        if (sender is RadioButton { Tag: string value })
        {
            var normalized = FanCurveResponse.Normalize(value);
            if (!string.Equals(normalized, _draftResponse, StringComparison.Ordinal))
                PushUndoSnapshot();
            _draftResponse = normalized;
            UpdateDirtyState();
        }
    }

    private void GpuSleep_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        if (sender is RadioButton { Tag: string value })
        {
            var normalized = GpuSleepFanPolicy.Normalize(value);
            if (!string.Equals(normalized, _draftGpuSleepPolicy, StringComparison.Ordinal))
                PushUndoSnapshot();
            _draftGpuSleepPolicy = normalized;
            UpdateContextLabels();
            UpdateLiveTelemetryUI();
            UpdateDirtyState();
        }
    }

    private void SleepFixedBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitSleepFixedSpeed();
            e.Handled = true;
        }
    }

    private void SleepFixedBox_Commit(object sender, RoutedEventArgs e) => CommitSleepFixedSpeed();

    private void CommitSleepFixedSpeed()
    {
        if (_suppressEvents) return;
        if (int.TryParse(SleepFixedBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var speed))
        {
            var clamped = FanSafety.Clamp(speed);
            if (clamped != _draftGpuSleepFixedSpeed)
                PushUndoSnapshot();
            _draftGpuSleepFixedSpeed = clamped;
        }

        SleepFixedBox.Text = _draftGpuSleepFixedSpeed.ToString(CultureInfo.InvariantCulture);
        UpdateLiveTelemetryUI();
        UpdateDirtyState();
    }

    // --- Presets, Copy, Import/Export, Undo/Redo ---

    private void PopulatePresetCombo(string? selectId = null)
    {
        _syncingPresetCombo = true;
        PresetComboBox.Items.Clear();
        PresetComboBox.Items.Add(new PresetChoice { Id = "", Label = Loc.T("Presets...") });

        foreach (var preset in FanCurveHelper.GetBuiltInPresets())
        {
            PresetComboBox.Items.Add(new PresetChoice
            {
                Id = preset.Id,
                Label = Loc.T(preset.Name),
                Preset = preset
            });
        }

        foreach (var custom in FanCurveHelper.LoadCustomPresets())
        {
            PresetComboBox.Items.Add(new PresetChoice
            {
                Id = custom.Id,
                Label = custom.Name,
                Preset = custom
            });
        }

        var idx = 0;
        if (!string.IsNullOrEmpty(selectId))
        {
            for (int i = 0; i < PresetComboBox.Items.Count; i++)
            {
                if (PresetComboBox.Items[i] is PresetChoice c && c.Id == selectId)
                {
                    idx = i;
                    break;
                }
            }
        }

        PresetComboBox.SelectedIndex = idx;
        UpdateDeletePresetVisibility();
        _syncingPresetCombo = false;
    }

    private void ClearPresetSelection()
    {
        if (PresetComboBox.SelectedIndex <= 0) return;
        _syncingPresetCombo = true;
        PresetComboBox.SelectedIndex = 0;
        UpdateDeletePresetVisibility();
        _syncingPresetCombo = false;
    }

    private void RefreshPresetSelectionLabel()
    {
        if (PresetComboBox.SelectedItem is not PresetChoice choice || choice.Preset is not { } preset)
            return;

        var baseLabel = preset.IsBuiltIn ? Loc.T(preset.Name) : preset.Name;
        IReadOnlyList<Point> cpuRef = preset.CpuPoints;
        IReadOnlyList<Point> gpuRef = preset.GpuPoints;
        if (_draftMonotonic)
        {
            cpuRef = FanCurveHelper.NormalizeMonotonic(cpuRef);
            gpuRef = FanCurveHelper.NormalizeMonotonic(gpuRef);
        }

        var pair = _draftCurves[_selectedProfile];
        var modified =
            !FanCurveHelper.CurvesEqual(pair.Cpu, cpuRef) ||
            !FanCurveHelper.CurvesEqual(pair.Gpu, gpuRef);
        var label = modified ? Loc.F("{0} (modified)", baseLabel) : baseLabel;
        if (string.Equals(choice.Label, label, StringComparison.Ordinal))
            return;

        choice.Label = label;
        var index = PresetComboBox.SelectedIndex;
        _syncingPresetCombo = true;
        PresetComboBox.SelectedItem = null;
        PresetComboBox.SelectedIndex = index;
        UpdateDeletePresetVisibility();
        _syncingPresetCombo = false;
    }

    private void UpdateDeletePresetVisibility()
    {
        var isCustom = PresetComboBox.SelectedItem is PresetChoice { Preset: { IsBuiltIn: false } };
        BtnDeletePreset.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PresetComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || _syncingPresetCombo) return;
        UpdateDeletePresetVisibility();

        if (PresetComboBox.SelectedItem is not PresetChoice { Preset: { } preset })
            return;

        PushUndoSnapshot();
        var cpu = new List<Point>(preset.CpuPoints);
        var gpu = new List<Point>(preset.GpuPoints);
        if (_draftMonotonic)
        {
            cpu = FanCurveHelper.NormalizeMonotonic(cpu);
            gpu = FanCurveHelper.NormalizeMonotonic(gpu);
        }

        _draftCurves[_selectedProfile].Cpu = cpu;
        _draftCurves[_selectedProfile].Gpu = gpu;
        if (TogSync.IsChecked == true)
            OtherPoints = new List<Point>(ActivePoints);

        _selectedIndex = Math.Clamp(_selectedIndex, 0, ActivePoints.Count - 1);
        ShowFlash(Loc.F("Applied preset: {0}", Loc.T(preset.Name)));
        UpdateDirtyState();
        UpdateLiveTelemetryUI();
        RedrawAll();
        RefreshPresetSelectionLabel();
    }

    private void SavePresetBtn_Click(object sender, RoutedEventArgs e)
    {
        SavePresetBar.Visibility = SavePresetBar.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
        if (SavePresetBar.Visibility == Visibility.Visible)
        {
            PresetNameBox.Text = "";
            PresetNameBox.Focus();
        }
    }

    private void PresetNameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ConfirmSavePresetBtn_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            SavePresetBar.Visibility = Visibility.Collapsed;
            e.Handled = true;
        }
    }

    private void ConfirmSavePresetBtn_Click(object sender, RoutedEventArgs e)
    {
        var name = PresetNameBox.Text.Trim();
        if (name.Length == 0) return;

        var pair = _draftCurves[_selectedProfile];
        if (FanCurveHelper.SaveCustomPreset(name, pair.Cpu, pair.Gpu))
        {
            SavePresetBar.Visibility = Visibility.Collapsed;
            PopulatePresetCombo($"custom:{name}");
            ShowFlash(Loc.F("Saved preset: {0}", name));
        }
    }

    private void CancelSavePresetBtn_Click(object sender, RoutedEventArgs e) =>
        SavePresetBar.Visibility = Visibility.Collapsed;

    private void DeletePresetBtn_Click(object sender, RoutedEventArgs e)
    {
        if (PresetComboBox.SelectedItem is not PresetChoice { Preset: { IsBuiltIn: false } preset })
            return;

        if (FanCurveHelper.DeleteCustomPreset(preset.Name))
        {
            PopulatePresetCombo();
            ShowFlash(Loc.F("Deleted preset: {0}", preset.Name));
        }
    }

    private void CopyOtherBtn_Click(object sender, RoutedEventArgs e)
    {
        PushUndoSnapshot();
        OtherPoints = new List<Point>(ActivePoints);
        RefreshPresetSelectionLabel();
        ShowFlash(_editingCpu ? Loc.T("Copied CPU curve to GPU") : Loc.T("Copied GPU curve to CPU"));
        UpdateDirtyState();
        UpdateLiveTelemetryUI();
        RedrawAll();
    }

    private void CopyAllBtn_Click(object sender, RoutedEventArgs e)
    {
        PushUndoSnapshot();
        var src = _draftCurves[_selectedProfile];
        foreach (var profile in EditableProfiles)
        {
            if (profile == _selectedProfile) continue;
            _draftCurves[profile].Cpu = new List<Point>(src.Cpu);
            _draftCurves[profile].Gpu = new List<Point>(src.Gpu);
        }
        RefreshPresetSelectionLabel();
        ShowFlash(Loc.T("Copied curves to all profiles"));
        UpdateDirtyState();
        UpdateBannerVisibility();
    }

    private void ExportBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var pair = _draftCurves[_selectedProfile];
            var text = FanCurveHelper.ExportCurveText(pair.Cpu, pair.Gpu);
            Clipboard.SetText(text);
            ShowFlash(Loc.T("Copied curve to clipboard"));
        }
        catch
        {
            ShowFlash(Loc.T("Clipboard unavailable"), isError: true);
        }
    }

    private void ImportBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var text = Clipboard.ContainsText() ? Clipboard.GetText() : "";
            if (!FanCurveHelper.TryImportCurveText(text, out var cpu, out var gpu))
            {
                ShowFlash(Loc.T("Clipboard does not contain a valid curve"), isError: true);
                return;
            }

            PushUndoSnapshot();
            if (_draftMonotonic)
            {
                cpu = FanCurveHelper.NormalizeMonotonic(cpu);
                gpu = FanCurveHelper.NormalizeMonotonic(gpu);
            }

            _draftCurves[_selectedProfile].Cpu = cpu;
            _draftCurves[_selectedProfile].Gpu = gpu;
            if (TogSync.IsChecked == true)
                OtherPoints = new List<Point>(ActivePoints);
            RefreshPresetSelectionLabel();

            _selectedIndex = Math.Clamp(_selectedIndex, 0, ActivePoints.Count - 1);
            ShowFlash(Loc.T("Imported curve from clipboard"));
            UpdateDirtyState();
            UpdateLiveTelemetryUI();
            RedrawAll();
        }
        catch
        {
            ShowFlash(Loc.T("Failed to import curve"), isError: true);
        }
    }

    private void ShowFlash(string message, bool isError = false)
    {
        StatusFlashText.Text = message;
        StatusFlashText.Foreground = (Brush)FindResource(isError ? "WarnBrush" : "AccentBrush");
        StatusFlashText.Visibility = Visibility.Visible;
        _flashTimer.Stop();
        _flashTimer.Start();
    }

    private UndoSnapshot CaptureSnapshot()
    {
        var curves = new Dictionary<PowerProfile, ProfileCurvePair>();
        foreach (var profile in EditableProfiles)
        {
            var pair = _draftCurves[profile];
            curves[profile] = new ProfileCurvePair
            {
                Cpu = new List<Point>(pair.Cpu),
                Gpu = new List<Point>(pair.Gpu)
            };
        }

        return new UndoSnapshot(
            _selectedProfile,
            _editingCpu,
            curves,
            _draftEnableCurve,
            _draftRampDown,
            _draftResponse,
            _draftGpuSleepPolicy,
            _draftGpuSleepFixedSpeed,
            _draftMonotonic,
            _selectedIndex);
    }

    private void PushUndoSnapshot()
    {
        _undoStack.Add(CaptureSnapshot());
        if (_undoStack.Count > MaxUndoDepth)
            _undoStack.RemoveAt(0);
        _redoStack.Clear();
        UpdateUndoRedoButtons();
    }

    private void RestoreSnapshot(UndoSnapshot snapshot)
    {
        _selectedProfile = snapshot.Profile;
        _editingCpu = snapshot.IsCpu;
        foreach (var profile in EditableProfiles)
        {
            if (!snapshot.Curves.TryGetValue(profile, out var pair))
                continue;
            _draftCurves[profile] = new ProfileCurvePair
            {
                Cpu = new List<Point>(pair.Cpu),
                Gpu = new List<Point>(pair.Gpu)
            };
        }

        _draftEnableCurve = snapshot.EnableCurve;
        _draftRampDown = snapshot.RampDown;
        _draftResponse = snapshot.Response;
        _draftGpuSleepPolicy = snapshot.GpuSleepPolicy;
        _draftGpuSleepFixedSpeed = snapshot.GpuSleepFixedSpeed;
        _draftMonotonic = snapshot.Monotonic;
        _selectedIndex = Math.Clamp(snapshot.SelectedIndex, 0, Math.Max(0, ActivePoints.Count - 1));
        SyncControlsFromDrafts();
        RefreshPresetSelectionLabel();
        UpdateDirtyState();
        UpdateLiveTelemetryUI();
        RedrawAll();
    }

    private void UndoBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_undoStack.Count == 0) return;
        _redoStack.Add(CaptureSnapshot());
        var snap = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        RestoreSnapshot(snap);
        UpdateUndoRedoButtons();
    }

    private void RedoBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_redoStack.Count == 0) return;
        _undoStack.Add(CaptureSnapshot());
        var snap = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);
        RestoreSnapshot(snap);
        UpdateUndoRedoButtons();
    }

    private void UpdateUndoRedoButtons()
    {
        BtnUndo.IsEnabled = _undoStack.Count > 0;
        BtnRedo.IsEnabled = _redoStack.Count > 0;
    }

    // --- Acoustic Audition ---

    private void TestBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_isAuditioning)
        {
            StopAudition(restoreFans: true);
            return;
        }

        if (_viewModel.FansLocked || ActivePoints.Count == 0)
            return;

        _selectedIndex = Math.Clamp(_selectedIndex, 0, ActivePoints.Count - 1);
        var speed = FanSafety.Clamp((int)Math.Round(ActivePoints[_selectedIndex].Y));

        int cpuSpeed, gpuSpeed;
        if (TogSync.IsChecked == true)
        {
            cpuSpeed = speed;
            gpuSpeed = speed;
        }
        else if (_editingCpu)
        {
            cpuSpeed = speed;
            var gpuTemp = _viewModel.LiveGpuTempC;
            gpuSpeed = gpuTemp > 0
                ? FanCurveHelper.InterpolateSpeed(_draftCurves[_selectedProfile].Gpu, gpuTemp)
                : FanSafety.Clamp(_viewModel.GpuFanSpeed);
        }
        else
        {
            gpuSpeed = speed;
            var cpuTemp = _viewModel.LiveCpuTempC;
            cpuSpeed = cpuTemp > 0
                ? FanCurveHelper.InterpolateSpeed(_draftCurves[_selectedProfile].Cpu, cpuTemp)
                : FanSafety.Clamp(_viewModel.CpuFanSpeed);
        }

        _isAuditioning = true;
        _auditionRemaining = AuditionSeconds;
        _auditionPercent = speed;

        FanCurveAudition.StartLease(TimeSpan.FromSeconds(AuditionSeconds + 2));
        _ = AcerWmiManager.SetCustomFansAsync(cpuSpeed, gpuSpeed);

        TestDot.Fill = (Brush)FindResource("WarnBrush");
        UpdateAuditionButtonText();
        _auditionTimer.Start();
    }

    private void AuditionTimer_Tick(object? sender, EventArgs e)
    {
        _auditionRemaining--;
        if (_auditionRemaining <= 0)
        {
            StopAudition(restoreFans: true);
            return;
        }

        FanCurveAudition.StartLease(TimeSpan.FromSeconds(_auditionRemaining + 2));
        UpdateAuditionButtonText();
    }

    private void UpdateAuditionButtonText()
    {
        var rpm = _editingCpu ? _viewModel.LiveCpuRpm : _viewModel.LiveGpuRpm;
        var rpmPart = rpm > 0 ? $" · {rpm:N0} RPM" : "";
        TestBtnText.Text = Loc.F("Stop · {0}% ({1}s{2})", _auditionPercent, _auditionRemaining, rpmPart);
    }

    private void StopAudition(bool restoreFans)
    {
        if (!_isAuditioning)
            return;

        _isAuditioning = false;
        _auditionTimer.Stop();
        FanCurveAudition.ClearLease();

        TestDot.Fill = (Brush)FindResource("AccentBrush");
        TestBtnText.Text = Loc.T("Test");

        if (restoreFans && !_viewModel.FansLocked)
        {
            var lastMode = SettingsManager.Get("LastFanMode", "Auto");
            if (Enum.TryParse<FanProfile>(lastMode, out var mode) && mode != FanProfile.Medium)
            {
                _ = AcerWmiManager.SetFansAsync(mode);
            }
            else if (!_viewModel.IsCurveModeEnabled)
            {
                _ = AcerWmiManager.SetCustomFansAsync(_viewModel.CpuFanSpeed, _viewModel.GpuFanSpeed);
            }
            FanCurveChangeSignal.Notify();
        }
    }

    // --- Reset & Save ---

    private void ResetBtn_Click(object sender, RoutedEventArgs e)
    {
        PushUndoSnapshot();
        if (_editingCpu)
            _draftCurves[_selectedProfile].Cpu = new List<Point>(FanCurveHelper.GetDefaultCpuCurve(_selectedProfile));
        else
            _draftCurves[_selectedProfile].Gpu = new List<Point>(FanCurveHelper.GetDefaultGpuCurve(_selectedProfile));

        if (TogSync.IsChecked == true)
            OtherPoints = new List<Point>(ActivePoints);
        RefreshPresetSelectionLabel();

        _selectedIndex = Math.Clamp(_selectedIndex, 0, Math.Max(0, ActivePoints.Count - 1));
        ShowFlash(Loc.F("Reset {0} curve to default", _editingCpu ? Loc.T("CPU") : Loc.T("GPU")));
        UpdateDirtyState();
        UpdateLiveTelemetryUI();
        RedrawAll();
    }

    private void SaveBtn_Click(object sender, RoutedEventArgs e)
    {
        CommitSave();
        Close();
    }

    private void CommitSave()
    {
        StopAudition(restoreFans: false);

        foreach (var profile in EditableProfiles)
        {
            var suffix = profile.ToString();
            FanCurveHelper.SaveCurveToRegistry($"CpuCurve_{suffix}", _draftCurves[profile].Cpu);
            FanCurveHelper.SaveCurveToRegistry($"GpuCurve_{suffix}", _draftCurves[profile].Gpu);

            _baselineCurves[profile].Cpu = new List<Point>(_draftCurves[profile].Cpu);
            _baselineCurves[profile].Gpu = new List<Point>(_draftCurves[profile].Gpu);
        }

        SettingsManager.Save(FanCurveHelper.MonotonicSettingKey, _draftMonotonic ? 1 : 0);
        _baselineMonotonic = _draftMonotonic;

        _viewModel.FanRampDown = _draftRampDown;
        _viewModel.FanCurveResponse = _draftResponse;
        _viewModel.FanCurveGpuSleepPolicy = _draftGpuSleepPolicy;
        _viewModel.FanCurveGpuSleepFixedSpeed = _draftGpuSleepFixedSpeed;

        _baselineRampDown = _draftRampDown;
        _baselineResponse = _draftResponse;
        _baselineGpuSleepPolicy = _draftGpuSleepPolicy;
        _baselineGpuSleepFixedSpeed = _draftGpuSleepFixedSpeed;
        _baselineEnableCurve = _draftEnableCurve;

        if (_draftEnableCurve)
        {
            // Keep AutoSwitch's AC/DC memory in sync so the next power transition does not
            // silently restore Auto.
            SettingsManager.Save("LastFanMode", "Medium");
            var isOnline = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus ==
                           System.Windows.Forms.PowerLineStatus.Online;
            SettingsManager.Save(isOnline ? "LastAcFanMode" : "LastDcFanMode", "Medium");
            _viewModel.IsCustomFanEnabled = true;
            _viewModel.IsCurveModeEnabled = true;
        }
        else
        {
            _viewModel.IsCurveModeEnabled = false;
        }

        FanCurveChangeSignal.Notify();
        _closingAfterSave = true;
        UpdateDirtyState();
    }

    // --- Graph Editing ---

    private void AddPointBtn_Click(object sender, RoutedEventArgs e)
    {
        var pts = ActivePoints.OrderBy(p => p.X).ToList();
        if (pts.Count >= FanCurveHelper.MaxPoints)
        {
            ShowFlash(Loc.F("Maximum {0} waypoints", FanCurveHelper.MaxPoints), isError: true);
            return;
        }

        if (pts.Count < FanCurveHelper.MinPoints)
        {
            ShowFlash(Loc.F("Minimum {0} waypoints required", FanCurveHelper.MinPoints), isError: true);
            return;
        }

        double insertTemp;
        double insertSpeed;
        if (_selectedIndex >= 0 && _selectedIndex < pts.Count - 1)
        {
            insertTemp = (pts[_selectedIndex].X + pts[_selectedIndex + 1].X) / 2.0;
            insertSpeed = (pts[_selectedIndex].Y + pts[_selectedIndex + 1].Y) / 2.0;
        }
        else
        {
            // Pick the widest gap between adjacent points.
            int widest = 0;
            double bestSpan = -1;
            for (int i = 0; i < pts.Count - 1; i++)
            {
                double span = pts[i + 1].X - pts[i].X;
                if (span > bestSpan)
                {
                    bestSpan = span;
                    widest = i;
                }
            }
            insertTemp = (pts[widest].X + pts[widest + 1].X) / 2.0;
            insertSpeed = (pts[widest].Y + pts[widest + 1].Y) / 2.0;
        }

        TryInsertPointAndRedraw(insertTemp, insertSpeed);
    }

    private void RemovePointBtn_Click(object sender, RoutedEventArgs e) =>
        RemovePointAt(_selectedIndex);

    private void TryInsertPointAndRedraw(double tempC, double speed)
    {
        var snap = TogSnapToGrid.IsChecked == true;
        if (!FanCurveHelper.TryInsertPoint(ActivePoints, tempC, speed, snap, _draftMonotonic, out var updated, out var insertedIndex))
        {
            ShowFlash(
                ActivePoints.Count >= FanCurveHelper.MaxPoints
                    ? Loc.F("Maximum {0} waypoints", FanCurveHelper.MaxPoints)
                    : Loc.T("No space to add a waypoint here"),
                isError: true);
            return;
        }

        PushUndoSnapshot();
        ActivePoints = updated;
        if (TogSync.IsChecked == true)
            OtherPoints = new List<Point>(updated);
        RefreshPresetSelectionLabel();
        _selectedIndex = insertedIndex;
        UpdateDirtyState();
        UpdateLiveTelemetryUI();
        RedrawAll();
    }

    private void RemovePointAt(int index)
    {
        if (!FanCurveHelper.TryRemovePoint(ActivePoints, index, out var updated))
        {
            ShowFlash(Loc.F("Minimum {0} waypoints required", FanCurveHelper.MinPoints), isError: true);
            return;
        }

        PushUndoSnapshot();
        ActivePoints = updated;
        if (TogSync.IsChecked == true)
            OtherPoints = new List<Point>(updated);
        RefreshPresetSelectionLabel();
        _selectedIndex = Math.Clamp(index, 0, updated.Count - 1);
        _hoveredIndex = -1;
        HideTooltipAndCrosshairs();
        UpdateDirtyState();
        UpdateLiveTelemetryUI();
        RedrawAll();
    }

    private void NudgeSelectedPoint(double deltaTemp, double deltaSpeed)
    {
        var pts = ActivePoints;
        if (pts.Count == 0 || _selectedIndex < 0 || _selectedIndex >= pts.Count)
            return;

        var current = pts[_selectedIndex];
        var nextTemp = current.X + deltaTemp;
        var nextSpeed = current.Y + deltaSpeed;
        var snap = TogSnapToGrid.IsChecked == true && (Keyboard.Modifiers & ModifierKeys.Shift) == 0;

        var updated = FanCurveHelper.ApplyPointEdit(pts, _selectedIndex, nextTemp, nextSpeed, snap, _draftMonotonic);
        if (FanCurveHelper.CurvesEqual(pts, updated))
            return;

        PushUndoSnapshot();
        ActivePoints = updated;
        if (TogSync.IsChecked == true)
            OtherPoints = new List<Point>(updated);
        RefreshPresetSelectionLabel();
        UpdateDirtyState();
        UpdateLiveTelemetryUI();
        RedrawAll();
    }

    private void WaypointInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitWaypointInputs();
            e.Handled = true;
        }
    }

    private void WaypointInput_Commit(object sender, RoutedEventArgs e) => CommitWaypointInputs();

    private void CommitWaypointInputs()
    {
        if (_suppressEvents) return;
        var pts = ActivePoints;
        if (pts.Count == 0 || _selectedIndex < 0 || _selectedIndex >= pts.Count)
            return;

        var current = pts[_selectedIndex];
        double tempC = current.X;
        double speed = current.Y;

        if (double.TryParse(WaypointTempBox.Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out var parsedTemp))
        {
            tempC = TemperatureDisplay.UseFahrenheit
                ? Math.Round((parsedTemp - 32.0) * 5.0 / 9.0)
                : parsedTemp;
        }

        if (double.TryParse(WaypointSpeedBox.Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out var parsedSpeed))
        {
            speed = parsedSpeed;
        }

        var updated = FanCurveHelper.ApplyPointEdit(pts, _selectedIndex, tempC, speed, snapToGrid: false, _draftMonotonic);
        if (!FanCurveHelper.CurvesEqual(pts, updated))
        {
            PushUndoSnapshot();
            ActivePoints = updated;
            if (TogSync.IsChecked == true)
                OtherPoints = new List<Point>(updated);
            RefreshPresetSelectionLabel();
            UpdateDirtyState();
            UpdateLiveTelemetryUI();
        }

        RedrawAll();
    }

    private void GraphCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && _draggingIndex == -1 && _hoveredIndex == -1)
        {
            var pos = e.GetPosition(GraphCanvas);
            TryInsertPointAndRedraw(XToTemp(pos.X), YToSpeed(pos.Y));
            e.Handled = true;
        }
    }

    private void Handle_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is Grid handle && handle.Tag is int index)
        {
            _selectedIndex = index;
            _draggingIndex = index;
            _dragStartSnapshot = CaptureSnapshot();
            _dragModified = false;

            Mouse.Capture(GraphCanvas);
            UpdateWaypointStrip();
            RedrawGraph();
            ShowTooltipForIndex(index, showCrosshairs: true);
            e.Handled = true;
        }
    }

    private void Handle_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is Grid handle && handle.Tag is int index)
        {
            RemovePointAt(index);
            e.Handled = true;
        }
    }

    private void Handle_MouseEnter(object sender, MouseEventArgs e)
    {
        if (_draggingIndex != -1) return;
        if (sender is Grid handle && handle.Tag is int index)
        {
            _hoveredIndex = index;
            RedrawGraph();
            ShowTooltipForIndex(index, showCrosshairs: true);
        }
    }

    private void Handle_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_draggingIndex != -1) return;
        _hoveredIndex = -1;
        RedrawGraph();
        HideTooltipAndCrosshairs();
    }

    private void GraphCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (_draggingIndex == -1)
        {
            if (_hoveredIndex == -1)
                ShowPlotReadout(XToTemp(e.GetPosition(GraphCanvas).X));
            return;
        }

        var pos = e.GetPosition(GraphCanvas);
        double newTemp = XToTemp(pos.X);
        double newSpeed = YToSpeed(pos.Y);
        var snap = TogSnapToGrid.IsChecked == true;

        var before = ActivePoints;
        var updated = FanCurveHelper.ApplyPointEdit(before, _draggingIndex, newTemp, newSpeed, snap, _draftMonotonic);
        if (!FanCurveHelper.CurvesEqual(before, updated))
        {
            _dragModified = true;
            ActivePoints = updated;
            if (TogSync.IsChecked == true)
                OtherPoints = new List<Point>(updated);
            UpdateDirtyState();
            UpdateBannerVisibility();
            UpdateLiveTelemetryUI();
        }

        RedrawGraph();
        UpdateWaypointStrip();
        ShowTooltipForIndex(_draggingIndex, showCrosshairs: true);
    }

    private void GraphCanvas_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_draggingIndex != -1 || _hoveredIndex != -1) return;
        HideTooltipAndCrosshairs();
    }

    private void GraphCanvas_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_draggingIndex == -1) return;
        FinishDrag();
        Mouse.Capture(null);
    }

    private void GraphCanvas_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_draggingIndex == -1) return;
        FinishDrag();
    }

    private void FinishDrag()
    {
        if (_dragModified && _dragStartSnapshot != null)
        {
            RefreshPresetSelectionLabel();
            _undoStack.Add(_dragStartSnapshot);
            if (_undoStack.Count > MaxUndoDepth)
                _undoStack.RemoveAt(0);
            _redoStack.Clear();
            UpdateUndoRedoButtons();
        }

        _draggingIndex = -1;
        _dragStartSnapshot = null;
        _dragModified = false;
        HideTooltipAndCrosshairs();
        RedrawAll();
    }

    // --- Rendering ---

    private void RedrawAll()
    {
        ActivePoints = ActivePoints.OrderBy(p => p.X).ToList();
        _selectedIndex = Math.Clamp(_selectedIndex, 0, Math.Max(0, ActivePoints.Count - 1));

        UpdateWaypointStrip();
        UpdateBannerVisibility();

        if (GraphCanvas.ActualWidth <= PlotPad * 2 || GraphCanvas.ActualHeight <= PlotPad * 2)
            return;

        RedrawGridAndAxes();
        RedrawGraph();
    }

    private void RedrawGridAndAxes()
    {
        var w = GraphCanvas.ActualWidth;
        var h = GraphCanvas.ActualHeight;
        if (w <= PlotPad * 2 || h <= PlotPad * 2) return;

        GridCanvas.Children.Clear();
        YAxisCanvas.Children.Clear();
        XAxisCanvas.Children.Clear();

        var gridBrush = (Brush)FindResource("GridLineBrush");
        var borderBrush = (Brush)FindResource("CurveBorderBrush");
        var mutedBrush = (Brush)FindResource("TextMutedBrush");
        var dimBrush = (Brush)FindResource("TextDimBrush");
        var hotBrush = (Brush)FindResource("HotBrush");
        var dangerBgBrush = (Brush)FindResource("DangerBannerBgBrush");
        var numFont = (FontFamily)FindResource("NumFontFamily");

        // 90°C–100°C hot-zone shading (where ramp-down and smoothing are bypassed).
        double x90 = TempToX(FanRamp.NeverRampDownAtOrAbove);
        double x100 = TempToX(MaxTemp);
        double y100 = SpeedToY(100);
        double y0 = SpeedToY(0);

        var hotBand = new Rectangle
        {
            Width = Math.Max(0, x100 - x90),
            Height = Math.Max(0, y0 - y100),
            Fill = dangerBgBrush,
            Opacity = 0.36
        };
        Canvas.SetLeft(hotBand, x90);
        Canvas.SetTop(hotBand, y100);
        GridCanvas.Children.Add(hotBand);

        var hotLabel = new TextBlock
        {
            Text = $"{TemperatureDisplay.Short(FanRamp.NeverRampDownAtOrAbove)}+",
            Foreground = hotBrush,
            FontFamily = numFont,
            FontSize = 9.5,
            FontWeight = FontWeights.Bold,
            Opacity = 0.85,
            ToolTip = Loc.T("Ramp-down and smoothing are bypassed at ≥ 90°C.")
        };
        hotLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(hotLabel, Math.Max(x90 + 4, (x90 + x100 - hotLabel.DesiredSize.Width) / 2.0));
        Canvas.SetTop(hotLabel, Math.Max(y100 + 4, y0 - hotLabel.DesiredSize.Height - 10));
        GridCanvas.Children.Add(hotLabel);

        // Horizontal Y-axis gridlines aligned exactly to SpeedToY.
        int[] yTicks = [100, 75, 50, 25, 1];
        foreach (var pct in yTicks)
        {
            double py = SpeedToY(pct);
            var line = new Line
            {
                X1 = TempToX(MinTemp),
                X2 = TempToX(MaxTemp),
                Y1 = py,
                Y2 = py,
                Stroke = pct is 1 or 100 ? borderBrush : gridBrush,
                StrokeThickness = 1
            };
            GridCanvas.Children.Add(line);

            var label = new TextBlock
            {
                Text = $"{pct}%",
                Foreground = pct is 1 or 100 ? mutedBrush : dimBrush,
                FontFamily = numFont,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Width = 34,
                TextAlignment = TextAlignment.Right
            };
            label.Measure(new Size(34, double.PositiveInfinity));
            Canvas.SetLeft(label, 0);
            Canvas.SetTop(label, py - label.DesiredSize.Height / 2.0);
            YAxisCanvas.Children.Add(label);
        }

        // Vertical X-axis gridlines aligned exactly to TempToX.
        int[] xTicks = [30, 45, 60, 75, 90, 100];
        foreach (var temp in xTicks)
        {
            double px = TempToX(temp);
            var isHot = temp >= FanRamp.NeverRampDownAtOrAbove;
            var line = new Line
            {
                X1 = px,
                X2 = px,
                Y1 = y100,
                Y2 = y0,
                Stroke = temp == FanRamp.NeverRampDownAtOrAbove ? hotBrush : gridBrush,
                StrokeThickness = 1,
                Opacity = temp == FanRamp.NeverRampDownAtOrAbove ? 0.35 : 1.0
            };
            GridCanvas.Children.Add(line);

            var label = new TextBlock
            {
                Text = TemperatureDisplay.Short(temp),
                Foreground = temp == 100 ? hotBrush : isHot ? hotBrush : mutedBrush,
                FontFamily = numFont,
                FontSize = 10,
                FontWeight = temp == 100 ? FontWeights.Bold : FontWeights.SemiBold
            };
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double lx = px - label.DesiredSize.Width / 2.0;
            lx = Math.Clamp(lx, 0, Math.Max(0, w - label.DesiredSize.Width));
            Canvas.SetLeft(label, lx);
            Canvas.SetTop(label, 5);
            XAxisCanvas.Children.Add(label);
        }
    }

    private void RedrawGraph()
    {
        var w = GraphCanvas.ActualWidth;
        var h = GraphCanvas.ActualHeight;
        if (w <= PlotPad * 2 || h <= PlotPad * 2) return;

        var points = ActivePoints;
        if (points.Count == 0)
        {
            ClearHandles();
            CurveLine.Points = new PointCollection();
            CurveAreaFill.Points = new PointCollection();
            return;
        }

        // 1. Ghost curve for the opposite fan.
        if (TogShowGhost.IsChecked == true && OtherPoints.Count >= 2)
        {
            var otherSorted = OtherPoints.OrderBy(p => p.X).ToList();
            var ghostPts = new PointCollection();
            double ox0 = TempToX(otherSorted[0].X);
            double oy0 = SpeedToY(otherSorted[0].Y);
            if (ox0 > TempToX(MinTemp))
                ghostPts.Add(new Point(TempToX(MinTemp), oy0));
            foreach (var p in otherSorted)
                ghostPts.Add(new Point(TempToX(p.X), SpeedToY(p.Y)));
            double oxLast = TempToX(otherSorted[^1].X);
            double oyLast = SpeedToY(otherSorted[^1].Y);
            if (oxLast < TempToX(MaxTemp))
                ghostPts.Add(new Point(TempToX(MaxTemp), oyLast));

            OtherFanGhostLine.Points = ghostPts;
            OtherFanGhostLine.Visibility = Visibility.Visible;
        }
        else
        {
            OtherFanGhostLine.Visibility = Visibility.Collapsed;
        }

        // 2. Main curve polyline + gradient fill polygon + dashed left/right flat extensions.
        double leftEdgeX = TempToX(MinTemp);
        double rightEdgeX = TempToX(MaxTemp);
        double baseLineY = SpeedToY(0);

        double firstPx = TempToX(points[0].X);
        double firstPy = SpeedToY(points[0].Y);
        double lastPx = TempToX(points[^1].X);
        double lastPy = SpeedToY(points[^1].Y);

        var linePts = new PointCollection();
        var areaPts = new PointCollection { new Point(leftEdgeX, baseLineY) };

        if (firstPx > leftEdgeX + 0.5)
        {
            areaPts.Add(new Point(leftEdgeX, firstPy));
            FlatExtLeft.X1 = leftEdgeX;
            FlatExtLeft.Y1 = firstPy;
            FlatExtLeft.X2 = firstPx;
            FlatExtLeft.Y2 = firstPy;
            FlatExtLeft.Visibility = Visibility.Visible;
        }
        else
        {
            FlatExtLeft.Visibility = Visibility.Collapsed;
        }

        for (int i = 0; i < points.Count; i++)
        {
            var pt = new Point(TempToX(points[i].X), SpeedToY(points[i].Y));
            linePts.Add(pt);
            areaPts.Add(pt);
        }

        if (lastPx < rightEdgeX - 0.5)
        {
            areaPts.Add(new Point(rightEdgeX, lastPy));
            FlatExtRight.X1 = lastPx;
            FlatExtRight.Y1 = lastPy;
            FlatExtRight.X2 = rightEdgeX;
            FlatExtRight.Y2 = lastPy;
            FlatExtRight.Visibility = Visibility.Visible;
        }
        else
        {
            FlatExtRight.Visibility = Visibility.Collapsed;
        }

        areaPts.Add(new Point(rightEdgeX, baseLineY));

        CurveLine.Points = linePts;
        CurveAreaFill.Points = areaPts;

        // 3. Waypoint handles (reused when count matches).
        var panelBrush = (Brush)FindResource("CurveSectionBrush");
        var accentBrush = (Brush)FindResource("AccentBrush");
        var accentDeepBrush = (Brush)FindResource("AccentDeepBrush");

        if (_pointHandles.Count != points.Count)
        {
            ClearHandles();
            for (int i = 0; i < points.Count; i++)
            {
                var container = new Grid
                {
                    Width = 26,
                    Height = 26,
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    Tag = i
                };

                var halo = new Ellipse
                {
                    Width = 24,
                    Height = 24,
                    Fill = accentBrush,
                    Opacity = 0.0,
                    IsHitTestVisible = false
                };

                var outer = new Ellipse
                {
                    Width = 16,
                    Height = 16,
                    Fill = panelBrush,
                    Stroke = accentDeepBrush,
                    StrokeThickness = 2.2,
                    IsHitTestVisible = false
                };

                var inner = new Ellipse
                {
                    Width = 6,
                    Height = 6,
                    Fill = accentDeepBrush,
                    IsHitTestVisible = false
                };

                container.Children.Add(halo);
                container.Children.Add(outer);
                container.Children.Add(inner);

                container.MouseLeftButtonDown += Handle_MouseDown;
                container.MouseRightButtonDown += Handle_RightClick;
                container.MouseEnter += Handle_MouseEnter;
                container.MouseLeave += Handle_MouseLeave;

                _pointHandles.Add(container);
                GraphCanvas.Children.Add(container);
            }
        }

        for (int i = 0; i < points.Count; i++)
        {
            double px = TempToX(points[i].X);
            double py = SpeedToY(points[i].Y);
            bool active = i == _selectedIndex || i == _hoveredIndex || i == _draggingIndex;

            var container = (Grid)_pointHandles[i];
            container.Tag = i;
            var halo = (Ellipse)container.Children[0];
            var outer = (Ellipse)container.Children[1];
            var inner = (Ellipse)container.Children[2];

            halo.Fill = accentBrush;
            halo.Opacity = i == _draggingIndex ? 0.30 : active ? 0.18 : 0.0;
            outer.Fill = panelBrush;
            outer.Stroke = active ? accentBrush : accentDeepBrush;
            outer.StrokeThickness = active ? 2.6 : 2.1;
            inner.Fill = active ? accentBrush : accentDeepBrush;

            Canvas.SetLeft(container, px - 13);
            Canvas.SetTop(container, py - 13);
            Panel.SetZIndex(container, active ? 50 : 20);
        }

        RedrawLiveOverlay();
        Panel.SetZIndex(NodeTooltip, 999);
    }

    private void ClearHandles()
    {
        foreach (var h in _pointHandles)
            GraphCanvas.Children.Remove(h);
        _pointHandles.Clear();
    }

    private void RedrawLiveOverlay()
    {
        var w = GraphCanvas.ActualWidth;
        var h = GraphCanvas.ActualHeight;
        if (w <= PlotPad * 2 || h <= PlotPad * 2 || ActivePoints.Count == 0)
        {
            LiveTempLine.Visibility = Visibility.Collapsed;
            LivePointDot.Visibility = Visibility.Collapsed;
            return;
        }

        var gpuAsleep = !_editingCpu && (_viewModel.GpuAsleep || (_viewModel.LiveGpuTempC <= 0 && _viewModel.LiveCpuTempC > 0));
        var liveTemp = _editingCpu ? _viewModel.LiveCpuTempC : _viewModel.LiveGpuTempC;

        if (gpuAsleep || liveTemp <= 0)
        {
            LiveTempLine.Visibility = Visibility.Collapsed;
            LivePointDot.Visibility = Visibility.Collapsed;
            return;
        }

        var clampedTemp = Math.Clamp(liveTemp, MinTemp, MaxTemp);
        var speed = FanCurveHelper.InterpolateSpeed(ActivePoints, liveTemp);
        double px = TempToX(clampedTemp);
        double py = SpeedToY(speed);

        LiveTempLine.X1 = px;
        LiveTempLine.X2 = px;
        LiveTempLine.Y1 = SpeedToY(100);
        LiveTempLine.Y2 = SpeedToY(0);
        LiveTempLine.Visibility = Visibility.Visible;

        Canvas.SetLeft(LivePointDot, px - 5);
        Canvas.SetTop(LivePointDot, py - 5);
        LivePointDot.Fill = (Brush)FindResource(liveTemp >= FanRamp.NeverRampDownAtOrAbove ? "HotBrush" : "SuccessBrush");
        LivePointDot.Visibility = Visibility.Visible;
        Panel.SetZIndex(LivePointDot, 15);
    }

    private void UpdateWaypointStrip()
    {
        var pts = ActivePoints;
        var prev = _suppressEvents;
        _suppressEvents = true;

        var accentBrush = (Brush)FindResource("AccentBrush");
        var accentActiveBg = (Brush)FindResource("AccentActiveBgBrush");
        var borderBrush = (Brush)FindResource("CurveBorderBrush");
        var chipBg = (Brush)FindResource("CurveInnerBrush");
        var textPrimary = (Brush)FindResource("TextPrimaryBrush");
        var textMuted = (Brush)FindResource("TextMutedBrush");
        var numFont = (FontFamily)FindResource("NumFontFamily");
        var chipRadius = (CornerRadius)FindResource("ChipCornerRadius");

        if (_waypointChips.Count != pts.Count)
        {
            WaypointStripPanel.Children.Clear();
            _waypointChips.Clear();

            for (int i = 0; i < pts.Count; i++)
            {
                var btn = new Button
                {
                    Margin = new Thickness(0, 2, 5, 2),
                    Cursor = Cursors.Hand,
                    Focusable = false,
                    Tag = i
                };
                btn.Click += (s, _) =>
                {
                    if (s is Button { Tag: int idx })
                    {
                        _selectedIndex = idx;
                        RedrawAll();
                    }
                };

                var border = new Border
                {
                    CornerRadius = chipRadius,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(8, 3, 8, 3)
                };
                var text = new TextBlock
                {
                    FontFamily = numFont,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold
                };
                border.Child = text;
                btn.Content = border;
                btn.Template = CreatePlainButtonTemplate();

                _waypointChips.Add(btn);
                WaypointStripPanel.Children.Add(btn);
            }
        }

        for (int i = 0; i < pts.Count; i++)
        {
            var btn = _waypointChips[i];
            btn.Tag = i;
            var border = (Border)btn.Content;
            var text = (TextBlock)border.Child;
            var selected = i == _selectedIndex;

            border.CornerRadius = chipRadius;
            border.Background = selected ? accentActiveBg : chipBg;
            border.BorderBrush = selected ? accentBrush : borderBrush;
            text.FontFamily = numFont;
            text.Foreground = selected ? textPrimary : textMuted;
            text.Text = $"#{i + 1}  {TemperatureDisplay.Short((int)Math.Round(pts[i].X))} · {(int)Math.Round(pts[i].Y)}%";
        }

        if (pts.Count > 0 && _selectedIndex >= 0 && _selectedIndex < pts.Count)
        {
            var sel = pts[_selectedIndex];
            if (!WaypointTempBox.IsKeyboardFocused)
                WaypointTempBox.Text = TemperatureDisplay.Convert((int)Math.Round(sel.X)).ToString(CultureInfo.CurrentCulture);
            if (!WaypointSpeedBox.IsKeyboardFocused)
                WaypointSpeedBox.Text = ((int)Math.Round(sel.Y)).ToString(CultureInfo.CurrentCulture);
        }

        BtnAddPoint.IsEnabled = pts.Count < FanCurveHelper.MaxPoints;
        BtnRemovePoint.IsEnabled = pts.Count > FanCurveHelper.MinPoints;

        _suppressEvents = prev;
    }

    private static ControlTemplate CreatePlainButtonTemplate()
    {
        var template = new ControlTemplate(typeof(Button));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        template.VisualTree = presenter;
        return template;
    }

    private void ShowTooltipForIndex(int index, bool showCrosshairs)
    {
        var pts = ActivePoints;
        if (index < 0 || index >= pts.Count) return;

        var pt = pts[index];
        ShowTooltipAt(TempToX(pt.X), SpeedToY(pt.Y), $"{TemperatureDisplay.Short((int)Math.Round(pt.X))} · {(int)Math.Round(pt.Y)}%", showCrosshairs);
    }

    private void ShowTooltipAt(double px, double py, string text, bool showCrosshairs)
    {
        TooltipText.Text = text;
        NodeTooltip.Visibility = Visibility.Visible;
        NodeTooltip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

        double tw = NodeTooltip.ActualWidth > 0 ? NodeTooltip.ActualWidth : NodeTooltip.DesiredSize.Width;
        double th = NodeTooltip.ActualHeight > 0 ? NodeTooltip.ActualHeight : NodeTooltip.DesiredSize.Height;

        double left = Math.Clamp(px - tw / 2.0, 4, Math.Max(4, GraphCanvas.ActualWidth - tw - 4));
        double top = py < th + 20 ? py + 16 : py - th - 14;
        top = Math.Clamp(top, 4, Math.Max(4, GraphCanvas.ActualHeight - th - 4));

        Canvas.SetLeft(NodeTooltip, left);
        Canvas.SetTop(NodeTooltip, top);

        if (showCrosshairs)
        {
            CrosshairX.X1 = px;
            CrosshairX.X2 = px;
            CrosshairX.Y1 = py;
            CrosshairX.Y2 = SpeedToY(0);
            CrosshairX.Visibility = Visibility.Visible;

            CrosshairY.X1 = TempToX(MinTemp);
            CrosshairY.X2 = px;
            CrosshairY.Y1 = py;
            CrosshairY.Y2 = py;
            CrosshairY.Visibility = Visibility.Visible;
        }
    }

    internal void ShowPlotReadout(double tempC)
    {
        if (ActivePoints.Count == 0 ||
            GraphCanvas.ActualWidth <= PlotPad * 2 ||
            GraphCanvas.ActualHeight <= PlotPad * 2)
            return;

        var clamped = Math.Clamp(tempC, MinTemp, MaxTemp);
        var speed = FanCurveHelper.InterpolateSpeed(ActivePoints, (int)Math.Round(clamped));
        ShowTooltipAt(
            TempToX(clamped),
            SpeedToY(speed),
            $"{TemperatureDisplay.Short((int)Math.Round(clamped))} · {speed}%",
            showCrosshairs: true);
    }

    private void HideTooltipAndCrosshairs()
    {
        NodeTooltip.Visibility = Visibility.Hidden;
        CrosshairX.Visibility = Visibility.Collapsed;
        CrosshairY.Visibility = Visibility.Collapsed;
    }

    // --- Coordinate Math Helpers (PlotPad keeps edge handles clear of axis labels) ---

    private double UsableWidth => Math.Max(1.0, GraphCanvas.ActualWidth - PlotPad * 2.0);
    private double UsableHeight => Math.Max(1.0, GraphCanvas.ActualHeight - PlotPad * 2.0);

    private double TempToX(double temp) => PlotPad + ((temp - MinTemp) / (MaxTemp - MinTemp)) * UsableWidth;
    private double XToTemp(double x) => ((x - PlotPad) / UsableWidth) * (MaxTemp - MinTemp) + MinTemp;

    private double SpeedToY(double speed) => PlotPad + (1.0 - speed / 100.0) * UsableHeight;
    private double YToSpeed(double y) => (1.0 - (y - PlotPad) / UsableHeight) * 100.0;
}
