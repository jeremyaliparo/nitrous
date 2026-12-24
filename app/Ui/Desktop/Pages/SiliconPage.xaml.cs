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

    public SiliconPage()
    {
        InitializeComponent();

        // A new sample eases into the plot; the view model itself does no animation.
        DataContextChanged += OnDataContextChanged;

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
            CpuPowerCapResetButton), showWhenUnsupported: true);

        Scroller.VerticalScrollBarVisibility = SettingsProfile.Get("ShowScrollbars", 1) == 1
            ? ScrollBarVisibility.Auto
            : ScrollBarVisibility.Hidden;
    }

    private DashboardViewModel? Vm => DataContext as DashboardViewModel;

    internal void SetScrollbars(ScrollBarVisibility mode) => Scroller.VerticalScrollBarVisibility = mode;

    internal void RefreshCpuLimits(PowerProfile mode) => _cpuLimits.Refresh(mode);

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

    // --- GPU power chart ----------------------------------------------------------------------

    private void GpuPowerPlot_SizeChanged(object sender, SizeChangedEventArgs e) =>
        Vm?.SetGpuPowerChartSize(e.NewSize.Width, e.NewSize.Height);

    private DateTime _gpuSampleAt;

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is DashboardViewModel old) old.PropertyChanged -= OnViewModelPropertyChanged;
        if (e.NewValue is DashboardViewModel added) added.PropertyChanged += OnViewModelPropertyChanged;
    }

    /// <summary>
    /// Slides the power plot the one sample distance into place when a new sample lands. Only a new
    /// sample counts, and only while the window is being looked at: the page polls power only when
    /// it is open, and an unwatched window keeps its old idle cost.
    /// </summary>
    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (Vm is not { } vm) return;

        if (e.PropertyName == nameof(DashboardViewModel.CpuClockSamples))
        {
            SlideCpuClock(vm);
            return;
        }

        if (e.PropertyName != nameof(DashboardViewModel.GpuPowerSamples)) return;

        var samples = vm.GpuPowerSamples;
        if (samples.Count < 2) return;

        var last = samples[^1].At;
        var previous = _gpuSampleAt;
        _gpuSampleAt = last;
        if (previous == default) return;

        var interval = last - previous;
        if (interval <= TimeSpan.Zero || interval > TimeSpan.FromSeconds(6)) return;

        if (!IsVisible) return;
        if (Window.GetWindow(this) is not { } host || (!host.IsActive && !host.IsMouseOver)) return;

        var step = UiMotion.Step(GpuPowerPlot.ActualWidth, interval, vm.GpuChartSpanMinutes);
        UiMotion.SlideIn(GpuPowerScroll, step);
        UiMotion.SlideIn(GpuPowerAreaScroll, step);
    }

    private void GpuPowerPlot_MouseMove(object sender, MouseEventArgs e)
    {
        if (Vm is not { } vm) return;

        var samples = vm.GpuPowerSamples;
        if (samples.Count == 0)
        {
            ClearGpuPowerHover();
            return;
        }

        // The series is drawn under a slide, so the pointer is read in its authored space and the
        // readout placed where the line is now.
        var offset = GpuPowerScroll.X;
        var x = e.GetPosition(GpuPowerPlot).X - offset;

        var nearest = samples[0];
        var best = double.MaxValue;
        foreach (var sample in samples)
        {
            var distance = Math.Abs(sample.X - x);
            if (distance >= best) continue;
            best = distance;
            nearest = sample;
        }

        var column = Math.Round(nearest.X + offset) + 0.5;
        GpuPowerHoverLine.X1 = column;
        GpuPowerHoverLine.X2 = column;
        GpuPowerHoverLine.Visibility = Visibility.Visible;

        Canvas.SetLeft(GpuPowerHoverDot, nearest.X + offset - 3);
        Canvas.SetTop(GpuPowerHoverDot, nearest.Y - 3);
        GpuPowerHoverDot.Visibility = Visibility.Visible;

        var seconds = Math.Max(0, (int)Math.Round((DateTime.Now - nearest.At).TotalSeconds));
        var when = seconds < 60
            ? Loc.F("-{0} s", seconds)
            : Loc.F("-{0}:{1:00}", seconds / 60, seconds % 60);
        GpuPowerHoverText.Text = Loc.F("{0} \u00b7 {1:0.0} W", when, nearest.Watts);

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

    // --- processor clock chart ----------------------------------------------------------------

    private void CpuClockPlot_SizeChanged(object sender, SizeChangedEventArgs e) =>
        Vm?.SetCpuChartSize(e.NewSize.Width, e.NewSize.Height);

    private DateTime _cpuSampleAt;

    private void CpuClockPlot_MouseMove(object sender, MouseEventArgs e)
    {
        if (Vm is not { } vm) return;

        var samples = vm.CpuClockSamples;
        if (samples.Count == 0)
        {
            ClearCpuClockHover();
            return;
        }

        // The series is drawn under a slide, so the pointer is read in its authored space.
        var offset = CpuClockScroll.X;
        var x = e.GetPosition(CpuClockPlot).X - offset;

        var nearest = samples[0];
        var best = double.MaxValue;
        foreach (var sample in samples)
        {
            var distance = Math.Abs(sample.X - x);
            if (distance >= best) continue;
            best = distance;
            nearest = sample;
        }

        var column = Math.Round(nearest.X + offset) + 0.5;
        CpuClockHoverLine.X1 = column;
        CpuClockHoverLine.X2 = column;
        CpuClockHoverLine.Visibility = Visibility.Visible;

        Canvas.SetLeft(CpuClockHoverDot, nearest.X + offset - 3);
        Canvas.SetTop(CpuClockHoverDot, nearest.Y - 3);
        CpuClockHoverDot.Visibility = Visibility.Visible;

        var seconds = Math.Max(0, (int)Math.Round((DateTime.Now - nearest.At).TotalSeconds));
        var when = seconds < 60
            ? Loc.F("-{0} s", seconds)
            : Loc.F("-{0}:{1:00}", seconds / 60, seconds % 60);
        var text = Loc.F("{0} \u00b7 {1:0.00} GHz \u00b7 {2}%", when, nearest.Mhz / 1000.0, nearest.Usage);
        if (nearest.Watts > 0) text = Loc.F("{0} \u00b7 {1:0.0} W", text, nearest.Watts);
        if (nearest.Temp > 0) text += Loc.F(" \u00b7 {0}", TemperatureDisplay.Short(nearest.Temp));
        CpuClockHoverText.Text = text;

        CpuClockHoverChip.Visibility = Visibility.Visible;
        CpuClockHoverChip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = CpuClockHoverChip.DesiredSize;
        var width = CpuClockPlot.ActualWidth > 0 ? CpuClockPlot.ActualWidth : 620;
        var left = column < width / 2 ? width - size.Width - 2 : 2;

        Canvas.SetLeft(CpuClockHoverChip, Math.Max(0, left));
        Canvas.SetTop(CpuClockHoverChip, 0);
    }

    private void CpuClockPlot_MouseLeave(object sender, MouseEventArgs e) => ClearCpuClockHover();

    private void ClearCpuClockHover()
    {
        CpuClockHoverLine.Visibility = Visibility.Collapsed;
        CpuClockHoverChip.Visibility = Visibility.Collapsed;
        CpuClockHoverDot.Visibility = Visibility.Collapsed;
    }

    private void SlideCpuClock(DashboardViewModel vm)
    {
        var samples = vm.CpuClockSamples;
        if (samples.Count < 2) return;

        var last = samples[^1].At;
        var previous = _cpuSampleAt;
        _cpuSampleAt = last;
        if (previous == default) return;

        var interval = last - previous;
        if (interval <= TimeSpan.Zero || interval > TimeSpan.FromSeconds(6)) return;

        if (!IsVisible) return;
        if (Window.GetWindow(this) is not { } host || (!host.IsActive && !host.IsMouseOver)) return;

        var step = UiMotion.Step(CpuClockPlot.ActualWidth, interval, vm.CpuChartSpanMinutes);
        UiMotion.SlideIn(CpuClockScroll, step);
        UiMotion.SlideIn(CpuClockAreaScroll, step);
        UiMotion.SlideIn(CpuPowerScroll, step);
    }

    /// <summary>Fills the page's one-shot values: PawnIO state and the live chart size.</summary>
    internal void OnShown()
    {
        // The service key outlives an uninstall, so "installed" proves nothing; the badge reports
        // what the driver actually answers, and on an unsupported package it does not apply at all.
        PawnIoBadge.Visibility = PawnIo.HasSupportedCpu ? Visibility.Visible : Visibility.Collapsed;

        var pawnIo = PawnIo.Answers;
        PawnIoTag.Text = pawnIo ? Loc.T("PAWNIO READY") : Loc.T("PAWNIO OFF");
        PawnIoTag.Foreground = (Brush)FindResource(pawnIo ? "SuccessBrush" : "WarnBrush");

        if (PawnIo.HasAmdCpu)
        {
            DisciplineLimitRule.Text =
                Loc.T("PPT, EDC and TDC are strictly lower-only caps - Nitrous never raises a limit above what the firmware reports.");
        }

        if (Vm is { } vm)
        {
            vm.SetGpuPowerChartSize(GpuPowerPlot.ActualWidth, GpuPowerPlot.ActualHeight);
            vm.SetCpuChartSize(CpuClockPlot.ActualWidth, CpuClockPlot.ActualHeight);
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
    }
}
