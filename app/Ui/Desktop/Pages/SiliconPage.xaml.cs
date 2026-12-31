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
using Nitrous.Localization;
using Nitrous.Managers;
using Nitrous.Ui.Charts;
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
using UserControl = System.Windows.Controls.UserControl;

namespace Nitrous.Ui.Desktop.Pages;

/// <summary>The SILICON page: processor and graphics, split into one scrolling column each.</summary>
public sealed partial class SiliconPage : UserControl
{
    private readonly CpuPowerLimitsSection _cpuLimits;
    private DashboardViewModel? _hookedVm;
    private bool _wasAsleep;
    private int _gpuMuxRequestId;
    private int _gpuLimitsRequestId;

    public SiliconPage()
    {
        InitializeComponent();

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
            SustainedInput: CpuPowerCapInput,
            BurstInput: CpuPowerCapBurstInput,
            TdcInput: CpuPowerCapTdcInput,
            SustainedUnit: CpuPowerCapUnitText,
            BurstUnit: CpuPowerCapBurstUnitText,
            TdcUnit: CpuPowerCapTdcUnitText), showWhenUnsupported: true);

        Scroller.VerticalScrollBarVisibility = SettingsProfile.Get("ShowScrollbars", 1) == 1
            ? ScrollBarVisibility.Auto
            : ScrollBarVisibility.Hidden;

        DataContextChanged += (_, _) => HookVm();
    }

    /// <summary>Subscribes once per view model: wake/profile changes must refresh the staged limits.</summary>
    private void HookVm()
    {
        if (ReferenceEquals(_hookedVm, Vm)) return;
        if (_hookedVm is { } old)
        {
            old.GpuTuningApplied -= OnVmGpuTuningApplied;
            old.PropertyChanged -= OnVmPropertyChanged;
        }

        _hookedVm = Vm;
        _wasAsleep = _hookedVm?.GpuAsleep ?? false;
        if (_hookedVm is { } vm)
        {
            vm.GpuTuningApplied += OnVmGpuTuningApplied;
            vm.PropertyChanged += OnVmPropertyChanged;
        }
    }

    private void OnVmGpuTuningApplied()
    {
        if (Vm is { } vm) vm.UpdateGpuLimitSummary();
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (Vm is not { } vm) return;

        if (e.PropertyName == nameof(DashboardViewModel.GpuAsleep))
        {
            var woke = _wasAsleep && !vm.GpuAsleep;
            _wasAsleep = vm.GpuAsleep;
            if (!woke) return;
        }
        else if (e.PropertyName != nameof(DashboardViewModel.ActivePowerProfile))
        {
            return;
        }

        // Refresh offsets first so Apply never stages launch/profile-stale values; LoadGpuLimits
        // and RefreshGpuOffsets both skip NVAPI while asleep, so nothing here wakes the dGPU.
        vm.RefreshGpuOffsets();
        vm.RefreshSavedGpuTuningText();
        LoadGpuLimits();
        vm.UpdateGpuLimitSummary();
    }

    private DashboardViewModel? Vm => DataContext as DashboardViewModel;

    internal void SetScrollbars(ScrollBarVisibility mode) => Scroller.VerticalScrollBarVisibility = mode;

    internal void RefreshCpuLimits(PowerProfile mode) => _cpuLimits.Refresh(mode);

    /// <summary>Resume settle: bypass the section's cached key so limits are re-read.</summary>
    internal void RefreshCpuLimitsForce(PowerProfile mode) => _cpuLimits.Refresh(mode, force: true);

    /// <summary>The limits card is greyed or shown by the master toggle; re-read it when it moves.</summary>
    private void ManageCpuPower_Changed(object sender, RoutedEventArgs e)
    {
        if (Vm is null || _cpuLimits is null) return;
        _cpuLimits.Refresh(Vm.ActivePowerProfile, force: true);
    }

    /// <summary>
    /// Reads the BIOS MUX state and, only on a machine whose mask can list Automatic, asks whether
    /// Advanced Optimus is driving the display. Neither read writes anything; the apply path below
    /// is the same one the compact page uses.
    /// </summary>
    private void RefreshGpuMux()
    {
        var requestId = ++_gpuMuxRequestId;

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
                    if (requestId != _gpuMuxRequestId) return;
                    if (Vm is { } vm) vm.LoadGpuMux(state, dds);
                });
            }
            catch (InvalidOperationException)
            {
            }
        });
    }

    /// <summary>
    /// The offset boxes are editable; committing reformats them, so a typed value reads back with
    /// the same shape as the slider and an invalid entry cannot linger.
    /// </summary>
    private void GpuOffsetInput_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.TextBox box) return;

        box.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
        if (Vm is not { } vm) return;

        box.Text = box switch
        {
            _ when ReferenceEquals(box, GpuMemoryInput) => vm.GpuMemoryOffsetText,
            _ when ReferenceEquals(box, GpuClockInput) => vm.GpuClockLimitText,
            _ => vm.GpuCoreOffsetText,
        };
    }

    private void GpuOffsetInput_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        GpuOffsetInput_LostFocus(sender, e);
        if (sender is System.Windows.Controls.TextBox box) box.SelectAll();
        e.Handled = true;
    }

    private void CpuLimitInput_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.TextBox box) return;
        if (ReferenceEquals(box, CpuPowerCapBurstInput))
            _cpuLimits.CommitBurstInput(box.Text);
        else if (ReferenceEquals(box, CpuPowerCapTdcInput))
            _cpuLimits.CommitTdcInput(box.Text);
        else
            _cpuLimits.CommitSustainedInput(box.Text);
    }

    private void CpuLimitInput_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CpuLimitInput_LostFocus(sender, e);
        if (sender is System.Windows.Controls.TextBox box) box.SelectAll();
        e.Handled = true;
    }

    private async void GpuMuxApply_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || !vm.GpuMuxCanApply) return;

        var mode = vm.SelectedGpuMux;
        var answer = MessageBox.Show(
            Loc.F("Switch the GPU mode to {0}?\n\n{1}\n\nThis is stored in the firmware and only takes effect after a restart. Save your work before restarting.",
                Loc.T(GpuMux.Name(mode)), GpuMux.Describe(mode)),
            Loc.T("Nitrous - GPU mode"),
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);

        if (answer != MessageBoxResult.Yes) return;

        vm.GpuMuxBusy = true;
        try
        {
            var result = await GpuMux.ApplyAsync(mode);
            vm.ShowGpuMuxResult(result);
        }
        catch (Exception ex)
        {
            Logger.Warn("GPU MUX: apply failed.", ex);
        }
        finally
        {
            vm.GpuMuxBusy = false;
        }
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

    // --- GPU power chart ----------------------------------------------------------------------

    private double _gpuHoverX = double.NaN;

    private void GpuPowerPlot_SizeChanged(object sender, SizeChangedEventArgs e) =>
        Vm?.SetGpuPowerChartSize(e.NewSize.Width, e.NewSize.Height);

    private void GpuPowerPlot_MouseMove(object sender, MouseEventArgs e)
    {
        _gpuHoverX = e.GetPosition(GpuPowerPlot).X;
        GpuPowerSmoothPlot.IsHoverActive = true;
        RefreshGpuPowerHover(forceText: true);
    }

    private void RefreshGpuPowerHover(bool forceText)
    {
        if (Vm is null || double.IsNaN(_gpuHoverX) ||
            !GpuPowerSmoothPlot.TryEvaluateHover(_gpuHoverX, forceText, out var eval) ||
            !eval.Primary.HasValue)
        {
            GpuPowerHoverLine.Visibility = Visibility.Collapsed;
            GpuPowerHoverChip.Visibility = Visibility.Collapsed;
            GpuPowerHoverDot.Visibility = Visibility.Collapsed;
            return;
        }

        GpuPowerHoverLine.X1 = eval.ColumnX;
        GpuPowerHoverLine.X2 = eval.ColumnX;
        GpuPowerHoverLine.Visibility = Visibility.Visible;

        Canvas.SetLeft(GpuPowerHoverDot, eval.ColumnX - 3.5);
        Canvas.SetTop(GpuPowerHoverDot, eval.Primary.ScreenY - 3.0);
        GpuPowerHoverDot.Visibility = Visibility.Visible;

        if (!eval.RefreshText && GpuPowerHoverChip.Visibility == Visibility.Visible)
            return;

        var seconds = Math.Max(0, (int)Math.Round(eval.AgeSeconds));
        var when = seconds < 60
            ? Loc.F("-{0} s", seconds)
            : Loc.F("-{0}:{1:00}", seconds / 60, seconds % 60);
        GpuPowerHoverText.Text = Loc.F("{0} \u00b7 {1:0.0} W", when, eval.Primary.Value);

        GpuPowerHoverChip.Visibility = Visibility.Visible;
        GpuPowerHoverChip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = GpuPowerHoverChip.DesiredSize;
        var width = GpuPowerPlot.ActualWidth > 0 ? GpuPowerPlot.ActualWidth : 620;
        var left = eval.ColumnX < width / 2 ? width - size.Width - 2 : 2;

        Canvas.SetLeft(GpuPowerHoverChip, Math.Max(0, left));
        Canvas.SetTop(GpuPowerHoverChip, 0);
    }

    private void GpuPowerPlot_MouseLeave(object sender, MouseEventArgs e) => ClearGpuPowerHover();

    private void ClearGpuPowerHover()
    {
        _gpuHoverX = double.NaN;
        GpuPowerSmoothPlot.IsHoverActive = false;
        GpuPowerSmoothPlot.ResetHoverThrottle();
        GpuPowerHoverLine.Visibility = Visibility.Collapsed;
        GpuPowerHoverChip.Visibility = Visibility.Collapsed;
        GpuPowerHoverDot.Visibility = Visibility.Collapsed;
    }

    // --- processor clock chart ----------------------------------------------------------------

    private double _cpuHoverX = double.NaN;

    private void CpuClockPlot_SizeChanged(object sender, SizeChangedEventArgs e) =>
        Vm?.SetCpuChartSize(e.NewSize.Width, e.NewSize.Height);

    private void CpuClockPlot_MouseMove(object sender, MouseEventArgs e)
    {
        _cpuHoverX = e.GetPosition(CpuClockPlot).X;
        CpuClockSmoothPlot.IsHoverActive = true;
        RefreshCpuClockHover(forceText: true);
    }

    private void RefreshCpuClockHover(bool forceText)
    {
        if (Vm is not { } vm || double.IsNaN(_cpuHoverX) ||
            !CpuClockSmoothPlot.TryEvaluateHover(_cpuHoverX, forceText, out var eval))
        {
            CpuClockHoverLine.Visibility = Visibility.Collapsed;
            CpuClockHoverChip.Visibility = Visibility.Collapsed;
            CpuClockHoverDot.Visibility = Visibility.Collapsed;
            CpuPowerHoverDot.Visibility = Visibility.Collapsed;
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
        var when = seconds < 60
            ? Loc.F("-{0} s", seconds)
            : Loc.F("-{0}:{1:00}", seconds / 60, seconds % 60);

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
        CpuClockHoverChip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = CpuClockHoverChip.DesiredSize;
        var width = CpuClockPlot.ActualWidth > 0 ? CpuClockPlot.ActualWidth : 620;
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

    private void CpuClockPlot_MouseLeave(object sender, MouseEventArgs e) => ClearCpuClockHover();

    private void ClearCpuClockHover()
    {
        _cpuHoverX = double.NaN;
        CpuClockSmoothPlot.IsHoverActive = false;
        CpuClockSmoothPlot.ResetHoverThrottle();
        CpuClockHoverLine.Visibility = Visibility.Collapsed;
        CpuClockHoverChip.Visibility = Visibility.Collapsed;
        CpuClockHoverDot.Visibility = Visibility.Collapsed;
        CpuPowerHoverDot.Visibility = Visibility.Collapsed;
    }

    /// <summary>Fills the page's one-shot values: PawnIO state and the live chart size.</summary>
    internal void OnShown()
    {
        HookVm();
        // The service key outlives an uninstall, so "installed" proves nothing; the badge reports
        // what the driver actually answers, and on an unsupported package it does not apply at all.
        PawnIoBadge.Visibility = PawnIo.HasSupportedCpu ? Visibility.Visible : Visibility.Collapsed;

        var pawnIo = PawnIo.Answers;
        PawnIoTag.Text = pawnIo ? Loc.T("PAWNIO READY") : Loc.T("PAWNIO OFF");
        var pawnKey = pawnIo ? "SuccessBrush" : "WarnBrush";
        PawnIoTag.SetResourceReference(TextBlock.ForegroundProperty, pawnKey);
        PawnIoDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, pawnKey);
        PawnIoBadge.SetResourceReference(Border.BorderBrushProperty, pawnIo ? "SuccessSoftBorderBrush" : "WarnBannerBorderBrush");

        if (CpuVendor.Kind == CpuVendorKind.Amd && !string.IsNullOrEmpty(AmdSmuPowerLimit.ChipName))
        {
            CpuChipTag.Text = AmdSmuPowerLimit.ChipName;
            CpuChipBadge.Visibility = Visibility.Visible;
        }

        if (PawnIo.HasAmdCpu)
        {
            DisciplineLimitRule.Text =
                Loc.T("PPT, EDC and TDC are strictly lower-only caps - Nitrous never raises a limit above what the firmware reports.");
        }

        if (Vm is { } vm)
        {
            vm.SetGpuPowerChartSize(GpuPowerPlot.ActualWidth, GpuPowerPlot.ActualHeight);
            vm.SetCpuChartSize(CpuClockPlot.ActualWidth, CpuClockPlot.ActualHeight);
            vm.RefreshSavedGpuTuningText();
            _ = vm.RefreshBoostModesAsync();
        }

        LoadGpuLimits();
        RefreshGpuMux();

        _cpuLimits.Prepare(Vm?.ActivePowerProfile ?? PowerProfile.Performance);
        _cpuLimits.Refresh(Vm?.ActivePowerProfile ?? PowerProfile.Performance);
    }

    private void CpuPowerCapSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) =>
        _cpuLimits.OnSustainedChanged();

    private void CpuPowerCapBurstSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) =>
        _cpuLimits.OnBurstChanged();

    private void CpuPowerCapTdcSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) =>
        _cpuLimits.OnTdcChanged();

    private async void CpuPowerCapApply_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { ManageCpuPower: true }) return;
        await _cpuLimits.ApplyAsync();
    }

    private async void CpuPowerCapReset_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { ManageCpuPower: true }) return;
        await _cpuLimits.ResetAsync();
    }

    /// <summary>
    /// Reads the GPU's thermal and clock ranges so the tuning sliders describe a real interval.
    /// This is the same read the compact GPU page does on entry; it runs off the UI thread because
    /// every value comes from the driver.
    /// </summary>
    private void LoadGpuLimits()
    {
        if (Vm is not { } vm) return;

        var requestId = ++_gpuLimitsRequestId;

        // The saved values follow the tuning pointer, not the active power mode.
        var mode = NvidiaGpuManager.TuningProfile();

        if (GpuPowerState.IsAsleep)
        {
            ApplyGpuLimits(
                vm,
                null,
                GpuThermalTarget.SavedFor(mode),
                null,
                null,
                GpuClockLimit.SavedFor(mode));
            return;
        }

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
                Dispatcher.InvokeAsync(() =>
                {
                    if (requestId != _gpuLimitsRequestId) return;
                    ApplyGpuLimits(vm, thermal, savedThermal, maximumMhz, currentCapMhz, savedCap);
                });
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
        vm.RefreshSavedGpuTuningText();

        if (maximumMhz is { } ceiling && ceiling > GpuClockLimit.FloorMhz)
        {
            vm.GpuClockMinimum = GpuClockLimit.FloorMhz;
            vm.GpuClockMaximum = ceiling;

            // The maximum now includes the profile's offset, so "no cap" is the top of that range - and
            // clamping a saved cap to the stock ceiling would silently turn no-cap into a 3090 cap.
            vm.GpuClockCap = savedCap > 0 ? Math.Min(savedCap, vm.GpuClockMaximum) : vm.GpuClockMaximum;
        }
        else
        {
            vm.GpuClockMinimum = 0;
            vm.GpuClockMaximum = 0;
            vm.GpuClockCap = 0;
        }

        vm.UpdateGpuLimitSummary();
    }
}
