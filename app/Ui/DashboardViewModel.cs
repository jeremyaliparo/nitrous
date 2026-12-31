using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Nitrous.Diagnostics;
using Nitrous.Enums;
using Nitrous.Helpers;
using Nitrous.Localization;
using Nitrous.Managers;
using Nitrous.Mvvm;
using Nitrous.Ui.Charts;
using Nitrous.Ui.Theme;

using MessageBox = System.Windows.MessageBox;

namespace Nitrous.Ui;

public sealed class DashboardViewModel : ObservableObject, IDisposable
{
    private readonly ActionDebouncer _fanDebouncer = new();
    private readonly NvidiaGpuManager _gpuManager = new();
    private readonly CpuPowerSampler _cpuPowerSampler = new();
    private readonly CpuClock _cpuClock = new();
    private CancellationTokenSource? _pollingCts;
    private volatile bool _telemetryEnabled = true;
    private volatile bool _gpuTelemetryActive;
    private volatile bool _cpuTelemetryActive;
    private bool _gpuTempFromDriverLogged;
    private bool _telemetryErrorLogged;

    // CPU usage is the idle/total delta between two polls; the first poll only records a baseline.
    private ulong _cpuIdle;
    private ulong _cpuKernel;
    private ulong _cpuUser;
    private bool _haveCpuSample;

    // Temperature history: one timestamped sample per poll, kept for the largest window (15 min at
    // 2 s). The 2/5/15 minute views are slices of the same data, so switching never drops samples.
    private const int HistoryCapacity = TelemetryHistory.Capacity;
    private const double ChartWidth = 288;
    private const double ChartHeight = 50;

    // The thermal plot is authored at the size the card gives it, so the line stays 1 px however
    // wide the window is. Set by the page on layout; the defaults are the old compact size.
    private static double _thermalWidth = ChartWidth;
    private static double _thermalHeight = ChartHeight;

    // The GPU power plot is authored the same way, at whatever size its card gives it.
    private static double _gpuChartWidth = ChartWidth;
    private static double _gpuChartHeight = ChartHeight;

    /// <summary>Fan RPM that fills the airflow meter, the blueprint's scale. The RPM is shown too.</summary>
    private const double FanMeterFullRpm = 4400;

    /// <summary>A gap this long is the dashboard having been hidden, not a slow poll.</summary>
    private static readonly TimeSpan ChartGap = TimeSpan.FromSeconds(12);

    private readonly object _historyGate = new();
    private readonly List<HistorySample> _history = new(HistoryCapacity);
    private int _historyRefreshBusy;

    private int _chartSpanMinutes = 1;
    private bool _showCpuChart = true;
    private bool _showGpuChart = true;

    /// <summary>One visible sample in chart pixels; the hover readout uses it without rebuilding anything.</summary>
    public readonly record struct ChartSample(double X, double CpuY, double GpuY, DateTime At, int Cpu, int Gpu);

    private const ulong ThermalPlotContentKey = 1UL;
    private const ulong GpuPowerPlotContentKey = 2UL;
    private const ulong CpuClockPlotContentKey = 3UL;

    private ChartPlotSnapshot? _thermalPlotData;
    public ChartPlotSnapshot? ThermalPlotData
    {
        get => _thermalPlotData;
        set => SetProperty(ref _thermalPlotData, value);
    }

    private ChartPlotSnapshot? _gpuPowerPlotData;
    public ChartPlotSnapshot? GpuPowerPlotData
    {
        get => _gpuPowerPlotData;
        set => SetProperty(ref _gpuPowerPlotData, value);
    }

    private ChartPlotSnapshot? _cpuClockPlotData;
    public ChartPlotSnapshot? CpuClockPlotData
    {
        get => _cpuClockPlotData;
        set => SetProperty(ref _cpuClockPlotData, value);
    }

    private Geometry _cpuHistoryGeometry = Geometry.Empty;
    public Geometry CpuHistoryGeometry
    {
        get => _cpuHistoryGeometry;
        set => SetProperty(ref _cpuHistoryGeometry, value);
    }

    private Geometry _gpuHistoryGeometry = Geometry.Empty;
    public Geometry GpuHistoryGeometry
    {
        get => _gpuHistoryGeometry;
        set => SetProperty(ref _gpuHistoryGeometry, value);
    }

    private IReadOnlyList<ChartSample> _chartSamples = Array.Empty<ChartSample>();
    public IReadOnlyList<ChartSample> ChartSamples
    {
        get => _chartSamples;
        set => SetProperty(ref _chartSamples, value);
    }

    private string _chartAxisTop = "";
    public string ChartAxisTop
    {
        get => _chartAxisTop;
        set => SetProperty(ref _chartAxisTop, value);
    }

    private string _chartAxisMid = "";
    public string ChartAxisMid
    {
        get => _chartAxisMid;
        set => SetProperty(ref _chartAxisMid, value);
    }

    private string _chartAxisBottom = "";
    public string ChartAxisBottom
    {
        get => _chartAxisBottom;
        set => SetProperty(ref _chartAxisBottom, value);
    }

    private string _chartTimeLeft = Loc.T("-1m");
    public string ChartTimeLeft
    {
        get => _chartTimeLeft;
        set => SetProperty(ref _chartTimeLeft, value);
    }

    private string _chartTimeMid = Loc.F("-{0} s", 30);
    public string ChartTimeMid
    {
        get => _chartTimeMid;
        set => SetProperty(ref _chartTimeMid, value);
    }

    private string _cpuHistoryStatsText = "";
    public string CpuHistoryStatsText
    {
        get => _cpuHistoryStatsText;
        set => SetProperty(ref _cpuHistoryStatsText, value);
    }

    private string _gpuHistoryStatsText = "";
    public string GpuHistoryStatsText
    {
        get => _gpuHistoryStatsText;
        set => SetProperty(ref _gpuHistoryStatsText, value);
    }

    private string _auxHistoryStatsText = "";
    public string AuxHistoryStatsText
    {
        get => _auxHistoryStatsText;
        set => SetProperty(ref _auxHistoryStatsText, value);
    }

    /// <summary>1, 5 or 15 minutes, remembered across sessions; anything else falls back to 1.</summary>
    public int ChartSpanMinutes
    {
        get => _chartSpanMinutes;
        set
        {
            if (value is not (1 or 5 or 15)) return;
            if (!SetProperty(ref _chartSpanMinutes, value)) return;
            SettingsManager.Save("ChartSpanMinutes", value);
            OnPropertyChanged(nameof(ChartSpan1));
            OnPropertyChanged(nameof(ChartSpan5));
            OnPropertyChanged(nameof(ChartSpan15));
            UpdateHistoryChart();
        }
    }

    public bool ChartSpan1
    {
        get => _chartSpanMinutes == 1;
        set { if (value) ChartSpanMinutes = 1; }
    }

    public bool ChartSpan5
    {
        get => _chartSpanMinutes == 5;
        set { if (value) ChartSpanMinutes = 5; }
    }

    public bool ChartSpan15
    {
        get => _chartSpanMinutes == 15;
        set { if (value) ChartSpanMinutes = 15; }
    }

    public bool ShowCpuChart
    {
        get => _showCpuChart;
        set
        {
            if (!SetProperty(ref _showCpuChart, value)) return;
            OnPropertyChanged(nameof(CpuLegendOpacity));
            UpdateHistoryChart();
        }
    }

    public bool ShowGpuChart
    {
        get => _showGpuChart;
        set
        {
            if (!SetProperty(ref _showGpuChart, value)) return;
            OnPropertyChanged(nameof(GpuLegendOpacity));
            UpdateHistoryChart();
        }
    }

    public double CpuLegendOpacity => _showCpuChart ? 1 : 0.35;
    public double GpuLegendOpacity => _showGpuChart ? 1 : 0.35;

    public RelayCommand ToggleCpuChartCommand { get; private set; } = null!;
    public RelayCommand ToggleGpuChartCommand { get; private set; } = null!;

    // GPU page: power-draw history and the meters. Power is recorded only while the GPU page is open,
    // because that is the only time NVML is polled; a closed page is a gap, not a zero.
    private int _gpuChartSpanMinutes = 1;

    /// <summary>One visible sample in the power plot; the hover readout binary-searches it.</summary>
    public readonly record struct GpuPowerPoint(double X, double Y, DateTime At, double Watts);

    private Geometry _gpuPowerLineGeometry = Geometry.Empty;
    public Geometry GpuPowerLineGeometry
    {
        get => _gpuPowerLineGeometry;
        set => SetProperty(ref _gpuPowerLineGeometry, value);
    }

    private Geometry _gpuPowerAreaGeometry = Geometry.Empty;
    public Geometry GpuPowerAreaGeometry
    {
        get => _gpuPowerAreaGeometry;
        set => SetProperty(ref _gpuPowerAreaGeometry, value);
    }

    private IReadOnlyList<GpuPowerPoint> _gpuPowerSamples = Array.Empty<GpuPowerPoint>();
    public IReadOnlyList<GpuPowerPoint> GpuPowerSamples
    {
        get => _gpuPowerSamples;
        set => SetProperty(ref _gpuPowerSamples, value);
    }

    private double _gpuPowerLimitY = ChartHeight;
    public double GpuPowerLimitY
    {
        get => _gpuPowerLimitY;
        set => SetProperty(ref _gpuPowerLimitY, value);
    }

    private bool _hasGpuPowerLimit;
    public bool HasGpuPowerLimit
    {
        get => _hasGpuPowerLimit;
        set => SetProperty(ref _hasGpuPowerLimit, value);
    }

    private string _gpuChartTimeLeft = Loc.T("-1m");
    public string GpuChartTimeLeft
    {
        get => _gpuChartTimeLeft;
        set => SetProperty(ref _gpuChartTimeLeft, value);
    }

    private string _gpuChartTimeMid = Loc.F("-{0} s", 30);
    public string GpuChartTimeMid
    {
        get => _gpuChartTimeMid;
        set => SetProperty(ref _gpuChartTimeMid, value);
    }

    // Processor page: the effective clock Windows reports, recorded only while the SILICON page is
    // open with Deep CPU telemetry on. A closed page is a gap, not a zero.
    private int _cpuChartSpanMinutes = 1;

    /// <summary>One visible clock sample; the hover readout finds it without rebuilding anything.</summary>
    public readonly record struct CpuClockPoint(double X, double Y, DateTime At, int Mhz, int Usage, int Temp, double Watts);

    private Geometry _cpuClockLineGeometry = Geometry.Empty;
    public Geometry CpuClockLineGeometry
    {
        get => _cpuClockLineGeometry;
        set => SetProperty(ref _cpuClockLineGeometry, value);
    }

    private Geometry _cpuPowerLineGeometry = Geometry.Empty;
    public Geometry CpuPowerLineGeometry
    {
        get => _cpuPowerLineGeometry;
        set => SetProperty(ref _cpuPowerLineGeometry, value);
    }

    private Geometry _cpuClockAreaGeometry = Geometry.Empty;
    public Geometry CpuClockAreaGeometry
    {
        get => _cpuClockAreaGeometry;
        set => SetProperty(ref _cpuClockAreaGeometry, value);
    }

    private IReadOnlyList<CpuClockPoint> _cpuClockSamples = Array.Empty<CpuClockPoint>();
    public IReadOnlyList<CpuClockPoint> CpuClockSamples
    {
        get => _cpuClockSamples;
        set => SetProperty(ref _cpuClockSamples, value);
    }

    private string _cpuClockText = Loc.T("-- GHz");
    public string CpuClockText
    {
        get => _cpuClockText;
        set => SetProperty(ref _cpuClockText, value);
    }

    private string _cpuPowerText = Loc.T("-- W");
    public string CpuPowerText { get => _cpuPowerText; set => SetProperty(ref _cpuPowerText, value); }

    private string _cpuClockNotice = "";
    public string CpuClockNotice => _cpuClockNotice;
    public bool HasCpuClockNotice => _cpuClockNotice.Length > 0;

    private string _cpuChartTimeLeft = Loc.T("-1m");
    public string CpuChartTimeLeft
    {
        get => _cpuChartTimeLeft;
        set => SetProperty(ref _cpuChartTimeLeft, value);
    }

    private string _cpuChartTimeMid = Loc.F("-{0} s", 30);
    public string CpuChartTimeMid
    {
        get => _cpuChartTimeMid;
        set => SetProperty(ref _cpuChartTimeMid, value);
    }

    private double _cpuChartWidth = ChartWidth;
    private double _cpuChartHeight = ChartHeight;

    private string _gpuPowerValueText = Loc.T("-- W");
    public string GpuPowerValueText
    {
        get => _gpuPowerValueText;
        set
        {
            if (!SetProperty(ref _gpuPowerValueText, value)) return;
            OnPropertyChanged(nameof(GpuPowerLabelText));
        }
    }
    public string GpuPowerLabelText => Loc.F("power {0}", GpuPowerValueText);

    private string _gpuPowerLimitText = "";
    public string GpuPowerLimitText
    {
        get => _gpuPowerLimitText;
        set => SetProperty(ref _gpuPowerLimitText, value);
    }

    private string _gpuPowerFooterText = "";
    public string GpuPowerFooterText
    {
        get => _gpuPowerFooterText;
        set => SetProperty(ref _gpuPowerFooterText, value);
    }

    private bool _gpuChargerLimited;
    /// <summary>True while the GPU footer is explaining a weak charger; drives the warning box.</summary>
    public bool GpuChargerLimited
    {
        get => _gpuChargerLimited;
        private set => SetProperty(ref _gpuChargerLimited, value);
    }

    private string _gpuVramShortText = "--";
    public string GpuVramShortText
    {
        get => _gpuVramShortText;
        set => SetProperty(ref _gpuVramShortText, value);
    }

    private string _gpuTempMeterText = "--";
    public string GpuTempMeterText
    {
        get => _gpuTempMeterText;
        set => SetProperty(ref _gpuTempMeterText, value);
    }

    private double _gpuLoadPercent;
    public double GpuLoadPercent
    {
        get => _gpuLoadPercent;
        set => SetProperty(ref _gpuLoadPercent, value);
    }

    private double _gpuVramPercent;
    public double GpuVramPercent
    {
        get => _gpuVramPercent;
        set => SetProperty(ref _gpuVramPercent, value);
    }

    private double _gpuTempPercent;
    public double GpuTempPercent
    {
        get => _gpuTempPercent;
        set => SetProperty(ref _gpuTempPercent, value);
    }

    private bool _gpuAsleep;
    public bool GpuAsleep
    {
        get => _gpuAsleep;
        set
        {
            if (!SetProperty(ref _gpuAsleep, value)) return;
            OnPropertyChanged(nameof(GpuAwake));

            // A sleeping dGPU refuses every NVAPI write, so the tuning controls go read-only with it.
            OnPropertyChanged(nameof(GpuOffsetsEditable));
            OnPropertyChanged(nameof(GpuThermalEditable));
            OnPropertyChanged(nameof(GpuClockEditable));

            // Nothing can be read from it either: show what is saved for the active profile instead
            // of leaving the last live values or zeros.
            if (value && ManageGpuClocks) ShowSavedGpuOffsetsWhileAsleep();
            else RefreshSavedGpuTuningText();
            OnPropertyChanged(nameof(GpuAsleepSavedNoticeText));
        }
    }

    public bool GpuAwake => !_gpuAsleep;

    /// <summary>
    /// When the last poll completed. Read by the status bar's sample-age readout; not a bound
    /// property because the age ticks between polls.
    /// </summary>
    public DateTime LastSampleAt { get; private set; }

    // --- dashboard gauges, sparks and airflow ------------------------------------------------
    // Values the DASH page derives from the poll: the arc is the temperature itself (0-100 on the
    // design's scale), the meters are RPM against the blueprint's 4,400 scale, and the sparks are
    // the last 42 published samples with a one-degree margin so the line is not flat against the
    // top or bottom of its box.

    private double _cpuArcPercent;
    public double CpuArcPercent
    {
        get => _cpuArcPercent;
        set => SetProperty(ref _cpuArcPercent, value);
    }

    /// <summary>The gauge's number without its unit, so the page can size the two separately.</summary>
    private string _cpuTempValueText = "--";
    public string CpuTempValueText
    {
        get => _cpuTempValueText;
        set => SetProperty(ref _cpuTempValueText, value);
    }

    private string _gpuTempValueText = "--";
    public string GpuTempValueText
    {
        get => _gpuTempValueText;
        set => SetProperty(ref _gpuTempValueText, value);
    }

    private string _temperatureUnitText = TemperatureDisplay.Unit;
    public string TemperatureUnitText
    {
        get => _temperatureUnitText;
        set
        {
            if (!SetProperty(ref _temperatureUnitText, value)) return;
            OnPropertyChanged(nameof(CpuTempWarnText));
        }
    }

    /// <summary>The SILICON vitals strip's warn threshold, in the user's unit (85 °C / 185 °F).</summary>
    public string CpuTempWarnText => TemperatureDisplay.Short(85);

    private double _gpuArcPercent;
    public double GpuArcPercent
    {
        get => _gpuArcPercent;
        set => SetProperty(ref _gpuArcPercent, value);
    }

    private double _cpuFanPercent;
    public double CpuFanPercent
    {
        get => _cpuFanPercent;
        set => SetProperty(ref _cpuFanPercent, value);
    }

    private double _gpuFanPercent;
    public double GpuFanPercent
    {
        get => _gpuFanPercent;
        set => SetProperty(ref _gpuFanPercent, value);
    }

    private IList<double> _cpuSpark = Array.Empty<double>();
    public IList<double> CpuSpark
    {
        get => _cpuSpark;
        set => SetProperty(ref _cpuSpark, value);
    }

    private IList<double> _gpuSpark = Array.Empty<double>();
    public IList<double> GpuSpark
    {
        get => _gpuSpark;
        set => SetProperty(ref _gpuSpark, value);
    }

    private double _cpuSparkMin;
    public double CpuSparkMin
    {
        get => _cpuSparkMin;
        set => SetProperty(ref _cpuSparkMin, value);
    }

    private double _cpuSparkMax = 100;
    public double CpuSparkMax
    {
        get => _cpuSparkMax;
        set => SetProperty(ref _cpuSparkMax, value);
    }

    private double _gpuSparkMin;
    public double GpuSparkMin
    {
        get => _gpuSparkMin;
        set => SetProperty(ref _gpuSparkMin, value);
    }

    private double _gpuSparkMax = 100;
    public double GpuSparkMax
    {
        get => _gpuSparkMax;
        set => SetProperty(ref _gpuSparkMax, value);
    }

    /// <summary>
    /// Authors the thermal plot at the size the card gives it. Called from the page's SizeChanged,
    /// so the geometry is redrawn at 1:1 and the hover readout's pixel maths stays honest.
    /// </summary>
    public void SetThermalChartSize(double width, double height)
    {
        width = Math.Max(1, Math.Round(width));
        height = Math.Max(1, Math.Round(height));

        if (Math.Abs(width - _thermalWidth) < 0.5 && Math.Abs(height - _thermalHeight) < 0.5)
            return;

        _thermalWidth = width;
        _thermalHeight = height;
        UpdateHistoryChart();
    }

    /// <summary>
    /// Authors the GPU power plot at the size its card gives it, so the area fill and the dashed
    /// limit line land on the right pixels in the SILICON layout.
    /// </summary>
    public void SetGpuPowerChartSize(double width, double height)
    {
        width = Math.Max(1, Math.Round(width));
        height = Math.Max(1, Math.Round(height));

        if (Math.Abs(width - _gpuChartWidth) < 0.5 && Math.Abs(height - _gpuChartHeight) < 0.5)
            return;

        _gpuChartWidth = width;
        _gpuChartHeight = height;

        if (_gpuTelemetryActive) UpdateGpuPowerChart(DateTime.Now);
    }

    /// <summary>Authors the Processor clock plot at the size its card gives it.</summary>
    public void SetCpuChartSize(double width, double height)
    {
        width = Math.Max(1, Math.Round(width));
        height = Math.Max(1, Math.Round(height));

        if (Math.Abs(width - _cpuChartWidth) < 0.5 && Math.Abs(height - _cpuChartHeight) < 0.5)
            return;

        _cpuChartWidth = width;
        _cpuChartHeight = height;
        UpdateCpuClockChart(DateTime.Now);
    }

    private static double FanPercent(int rpm) =>
        rpm <= 0 ? 0 : Math.Clamp(rpm / FanMeterFullRpm * 100, 0, 100);

    private void UpdateSparks(List<HistorySample> visible)
    {
        var start = Math.Max(0, visible.Count - 42);

        var cpu = new List<double>(visible.Count - start);
        var gpu = new List<double>(visible.Count - start);

        for (var index = start; index < visible.Count; index++)
        {
            if (visible[index].Cpu > 0) cpu.Add(visible[index].Cpu);
            if (visible[index].Gpu > 0) gpu.Add(visible[index].Gpu);
        }

        CpuSpark = cpu;
        CpuSparkMin = cpu.Count == 0 ? 0 : cpu.Min() - 1;
        CpuSparkMax = cpu.Count == 0 ? 100 : cpu.Max() + 1;

        GpuSpark = gpu;
        GpuSparkMin = gpu.Count == 0 ? 0 : gpu.Min() - 1;
        GpuSparkMax = gpu.Count == 0 ? 100 : gpu.Max() + 1;
    }

    private string _gpuStateText = Loc.T("Asleep");
    public string GpuStateText
    {
        get => _gpuStateText;
        set => SetProperty(ref _gpuStateText, value);
    }

    /// <summary>The driver's current thermal target as last read on the GPU page; 0 when unknown.</summary>
    private int _gpuThermalTargetNow;
    public int GpuThermalTargetNow
    {
        get => _gpuThermalTargetNow;
        set
        {
            if (!SetProperty(ref _gpuThermalTargetNow, value)) return;
            OnPropertyChanged(nameof(GpuThermalTargetLabelText));
            OnPropertyChanged(nameof(GpuThermalTargetDisplayText));
        }
    }
    public string GpuThermalTargetLabelText => Loc.F("TARGET {0} °C", GpuThermalTargetNow);
    public string GpuThermalTargetDisplayText =>
        GpuThermalTargetNow > 0 ? TemperatureDisplay.Short(GpuThermalTargetNow) : Loc.T("Not set");

    private string _savedGpuCoreText = "+0 MHz";
    public string SavedGpuCoreText
    {
        get => _savedGpuCoreText;
        private set => SetProperty(ref _savedGpuCoreText, value);
    }

    private string _savedGpuMemoryText = "+0 MHz";
    public string SavedGpuMemoryText
    {
        get => _savedGpuMemoryText;
        private set => SetProperty(ref _savedGpuMemoryText, value);
    }

    private string _savedGpuThermalText = Loc.T("Not set");
    public string SavedGpuThermalText
    {
        get => _savedGpuThermalText;
        private set => SetProperty(ref _savedGpuThermalText, value);
    }

    private string _savedGpuClockCapText = Loc.T("No cap");
    public string SavedGpuClockCapText
    {
        get => _savedGpuClockCapText;
        private set => SetProperty(ref _savedGpuClockCapText, value);
    }

    /// <summary>Updates the read-only saved GPU tuning summary strictly from persisted settings (never wakes dGPU).</summary>
    public void RefreshSavedGpuTuningText()
    {
        var profile = NvidiaGpuManager.TuningProfile();
        var core = SettingsManager.Get($"GpuCore_{profile}", 0);
        var mem = SettingsManager.Get($"GpuMemory_{profile}", 0);
        // ClampOffsets follows AllowNegativeGpuOffsets, so a stored negative stops being
        // shown (and read as applying) once that opt-in is off.
        core = NvidiaGpuManager.ClampOffsets(core, mem, out mem);
        var thermal = GpuThermalTarget.SavedFor(profile);
        var cap = GpuClockLimit.SavedFor(profile);

        SavedGpuCoreText = $"{NvidiaGpuManager.FormatOffset(core)} MHz";
        SavedGpuMemoryText = $"{NvidiaGpuManager.FormatOffset(mem)} MHz";
        SavedGpuThermalText = thermal > 0 ? TemperatureDisplay.Short(thermal) : Loc.T("Not set");
        SavedGpuClockCapText = cap > 0 ? Loc.F("{0} MHz", cap) : Loc.T("No cap");
    }

    /// <summary>Asleep notice: saved values only apply when Nitrous manages GPU clocks; otherwise say so.</summary>
    public string GpuAsleepSavedNoticeText => ManageGpuClocks
        ? Loc.T("The GPU is asleep (D3). Tuning is read-only until it wakes; these saved values apply then.")
        : Loc.T("GPU clock management is off. Nitrous will not write GPU clocks. Current offsets are left as they are.");

    /// <summary>The driver's current core-clock cap as last read on the GPU page; 0 when none.</summary>
    private int _gpuClockCapNow;
    public int GpuClockCapNow
    {
        get => _gpuClockCapNow;
        set => SetProperty(ref _gpuClockCapNow, value);
    }

    private string _gpuLimitSummaryText = "";
    public string GpuLimitSummaryText
    {
        get => _gpuLimitSummaryText;
        set => SetProperty(ref _gpuLimitSummaryText, value);
    }

    /// <summary>
    /// The applied limits, shown beside the live telemetry so the meters and the tuning card agree.
    /// Uses the values read from the driver, not the staged sliders: a chosen-but-unapplied limit
    /// must not appear as active.
    /// </summary>
    public void UpdateGpuLimitSummary()
    {
        var parts = new List<string>(2);

        var thermal = GpuThermalTargetNow > 0 ? GpuThermalTargetNow : GpuThermalMaximum;
        if (thermal > 0) parts.Add(Loc.F("Thermal target {0}", TemperatureDisplay.Short(thermal)));

        if (GpuClockMaximum > 0)
            parts.Add(GpuClockCapNow > 0 && GpuClockCapNow < GpuClockMaximum
                ? Loc.F("Clock cap {0} MHz", GpuClockCapNow)
                : Loc.T("No clock cap"));

        GpuLimitSummaryText = string.Join(" \u00b7 ", parts);
    }

    /// <summary>1, 5 or 15 minutes for the power plot, remembered; anything else falls back to 1.</summary>
    public int GpuChartSpanMinutes
    {
        get => _gpuChartSpanMinutes;
        set
        {
            if (value is not (1 or 5 or 15)) return;
            if (!SetProperty(ref _gpuChartSpanMinutes, value)) return;
            SettingsManager.Save("GpuChartSpanMinutes", value);
            OnPropertyChanged(nameof(GpuChartSpan1));
            OnPropertyChanged(nameof(GpuChartSpan5));
            OnPropertyChanged(nameof(GpuChartSpan15));
            UpdateHistoryChart();
        }
    }

    public bool GpuChartSpan1
    {
        get => _gpuChartSpanMinutes == 1;
        set { if (value) GpuChartSpanMinutes = 1; }
    }

    public bool GpuChartSpan5
    {
        get => _gpuChartSpanMinutes == 5;
        set { if (value) GpuChartSpanMinutes = 5; }
    }

    public bool GpuChartSpan15
    {
        get => _gpuChartSpanMinutes == 15;
        set { if (value) GpuChartSpanMinutes = 15; }
    }

    /// <summary>The Processor clock plot's own window, remembered across sessions like the GPU's.</summary>
    public int CpuChartSpanMinutes
    {
        get => _cpuChartSpanMinutes;
        set
        {
            if (value is not (1 or 5 or 15)) return;
            if (!SetProperty(ref _cpuChartSpanMinutes, value)) return;
            SettingsManager.Save("CpuChartSpanMinutes", value);
            OnPropertyChanged(nameof(CpuChartSpan1));
            OnPropertyChanged(nameof(CpuChartSpan5));
            OnPropertyChanged(nameof(CpuChartSpan15));
            if (DeepCpuTelemetry) UpdateCpuClockChart(ChartPlotSnapshot.NowHighRes());
        }
    }

    public bool CpuChartSpan1
    {
        get => _cpuChartSpanMinutes == 1;
        set { if (value) CpuChartSpanMinutes = 1; }
    }

    public bool CpuChartSpan5
    {
        get => _cpuChartSpanMinutes == 5;
        set { if (value) CpuChartSpanMinutes = 5; }
    }

    public bool CpuChartSpan15
    {
        get => _cpuChartSpanMinutes == 15;
        set { if (value) CpuChartSpanMinutes = 15; }
    }

    // GPU MUX (BIOS). Offered only where the firmware has the switch and NVIDIA DDS is not the
    // control: Advanced Optimus machines switch the display live in the NVIDIA app.
    private bool _gpuMuxAvailable;
    public bool GpuMuxAvailable
    {
        get => _gpuMuxAvailable;
        set
        {
            if (!SetProperty(ref _gpuMuxAvailable, value)) return;
            OnPropertyChanged(nameof(GpuMuxCanApply));
        }
    }

    private bool _gpuDdsNoticeVisible;
    public bool GpuDdsNoticeVisible
    {
        get => _gpuDdsNoticeVisible;
        set => SetProperty(ref _gpuDdsNoticeVisible, value);
    }

    private bool _gpuMuxAutomaticAvailable;
    public bool GpuMuxAutomaticAvailable
    {
        get => _gpuMuxAutomaticAvailable;
        set => SetProperty(ref _gpuMuxAutomaticAvailable, value);
    }

    private GpuMuxMode _gpuMuxSelected = GpuMuxMode.Hybrid;
    private bool _gpuMuxLoading;

    public bool GpuMuxHybrid
    {
        get => _gpuMuxSelected == GpuMuxMode.Hybrid;
        set { if (value) StageGpuMux(GpuMuxMode.Hybrid); }
    }

    public bool GpuMuxDiscrete
    {
        get => _gpuMuxSelected == GpuMuxMode.Discrete;
        set { if (value) StageGpuMux(GpuMuxMode.Discrete); }
    }

    public bool GpuMuxAutomatic
    {
        get => _gpuMuxSelected == GpuMuxMode.Automatic;
        set { if (value) StageGpuMux(GpuMuxMode.Automatic); }
    }

    public GpuMuxMode SelectedGpuMux => _gpuMuxSelected;

    private string _gpuMuxCurrentText = "";
    public string GpuMuxCurrentText
    {
        get => _gpuMuxCurrentText;
        set => SetProperty(ref _gpuMuxCurrentText, value);
    }

    private string _gpuMuxHintText = "";
    public string GpuMuxHintText
    {
        get => _gpuMuxHintText;
        set => SetProperty(ref _gpuMuxHintText, value);
    }

    private string _gpuMuxStatusText = "";
    public string GpuMuxStatusText
    {
        get => _gpuMuxStatusText;
        set => SetProperty(ref _gpuMuxStatusText, value);
    }

    private bool _gpuMuxRestartPending;
    public bool GpuMuxRestartPending
    {
        get => _gpuMuxRestartPending;
        set => SetProperty(ref _gpuMuxRestartPending, value);
    }

    private bool _gpuMuxBusy;
    public bool GpuMuxBusy
    {
        get => _gpuMuxBusy;
        set
        {
            if (!SetProperty(ref _gpuMuxBusy, value)) return;
            OnPropertyChanged(nameof(GpuMuxCanApply));
        }
    }

    public bool GpuMuxCanApply => GpuMuxAvailable && !_gpuMuxBusy;

    public void LoadGpuMux(GpuMuxState? state, bool? ddsSupported)
    {
        _gpuMuxLoading = true;
        try
        {
            var capable = state is { Supported: true };
            var advancedOptimus = GpuMux.AdvancedOptimusControls(state, ddsSupported);
            GpuMuxAvailable = capable && !advancedOptimus;
            GpuDdsNoticeVisible = advancedOptimus;
            GpuMuxAutomaticAvailable = capable && state!.Value.Automatic;
            GpuMuxRestartPending = false;
            GpuMuxBusy = false;
            GpuMuxStatusText = "";

            if (GpuMuxAvailable)
            {
                _gpuMuxSelected = state!.Value.Current;
                GpuMuxCurrentText = Loc.F("Stored: {0}", GpuMux.Name(_gpuMuxSelected));
                GpuMuxHintText = GpuMux.Describe(_gpuMuxSelected);
            }
            else
            {
                GpuMuxCurrentText = "";
                GpuMuxHintText = "";
            }
        }
        finally
        {
            _gpuMuxLoading = false;
        }

        RaiseGpuMuxSelection();
    }

    private void StageGpuMux(GpuMuxMode mode)
    {
        if (_gpuMuxLoading) return;
        if (mode == GpuMuxMode.Automatic && !GpuMuxAutomaticAvailable) return;

        _gpuMuxSelected = mode;
        GpuMuxHintText = GpuMux.Describe(mode);
        GpuMuxStatusText = "";
        RaiseGpuMuxSelection();
    }

    private void RaiseGpuMuxSelection()
    {
        OnPropertyChanged(nameof(GpuMuxHybrid));
        OnPropertyChanged(nameof(GpuMuxDiscrete));
        OnPropertyChanged(nameof(GpuMuxAutomatic));
    }

    public void ShowGpuMuxResult(GpuMuxResult result)
    {
        GpuMuxBusy = false;
        GpuMuxStatusText = result.Message;
        GpuMuxRestartPending = result.Ok && result.Stored is not null;

        if (result.Ok && result.Stored is { } stored)
        {
            GpuMuxCurrentText = Loc.F("Stored: {0}", GpuMux.Name(stored));
            GpuMuxHintText = GpuMux.Describe(stored);
        }
    }

    private int _deepTelemetryFailures;
    private bool _isApplyingClocks;
    private int _applyFlashSeq;
    private int _fanSwitchSeq;
    private readonly SemaphoreSlim _fanModeGate = new(1, 1);
    private int _chargeLimitSeq;
    private readonly SemaphoreSlim _chargeLimitGate = new(1, 1);
    private int _manageCpuPowerSeq;
    private readonly SemaphoreSlim _manageCpuPowerGate = new(1, 1);
    private bool _disposed;

    private bool _loadingBoostModes;
    private static string BoostOffWarning => Loc.T("Boost is off: the CPU stays at base clock; games may lose FPS.");
    private bool _boostRestoreInProgress;
    private IReadOnlyList<CpuPowerManager.BoostModeOption> _boostModes =
        Array.Empty<CpuPowerManager.BoostModeOption>();
    private CpuPowerManager.BoostModeOption? _boostMode;
    private bool _isBoostSupported;
    private string _boostStatusText = Loc.T("Reading supported Windows boost modes...");

    private bool _acerServiceRefreshInProgress;
    private bool _acerServiceOperationInProgress;
    private string _acerServicesStatusText = Loc.T("Scanning Acer services...");
    private string _acerServicesDetailText = "";
    private bool _canDisableAcerServices;
    private bool _canRestoreAcerServices;

    private string _powerPillWattsText = "";
    public string PowerPillWattsText
    {
        get => _powerPillWattsText;
        set => SetProperty(ref _powerPillWattsText, value);
    }

    private string _cpuTempText = Loc.F("-- {0}", TemperatureDisplay.Unit);
    public string CpuTempText { get => _cpuTempText; set => SetProperty(ref _cpuTempText, value); }

    private string _cpuTempColor = ThemeManager.TextPrimaryHex;
    public string CpuTempColor { get => _cpuTempColor; set => SetProperty(ref _cpuTempColor, value); }

    private int _liveCpuTempC;
    public int LiveCpuTempC { get => _liveCpuTempC; set => SetProperty(ref _liveCpuTempC, value); }

    private int _liveGpuTempC;
    public int LiveGpuTempC { get => _liveGpuTempC; set => SetProperty(ref _liveGpuTempC, value); }

    private int _liveCpuRpm;
    public int LiveCpuRpm { get => _liveCpuRpm; set => SetProperty(ref _liveCpuRpm, value); }

    private int _liveGpuRpm;
    public int LiveGpuRpm { get => _liveGpuRpm; set => SetProperty(ref _liveGpuRpm, value); }

    private string _cpuRpmText = Loc.T("-- RPM");
    public string CpuRpmText { get => _cpuRpmText; set => SetProperty(ref _cpuRpmText, value); }

    /// <summary>Short "· 12%" suffix; empty until a second sample exists.</summary>
    private string _cpuUsageText = "";
    public string CpuUsageText
    {
        get => _cpuUsageText;
        set
        {
            if (!SetProperty(ref _cpuUsageText, value)) return;
            OnPropertyChanged(nameof(CpuUsageLabelText));
        }
    }
    public string CpuUsageLabelText => Loc.F("usage {0}", CpuUsageText);


    private string _gpuUsageText = "";
    public string GpuUsageText { get => _gpuUsageText; set => SetProperty(ref _gpuUsageText, value); }

    private PointCollection _cpuHistoryPoints = new();
    public PointCollection CpuHistoryPoints
    {
        get => _cpuHistoryPoints;
        set => SetProperty(ref _cpuHistoryPoints, value);
    }

    private PointCollection _gpuHistoryPoints = new();
    public PointCollection GpuHistoryPoints
    {
        get => _gpuHistoryPoints;
        set => SetProperty(ref _gpuHistoryPoints, value);
    }

    private string _gpuTempText = Loc.F("-- {0}", TemperatureDisplay.Unit);
    public string GpuTempText { get => _gpuTempText; set => SetProperty(ref _gpuTempText, value); }

    private string _gpuRpmText = Loc.T("-- RPM");
    public string GpuRpmText { get => _gpuRpmText; set => SetProperty(ref _gpuRpmText, value); }

    private string _gpuTempColor = ThemeManager.TextPrimaryHex;
    public string GpuTempColor { get => _gpuTempColor; set => SetProperty(ref _gpuTempColor, value); }

    private string _applyBtnText = Loc.T("APPLY");
    public string ApplyBtnText
    {
        get => _applyBtnText;
        set
        {
            if (!SetProperty(ref _applyBtnText, value)) return;
            OnPropertyChanged(nameof(DesktopApplyBtnText));
        }
    }

    public string DesktopApplyBtnText => ApplyBtnText == Loc.T("APPLY") ? Loc.T("Apply") : ApplyBtnText;

    private string _applyBtnColor = ThemeManager.AccentDeepHex;
    public string ApplyBtnColor { get => _applyBtnColor; set => SetProperty(ref _applyBtnColor, value); }

    /// <summary>
    /// Re-reads the colours that come from the accent. ApplyBtnColor is a captured string rather
    /// than a DynamicResource, so without this the GPU page's APPLY button keeps the accent that
    /// was in force when the window opened. The transient APPLIED!/ERROR colours are left alone;
    /// the reset after them already reads the current accent.
    /// </summary>
    /// <summary>
    /// Writes all four settings for the active profile: the two clock offsets and the two limits. They share
    /// one Apply because the limits sat directly above the button, and applying them on selection made the
    /// button look like it did less than it did.
    /// </summary>
    private async Task ApplyGpuTuningAsync(string source)
    {
        if (_isApplyingClocks) return;

        // A new apply invalidates any pending APPLIED-flash reset from the last one.
        Interlocked.Increment(ref _applyFlashSeq);

        // Capture every UI-bound input here; the driver writes below run off the UI thread.
        var currentProfile = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);
        var coreOffset = GpuCoreOffset;
        var memoryOffset = GpuMemoryOffset;
        var thermalEditable = GpuThermalEditable;
        var thermalLimit = GpuThermalLimit;
        var thermalMaximum = GpuThermalMaximum;
        var clockEditable = GpuClockEditable;
        var clockCap = GpuClockCap;
        var clockMaximum = GpuClockMaximum;
        var asleep = GpuPowerState.IsAsleep;

        // Keep the overlay up until every write below has landed, then CommitGpu (not EndGpu,
        // which would restore the pre-scene snapshot over the new values). Stamp SavedAt before
        // and after so tray sync stands down while the keys are half-written.
        SceneStore.TouchSavedAt();
        _isApplyingClocks = true;
        try
        {
            var outcome = await Task.Run(() =>
            {
                _gpuManager.SaveCustomProfileOc(currentProfile, coreOffset, memoryOffset);
                SceneStore.TouchSavedAt();

                if (asleep)
                {
                    if (thermalEditable)
                    {
                        var target = thermalLimit >= thermalMaximum ? 0 : thermalLimit;
                        GpuThermalTarget.SaveFor(currentProfile, target);
                        SceneStore.TouchSavedAt();
                    }

                    if (clockEditable)
                    {
                        var cap = clockCap >= clockMaximum ? 0 : clockCap;
                        GpuClockLimit.SaveFor(currentProfile, cap);
                        SceneStore.TouchSavedAt();
                    }

                    return (Asleep: true, Applied: new List<string>(), Refused: new List<string>());
                }

                var offsetsApplied = _gpuManager.TrySetClocks(coreOffset, memoryOffset, out var error, source);
                var applied = new List<string>();
                var refused = new List<string>();

                if (offsetsApplied)
                    applied.Add(Loc.F("{0} / {1} MHz offsets", FormatOffset(coreOffset), FormatOffset(memoryOffset)));
                else if (_gpuManager.IsGpuSleeping)
                    refused.Add(Loc.T("the GPU is asleep, so the offsets were saved but not written"));
                else
                    refused.Add(Loc.F("offsets ({0})", error));

                if (thermalEditable)
                {
                    var target = thermalLimit >= thermalMaximum ? 0 : thermalLimit;
                    var result = GpuThermalTarget.Apply(target == 0 ? null : target);
                    if (result.Ok)
                    {
                        GpuThermalTarget.SaveFor(currentProfile, target);
                        SceneStore.TouchSavedAt();
                        applied.Add(target == 0 ? Loc.T("the driver's temperature") : TemperatureDisplay.Short(target));
                    }
                    else
                    {
                        refused.Add(Loc.F("thermal target ({0})", result.Message));
                    }
                }

                if (clockEditable)
                {
                    var cap = clockCap >= clockMaximum ? 0 : clockCap;
                    var result = GpuClockLimit.Apply(cap == 0 ? null : cap, coreOffset);
                    if (result.Ok)
                    {
                        GpuClockLimit.SaveFor(currentProfile, cap);
                        SceneStore.TouchSavedAt();
                        applied.Add(cap == 0 ? Loc.T("no clock cap") : Loc.F("{0} MHz cap", cap));
                    }
                    else
                    {
                        refused.Add(Loc.F("clock cap ({0})", result.Message));
                    }
                }

                return (Asleep: false, Applied: applied, Refused: refused);
            });

            await RunOnUiAsync(() =>
            {
                if (outcome.Asleep)
                {
                    ApplyBtnText = Loc.T("ERROR");
                    ApplyBtnColor = ThemeManager.DangerHex;
                    GpuClockStatusText =
                        Loc.F("{0}: the GPU is asleep, so tuning was saved and will apply when it wakes.", Loc.T(currentProfile.ToString()));
                    Logger.Info($"GPU tuning: {GpuClockStatusText}");
                }
                else
                {
                    var ok = outcome.Refused.Count == 0;
                    ApplyBtnText = ok ? (source == "reset" ? Loc.T("RESET!") : Loc.T("APPLIED!")) : Loc.T("ERROR");
                    ApplyBtnColor = ok ? ThemeManager.SuccessHex : ThemeManager.DangerHex;
                    GpuClockStatusText = ok
                        ? Loc.F("Applied {0} to {1}.", string.Join(", ", outcome.Applied), Loc.T(currentProfile.ToString()))
                        : Loc.F("{0}: {1}.", Loc.T(currentProfile.ToString()), string.Join("; ", outcome.Refused));
                    if (!ok) Logger.Warn($"GPU tuning: {GpuClockStatusText}");
                }

                GpuTuningApplied?.Invoke();
            });

            // The hardware writes are done: release the busy gate now, not after the 2 s flash,
            // so a Reset pressed during the flash is not swallowed.
            SceneTuningOverlay.CommitGpu();
            SceneStore.TouchSavedAt();
            _isApplyingClocks = false;

            var flashSeq = Interlocked.Increment(ref _applyFlashSeq);
            _ = Task.Run(async () =>
            {
                await Task.Delay(2000);
                await RunOnUiAsync(() =>
                {
                    if (flashSeq != Volatile.Read(ref _applyFlashSeq)) return;
                    ApplyBtnText = Loc.T("APPLY");
                    ApplyBtnColor = ThemeManager.AccentDeepHex;
                });
            });
        }
        catch (Exception ex)
        {
            Logger.Warn("GPU tuning: apply failed.", ex);
        }
        finally
        {
            if (_isApplyingClocks)
            {
                SceneTuningOverlay.CommitGpu();
                SceneStore.TouchSavedAt();
                _isApplyingClocks = false;
            }
        }
    }

    /// <summary>Raised after Apply or Reset, so the page can re-read what the driver now holds.</summary>
    public event Action? GpuTuningApplied;

    public void RefreshAccentColours()
    {
        if (ApplyBtnText == Loc.T("APPLY")) ApplyBtnColor = ThemeManager.AccentDeepHex;
    }

    private int _gpuCoreOffset;
    public int GpuCoreOffset
    {
        get => _gpuCoreOffset;
        set
        {
            value = Math.Clamp(value, NvidiaGpuManager.MinCoreOffset, NvidiaGpuManager.MaxCoreOffset);

            // The cap's ceiling follows the offset, so a cap that sat at the old top ("no cap") has to
            // travel with it instead of silently becoming a cap at the old maximum.
            var wasAtTop = GpuClockMaximum > 0 && _gpuClockCap >= GpuClockMaximum;

            if (!SetProperty(ref _gpuCoreOffset, value)) return;
            OnPropertyChanged(nameof(GpuCoreOffsetText));

            if (GpuClockMaximum > 0 && (wasAtTop || _gpuClockCap > GpuClockMaximum))
                GpuClockCap = GpuClockMaximum;

            RaiseClockCeilingChanged();
        }
    }

    /// <summary>Signed display text for the core offset; positive values get a "+" prefix.</summary>
    public string GpuCoreOffsetText
    {
        get => FormatOffset(_gpuCoreOffset);
        set
        {
            if (TryParseOffset(value, GpuCoreOffsetMinimum, NvidiaGpuManager.MaxCoreOffset, out var offset))
                GpuCoreOffset = offset;
        }
    }

    private int _gpuMemoryOffset;
    public int GpuMemoryOffset
    {
        get => _gpuMemoryOffset;
        set
        {
            value = Math.Clamp(value, NvidiaGpuManager.MinMemoryOffset, NvidiaGpuManager.MaxMemoryOffset);
            if (!SetProperty(ref _gpuMemoryOffset, value)) return;
            OnPropertyChanged(nameof(GpuMemoryOffsetText));
        }
    }

    /// <summary>Signed display text for the memory offset; positive values get a "+" prefix.</summary>
    public string GpuMemoryOffsetText
    {
        get => FormatOffset(_gpuMemoryOffset);
        set
        {
            if (TryParseOffset(value, GpuMemoryOffsetMinimum, NvidiaGpuManager.MaxMemoryOffset, out var offset))
                GpuMemoryOffset = offset;
        }
    }

    /// <summary>
    /// Whether the offsets may be written below zero. Off by default, and opting in is the user's call:
    /// a negative memory offset has corrupted a tester's display and no safe floor is known
    /// (see <see cref="NvidiaGpuManager.NegativeOffsetsAllowed"/>).
    /// </summary>
    public bool AllowNegativeGpuOffsets
    {
        get => NvidiaGpuManager.NegativeOffsetsAllowed;
        set
        {
            if (value == NvidiaGpuManager.NegativeOffsetsAllowed) return;

            SettingsManager.Save(NvidiaGpuManager.NegativeOffsetsKey, value ? 1 : 0);

            // Turning it off takes the stored negatives out of view; the write sites clamp them, and the
            // 30-second watchdog puts the GPU back to the clamped value on its next pass.
            if (!value)
            {
                GpuCoreOffset = Math.Max(0, GpuCoreOffset);
                GpuMemoryOffset = Math.Max(0, GpuMemoryOffset);
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(GpuCoreOffsetMinimum));
            OnPropertyChanged(nameof(GpuMemoryOffsetMinimum));
            RefreshSavedGpuTuningText();
        }
    }

    public int GpuCoreOffsetMinimum => NvidiaGpuManager.MinCoreOffset;

    public int GpuMemoryOffsetMinimum => NvidiaGpuManager.MinMemoryOffset;

    // --- the two limits: staged like the offsets and committed by the same Apply -----------

    private int _gpuThermalMinimum = 75;
    public int GpuThermalMinimum
    {
        get => _gpuThermalMinimum;
        set
        {
            if (!SetProperty(ref _gpuThermalMinimum, value)) return;
            OnPropertyChanged(nameof(GpuThermalEditable));
            OnPropertyChanged(nameof(GpuThermalMinimumText));
        }
    }

    public string GpuThermalMinimumText => TemperatureDisplay.Short(_gpuThermalMinimum);

    private int _gpuThermalMaximum;
    /// <summary>The policy's own default: the top of the slider, and the "follow the driver" choice.</summary>
    public int GpuThermalMaximum
    {
        get => _gpuThermalMaximum;
        set
        {
            if (!SetProperty(ref _gpuThermalMaximum, value)) return;
            OnPropertyChanged(nameof(GpuThermalEditable));
            OnPropertyChanged(nameof(GpuThermalLimitText));
            OnPropertyChanged(nameof(GpuThermalMaximumText));
        }
    }

    public string GpuThermalMaximumText =>
        _gpuThermalMaximum <= 0 ? "—" : Loc.F("{0} default", TemperatureDisplay.Short(_gpuThermalMaximum));

    private int _gpuThermalLimit;
    public int GpuThermalLimit
    {
        get => _gpuThermalLimit;
        set
        {
            if (GpuThermalMaximum > 0) value = Math.Clamp(value, GpuThermalMinimum, GpuThermalMaximum);
            if (!SetProperty(ref _gpuThermalLimit, value)) return;
            OnPropertyChanged(nameof(GpuThermalLimitText));
        }
    }

    public string GpuThermalLimitText =>
        GpuThermalMaximum <= 0 ? "—"
        : GpuThermalLimit >= GpuThermalMaximum ? Loc.F("{0} (default)", TemperatureDisplay.Short(GpuThermalLimit))
        : TemperatureDisplay.Short(GpuThermalLimit);

    /// <summary>Re-reads the unit choice for the limits that are shown as text, not polled.</summary>
    public void RefreshTemperatureLabels()
    {
        OnPropertyChanged(nameof(GpuThermalLimitText));
        OnPropertyChanged(nameof(GpuThermalMinimumText));
        OnPropertyChanged(nameof(GpuThermalMaximumText));
        OnPropertyChanged(nameof(GpuThermalTargetDisplayText));
        RefreshSavedGpuTuningText();
        UpdateGpuLimitSummary();
    }

    public bool GpuThermalEditable =>
        ManageGpuClocks && GpuAwake && GpuThermalMaximum > GpuThermalMinimum;

    /// <summary>Core/memory offsets: management on and the GPU awake, the same gate as the writes.</summary>
    public bool GpuOffsetsEditable => ManageGpuClocks && GpuAwake;

    private int _gpuClockMinimum = GpuClockLimit.FloorMhz;
    public int GpuClockMinimum
    {
        get => _gpuClockMinimum;
        set
        {
            if (!SetProperty(ref _gpuClockMinimum, value)) return;
            OnPropertyChanged(nameof(GpuClockEditable));
            OnPropertyChanged(nameof(GpuClockMinimumText));
        }
    }

    public string GpuClockMinimumText => GpuClockMaximum <= 0 ? "\u2014" : Loc.F("{0} MHz", GpuClockMinimum);
    public string GpuClockMaximumText => GpuClockMaximum <= 0 ? "\u2014" : Loc.F("{0} MHz", GpuClockMaximum);

    private int _gpuClockStockMaximum;

    /// <summary>
    /// The top of the slider and the "no cap" choice: the driver's maximum boost plus the staged core
    /// offset, because the offset lifts the V/F curve above the stock table - a +100 offset really does
    /// let the card reach 100 MHz higher, and a lock above the stock maximum is accepted and held
    /// (measured on the AN16S-61). The cap itself stays absolute: it is a pin, not a curve shift.
    /// </summary>
    public int GpuClockMaximum
    {
        get => _gpuClockStockMaximum > 0
            ? GpuClockLimit.CeilingFor(_gpuClockStockMaximum, GpuCoreOffset)
            : 0;
        set
        {
            var wasAtTop = GpuClockMaximum > 0 && GpuClockCap >= GpuClockMaximum;

            if (!SetProperty(ref _gpuClockStockMaximum, value, nameof(GpuClockMaximum))) return;

            if (GpuClockMaximum > 0 && (wasAtTop || _gpuClockCap > GpuClockMaximum))
                GpuClockCap = GpuClockMaximum;

            RaiseClockCeilingChanged();
        }
    }

    private void RaiseClockCeilingChanged()
    {
        OnPropertyChanged(nameof(GpuClockMaximum));
        OnPropertyChanged(nameof(GpuClockMinimumText));
        OnPropertyChanged(nameof(GpuClockMaximumText));
        OnPropertyChanged(nameof(GpuClockEditable));
        OnPropertyChanged(nameof(GpuClockLimitText));
        OnPropertyChanged(nameof(GpuClockHintText));
    }

    /// <summary>
    /// The line under the clock slider: what the range reaches, and why. Bound by both GPU cards so it
    /// moves while the offset is dragged, which is the number that looked stale before.
    /// </summary>
    public string GpuClockHintText => _gpuClockStockMaximum <= 0
        ? Loc.T("The GPU does not report a maximum clock while it is asleep.")
        : GpuCoreOffset == 0
            ? Loc.F("Up to {0} MHz, the driver's maximum. The far right is no cap; drag it left to cap the boost.", GpuClockMaximum)
            : Loc.F("Up to {0} MHz with the {1} offset (driver maximum {2}). The far right is no cap; drag it left to cap the boost.", GpuClockMaximum, FormatOffset(GpuCoreOffset), _gpuClockStockMaximum);

    private int _gpuClockCap;
    public int GpuClockCap
    {
        get => _gpuClockCap;
        set
        {
            if (GpuClockMaximum > 0) value = Math.Clamp(value, GpuClockMinimum, GpuClockMaximum);
            if (!SetProperty(ref _gpuClockCap, value)) return;
            OnPropertyChanged(nameof(GpuClockLimitText));
        }
    }

    /// <summary>
    /// The clock cap as the card shows it, and as the box edits it: a frequency, or "No cap" at the
    /// driver's own maximum. Typing a frequency (or 0) caps there; "no cap", "none", "off" and "max"
    /// all ask for the top of the slider.
    /// </summary>
    public string GpuClockLimitText
    {
        get =>
            GpuClockMaximum <= 0 ? "-"
            : GpuClockCap >= GpuClockMaximum ? Loc.T("No cap")
            : Loc.F("{0} MHz", GpuClockCap);
        set
        {
            if (TryParseClockLimit(value, out var cap)) GpuClockCap = cap;
        }
    }

    public bool GpuClockEditable =>
        ManageGpuClocks && GpuAwake && GpuClockMaximum > GpuClockMinimum;

    /// <summary>Reads a typed clock cap; zero means "no cap" because that is what the driver stores.</summary>
    private bool TryParseClockLimit(string? text, out int cap) =>
        TryParseClockLimitText(text, GpuClockMinimum, GpuClockMaximum, out cap);

    /// <summary>
    /// Pure parser behind <see cref="GpuClockLimitText"/>: accepts a frequency, or "no cap" in
    /// English or the current language (<see cref="Loc.T"/> of "No cap") plus none/off/max.
    /// </summary>
    internal static bool TryParseClockLimitText(string? text, int minimum, int maximum, out int cap)
    {
        cap = 0;
        if (maximum <= 0 || string.IsNullOrWhiteSpace(text)) return false;

        var trimmed = text.Trim();
        if (trimmed.EndsWith("MHz", StringComparison.OrdinalIgnoreCase)) trimmed = trimmed[..^3].Trim();
        if (trimmed.StartsWith("+", StringComparison.Ordinal)) trimmed = trimmed[1..];
        if (trimmed.Length == 0) return false;

        if (trimmed.Equals(Loc.T("No cap"), StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("no cap", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("nocap", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("none", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("off", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("max", StringComparison.OrdinalIgnoreCase))
        {
            cap = maximum;
            return true;
        }

        if (!int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            return false;

        cap = parsed <= 0
            ? maximum
            : Math.Clamp(parsed, minimum, maximum);
        return true;
    }
    private static string FormatOffset(int value) => NvidiaGpuManager.FormatOffset(value);

    private static bool TryParseOffset(string? text, int minimum, int maximum, out int value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var trimmed = text.Trim();
        if (trimmed.StartsWith("+", StringComparison.Ordinal))
            trimmed = trimmed[1..];

        if (!int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            return false;

        value = Math.Clamp(parsed, minimum, maximum);
        return true;
    }

    /// <summary>
    /// True when the EC calls the current adapter weak (status 3 bit0 clear) and the enforced device
    /// limit sits far below what the card allows - what a 100 W USB-C PD brick looks like. Covers the
    /// GPU power limit and the CPU PPT/EDC/TDC, which the EC holds at 35 W on such a source. Both
    /// halves are required so a healthy machine never shows the hint.
    /// </summary>
    internal static bool ChargerLimitsDevice(bool isOnline, int? adapterStatus, double enforcedW, double maxW) =>
        isOnline &&
        adapterStatus is { } adapter && (adapter & 1) == 0 &&
        maxW > 0 && enforcedW > 0 && enforcedW <= maxW * 0.6;

    private void SetGpuOffsets(int core, int memory)
    {
        // Never show a value the sliders and the driver validation cannot represent.
        GpuCoreOffset = core;
        GpuMemoryOffset = memory;
    }

    private bool _showScrollbars;

    /// <summary>Appearance: the four pages use the wider, clearly visible scrollbar.</summary>
    public bool ShowScrollbars
    {
        get => _showScrollbars;
        set => SetProperty(ref _showScrollbars, value);
    }

    private bool _manageGpuClocks;
    /// <summary>
    /// Explicit ownership switch for GPU core/memory clock writes. Off means read-only:
    /// every write path is gated inside NvidiaGpuManager, not just here.
    /// </summary>
    public bool ManageGpuClocks
    {
        get => _manageGpuClocks;
        set
        {
            if (_manageGpuClocks == value) return;

            if (value)
            {
                if (!ConfirmEnableGpuClockManagement())
                {
                    OnPropertyChanged(nameof(ManageGpuClocks));
                    OnPropertyChanged(nameof(GpuOffsetsEditable));
                    OnPropertyChanged(nameof(GpuThermalEditable));
                    OnPropertyChanged(nameof(GpuClockEditable));
                    return;
                }

                // Save before applying so the tray watchdog (a separate process) sees the
                // new ownership immediately.
                SettingsManager.Save(NvidiaGpuManager.ManageGpuClocksKey, 1);
                _manageGpuClocks = true;
                GpuClockStatusText = Loc.T("Nitrous manages GPU clocks. Applying the active profile offsets...");
                OnPropertyChanged(nameof(ManageGpuClocks));
                OnPropertyChanged(nameof(GpuAsleepSavedNoticeText));
                OnPropertyChanged(nameof(GpuOffsetsEditable));
                OnPropertyChanged(nameof(GpuThermalEditable));
                OnPropertyChanged(nameof(GpuClockEditable));
                _ = ApplyGpuClockManagementAsync();
                return;
            }

            var clearOffsets = false;
            if (_gpuManager.TryGetAppliedOffsets(out var appliedCore, out var appliedMemory))
            {
                var choice = MessageBox.Show(
                    Loc.F("Nitrous recorded these GPU offsets from its last write:\n\nCore: {0:+#;-#;0} MHz\nMemory: {1:+#;-#;0} MHz\n\nClear them back to 0/0 now?\n\nYes: write 0/0 once (only if the GPU still shows these values)\nNo: leave them as they are\nCancel: keep GPU clock management on", appliedCore, appliedMemory),
                    Loc.T("Nitrous GPU clocks"),
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question);

                if (choice == MessageBoxResult.Cancel)
                {
                    OnPropertyChanged(nameof(ManageGpuClocks));
                    OnPropertyChanged(nameof(GpuOffsetsEditable));
                    OnPropertyChanged(nameof(GpuThermalEditable));
                    OnPropertyChanged(nameof(GpuClockEditable));
                    return;
                }

                clearOffsets = choice == MessageBoxResult.Yes;
            }

            // Persist first so the tray watchdog stops writing immediately. Turning the
            // switch off is otherwise read-only.
            SettingsManager.Save(NvidiaGpuManager.ManageGpuClocksKey, 0);
            _manageGpuClocks = false;
            OnPropertyChanged(nameof(ManageGpuClocks));
            OnPropertyChanged(nameof(GpuAsleepSavedNoticeText));
            OnPropertyChanged(nameof(GpuOffsetsEditable));
            OnPropertyChanged(nameof(GpuThermalEditable));
            OnPropertyChanged(nameof(GpuClockEditable));

            if (clearOffsets)
            {
                var cleared = _gpuManager.TryClearAppliedOffsets(out var message);
                Logger.Info($"GPU OC: disable cleanup: {message}");
                GpuClockStatusText = cleared
                    ? Loc.T("GPU clock management is off. Nitrous cleared its offsets to 0/0.")
                    : Loc.F("GPU clock management is off. {0}", message);
            }
            else
            {
                GpuClockStatusText =
                    Loc.T("GPU clock management is off. Nitrous will not write GPU clocks. Current offsets are left as they are.");
            }

            RefreshGpuOffsets();
        }
    }

    private string _gpuClockStatusText = "";
    public string GpuClockStatusText
    {
        get => _gpuClockStatusText;
        private set => SetProperty(ref _gpuClockStatusText, value);
    }

    private string _gpuNameText = Loc.T("NVIDIA GPU");
    public string GpuNameText { get => _gpuNameText; set => SetProperty(ref _gpuNameText, value); }

    private string _gpuArchText = "--";
    public string GpuArchText { get => _gpuArchText; set => SetProperty(ref _gpuArchText, value); }

    private string _gpuLoadText = "0%";
    public string GpuLoadText { get => _gpuLoadText; set => SetProperty(ref _gpuLoadText, value); }

    private string _gpuPStateText = "P0";
    public string GpuPStateText { get => _gpuPStateText; set => SetProperty(ref _gpuPStateText, value); }

    private string _gpuLoadColor = ThemeManager.AccentHex;
    public string GpuLoadColor { get => _gpuLoadColor; set => SetProperty(ref _gpuLoadColor, value); }

    private string _gpuDeepTempColor = ThemeManager.AccentHex;
    public string GpuDeepTempColor { get => _gpuDeepTempColor; set => SetProperty(ref _gpuDeepTempColor, value); }

    private string _gpuCoreClockText = "0 MHz";
    public string GpuCoreClockText { get => _gpuCoreClockText; set => SetProperty(ref _gpuCoreClockText, value); }

    private string _gpuMemClockText = "0 MHz";
    public string GpuMemClockText { get => _gpuMemClockText; set => SetProperty(ref _gpuMemClockText, value); }

    // Seeded from the last run: the hardware check below runs after the window is up, so an
    // unsupported model used to show the Turbo button first and drop it a moment later.
    private bool _isTurboSupported = SettingsManager.Get("TurboModeSupported", 1) == 1;
    public bool IsTurboSupported { get => _isTurboSupported; set => SetProperty(ref _isTurboSupported, value); }

    /// <summary>Eco appears only where the channel lists Acer's five-mode set; false until probed.</summary>
    private bool _isEcoSupported;
    public bool IsEcoSupported { get => _isEcoSupported; set => SetProperty(ref _isEcoSupported, value); }

    /// <summary>True when the firmware refuses Acer mode writes and modes only switch Nitrous settings.</summary>
    private bool _powerModesConfigurationOnly;
    public bool PowerModesConfigurationOnly
    {
        get => _powerModesConfigurationOnly;
        set
        {
            if (!SetProperty(ref _powerModesConfigurationOnly, value)) return;
            OnPropertyChanged(nameof(ActiveProfileHexText));
        }
    }
    public string PowerModeConfigurationNotice => Loc.T("This firmware does not expose Acer power modes; these modes change Nitrous settings only.");

    // What the current power source allows. The pills follow these, not just firmware support.
    private bool _isEcoModeAllowed;
    public bool IsEcoModeAllowed { get => _isEcoModeAllowed; set => SetProperty(ref _isEcoModeAllowed, value); }

    private bool _isPerformanceModeAllowed = true;
    public bool IsPerformanceModeAllowed { get => _isPerformanceModeAllowed; set => SetProperty(ref _isPerformanceModeAllowed, value); }

    private bool _isTurboModeAllowed = SettingsManager.Get("TurboModeSupported", 1) == 1;
    public bool IsTurboModeAllowed { get => _isTurboModeAllowed; set => SetProperty(ref _isTurboModeAllowed, value); }

    /// <summary>Whether a vendor GPU tool was found; the GPU page hides its entry when not.</summary>
    private bool _isNvidiaToolAvailable;
    public bool IsNvidiaToolAvailable
    {
        get => _isNvidiaToolAvailable;
        set => SetProperty(ref _isNvidiaToolAvailable, value);
    }

    /// <summary>"NVIDIA App" or "NVIDIA Control Panel", whatever is installed.</summary>
    private string _nvidiaToolLabel = "NVIDIA App";
    public string NvidiaToolLabel
    {
        get => _nvidiaToolLabel;
        set => SetProperty(ref _nvidiaToolLabel, value);
    }

    /// <summary>Formatted binding, empty when none is set, for the hint under the button.</summary>
    private string _nvidiaHotkeyText = "";
    public string NvidiaHotkeyText
    {
        get => _nvidiaHotkeyText;
        set => SetProperty(ref _nvidiaHotkeyText, value);
    }

    /// <summary>Opens the vendor tool; the dashboard never writes driver settings itself.</summary>
    public RelayCommand OpenNvidiaToolCommand { get; }

    /// <summary>
    /// True when Nitrous has asked nvtopps for WhisperMode, which is what makes the NVIDIA App offer
    /// its WhisperMode controls. Read from settings rather than this process's own call, because the
    /// tray may be the one that changed the mode. It reflects the last request Nitrous made, not a
    /// live read of driver state.
    /// </summary>
    private bool _whisperModeActive;
    public bool WhisperModeActive { get => _whisperModeActive; set => SetProperty(ref _whisperModeActive, value); }

    private int _powerSwitchInFlight;
    private int _powerSwitchSeq;
    public bool IsPowerModeSwitching => _powerSwitchInFlight > 0;
    internal event Action? PowerModeSwitchCompleted;

    internal static PowerProfile ResolveSyncedPowerProfile(
        PowerProfile savedMode, PowerProfile activeMode, bool isSwitching) =>
        isSwitching ? activeMode : savedMode;

    internal PowerProfile ResolveSyncedPowerProfile(PowerProfile savedMode) =>
        ResolveSyncedPowerProfile(savedMode, ActivePowerProfile, IsPowerModeSwitching);

    private PowerProfile _activePowerProfile;
    public PowerProfile ActivePowerProfile
    {
        get => _activePowerProfile;
        set
        {
            if (!SetProperty(ref _activePowerProfile, value)) return;
            OnPropertyChanged(nameof(FansLocked));
            OnPropertyChanged(nameof(FansUnlocked));
            OnPropertyChanged(nameof(IsManualSliderEnabled));
            OnPropertyChanged(nameof(IsCurveModeEnabled));
            OnPropertyChanged(nameof(CustomFanOpacity));
            OnPropertyChanged(nameof(ActivePowerProfileText));
            OnPropertyChanged(nameof(ActiveProfileHexText));
            if (FansLocked) _fanDebouncer.Cancel();
            RefreshSavedGpuTuningText();
        }
    }
    public string ActivePowerProfileText => Loc.T(ActivePowerProfile.ToString());
    // On EC HID / configuration-only paths the WMI profile byte means nothing, so the status
    // bar shows no code there; elsewhere it shows the localized profile name, never raw hex.
    public string ActiveProfileHexText =>
        PowerModesConfigurationOnly ? string.Empty : Loc.T(ActivePowerProfile.ToString());

    /// <summary>Eco keeps the fans on Auto, so the manual fan controls stand down.</summary>
    public bool FansLocked => AcerWmiManager.FansLockedForMode(ActivePowerProfile);
    public bool FansUnlocked => !FansLocked;

    /// <summary>Re-reads what the current power source allows; called on AC/DC changes and after the probe.</summary>
    public void RefreshPowerAvailability(bool isOnline)
    {
        var allowed = AcerWmiManager.AllowedProfileChoices(isOnline);
        IsEcoModeAllowed = allowed.Contains(PowerProfile.Eco);
        IsPerformanceModeAllowed = allowed.Contains(PowerProfile.Performance);
        IsTurboModeAllowed = allowed.Contains(PowerProfile.Turbo);

        if (FansLocked && IsCustomFanEnabled) IsCustomFanEnabled = false;
    }

    private bool _isCurveModeEnabled;
    public bool IsCurveModeEnabled
    {
        // Curve only runs in Custom with the fans unlocked; elsewhere it stands down
        // without forgetting the toggle the user set.
        get => _isCurveModeEnabled && !FansLocked && IsCustomFanEnabled;
        set
        {
            if (SetProperty(ref _isCurveModeEnabled, value))
            {
                SettingsManager.Save("IsCurveModeEnabled", value ? 1 : 0);
                OnPropertyChanged(nameof(IsManualSliderEnabled));
                if (value) _fanDebouncer.Cancel();

                // Leaving curve mode should immediately hand control back to the manual sliders.
                if (!value && IsCustomFanEnabled)
                    _ = AcerWmiManager.SetCustomFansAsync(CpuFanSpeed, GpuFanSpeed);
            }
        }
    }

    private bool _manageCpuPower;
    public bool ManageCpuPower
    {
        get => _manageCpuPower;
        set
        {
            if (!SetProperty(ref _manageCpuPower, value)) return;
            OnPropertyChanged(nameof(IsBoostEditable));

            // Every toggle supersedes a queued ON write: the background task re-checks this
            // sequence (and the toggle itself) before touching the hardware.
            var seq = Interlocked.Increment(ref _manageCpuPowerSeq);

            SettingsManager.Save("ManageCpuPower", value ? 1 : 0);
            var isOnline = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus ==
                           System.Windows.Forms.PowerLineStatus.Online;

            if (!value)
            {
                // Restore synchronously: the user may close the dashboard immediately after
                // turning the feature off, and a background task would die with the process
                // while the CPU limits are still applied.
                try
                {
                    CpuPowerManager.RestoreOriginalSynchronously();
                }
                catch (Exception ex)
                {
                    Logger.Warn("CPU power: toggle restore failed.", ex);
                }

                try
                {
                    SceneTuningOverlay.EndCpu();
                    CpuPowerCap.RestoreFor(ActivePowerProfile);
                }
                catch (Exception ex)
                {
                    Logger.Warn("CPU power: restoring the CPU cap failed.", ex);
                }

                return;
            }

            _ = Task.Run(async () =>
            {
                await _manageCpuPowerGate.WaitAsync();
                try
                {
                    // ON->OFF race: a toggle-off since this queued (or while it was gated)
                    // must not let the cap be applied or reasserted after the OFF restore.
                    if (seq != Volatile.Read(ref _manageCpuPowerSeq) || !ManageCpuPower) return;

                    try
                    {
                        await CpuPowerManager.ApplyProfileLimitsAsync(ActivePowerProfile, isOnline);
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn("CPU power: toggle failed.", ex);
                    }

                    if (seq != Volatile.Read(ref _manageCpuPowerSeq) || !ManageCpuPower) return;

                    // Turning the domain back on re-applies the cap saved for the tuning profile;
                    // the profile apply above may have restored the mode's own request first.
                    try { CpuPowerCap.Reassert(ActivePowerProfile, CpuPowerCap.TuningProfile(), modeChanged: true); }
                    catch (Exception ex) { Logger.Warn("CPU power: re-applying the saved CPU cap failed.", ex); }
                }
                finally
                {
                    _manageCpuPowerGate.Release();
                }
            });
        }
    }

    public IReadOnlyList<CpuPowerManager.BoostModeOption> BoostModes
    {
        get => _boostModes;
        private set => SetProperty(ref _boostModes, value);
    }

    /// <summary>
    /// One boost choice for the whole machine, written to both the AC and the battery value of the
    /// active power plan. Per-source differences belong to a scene, which carries its own boost part.
    /// </summary>
    public CpuPowerManager.BoostModeOption? BoostMode
    {
        get => _boostMode;
        set
        {
            if (!SetProperty(ref _boostMode, value)) return;
            if (_loadingBoostModes || value == null) return;
            _ = ApplyBoostModeToBothAsync(value.Value);
        }
    }

    public bool IsBoostSupported
    {
        get => _isBoostSupported;
        private set
        {
            if (SetProperty(ref _isBoostSupported, value))
                OnPropertyChanged(nameof(IsBoostEditable));
        }
    }

    /// <summary>
    /// Boost belongs to the CPU power domain, so it is only editable while Nitrous is allowed to
    /// manage that domain. Off leaves the Windows values alone and greys the dropdowns.
    /// </summary>
    public bool IsBoostEditable => IsBoostSupported && ManageCpuPower;

    public string BoostStatusText
    {
        get => _boostStatusText;
        private set => SetProperty(ref _boostStatusText, value);
    }

    private bool _boostWarning;
    public bool BoostWarning
    {
        get => _boostWarning;
        private set => SetProperty(ref _boostWarning, value);
    }

    public string AcerServicesStatusText
    {
        get => _acerServicesStatusText;
        private set => SetProperty(ref _acerServicesStatusText, value);
    }

    public string AcerServicesDetailText
    {
        get => _acerServicesDetailText;
        private set => SetProperty(ref _acerServicesDetailText, value);
    }

    public bool CanDisableAcerServices
    {
        get => _canDisableAcerServices;
        private set => SetProperty(ref _canDisableAcerServices, value);
    }

    public bool CanRestoreAcerServices
    {
        get => _canRestoreAcerServices;
        private set => SetProperty(ref _canRestoreAcerServices, value);
    }

    public bool IsManualSliderEnabled => !FansLocked && IsCustomFanEnabled && !IsCurveModeEnabled;

    public DashboardViewModel()
    {
        // Initialize fan state. Old versions could persist 0/1%, so repair it on load.
        var savedCpu = SettingsManager.Get("CustomFanSpeedCpu", 50);
        var savedGpu = SettingsManager.Get("CustomFanSpeedGpu", 50);
        _cpuFanSpeed = FanSafety.Clamp(savedCpu);
        _gpuFanSpeed = FanSafety.Clamp(savedGpu);
        if (_cpuFanSpeed != savedCpu) SettingsManager.Save("CustomFanSpeedCpu", _cpuFanSpeed);
        if (_gpuFanSpeed != savedGpu) SettingsManager.Save("CustomFanSpeedGpu", _gpuFanSpeed);

        _isUnifiedFans = SettingsManager.Get("UnifiedFans", 1) == 1;
        _fanRampDown = FanRamp.Options.Contains(SettingsManager.Get("FanRampDown", FanRamp.Balanced))
            ? SettingsManager.Get("FanRampDown", FanRamp.Balanced) : FanRamp.Balanced;
        if (Array.IndexOf(FanRamp.Options, _fanRampDown) < 0) _fanRampDown = FanRamp.Balanced;
        _fanCurveResponse = Nitrous.Helpers.FanCurveResponse.Normalize(
            SettingsManager.Get(Nitrous.Helpers.FanCurveResponse.SettingKey, Nitrous.Helpers.FanCurveResponse.Instant));
        _fanCurveGpuSleepPolicy = GpuSleepFanPolicy.Normalize(
            SettingsManager.Get(GpuSleepFanPolicy.SettingKey, GpuSleepFanPolicy.FollowCpu));
        _fanCurveGpuSleepFixedSpeed = FanSafety.Clamp(
            SettingsManager.Get(GpuSleepFanPolicy.FixedSpeedSettingKey, GpuSleepFanPolicy.DefaultFixedSpeed));
        _isCurveModeEnabled = SettingsManager.Get("IsCurveModeEnabled", 0) == 1;
        _manageCpuPower = SettingsManager.Get("ManageCpuPower", 0) == 1;

        var savedSpan = SettingsManager.Get("ChartSpanMinutes", 1);
        _chartSpanMinutes = savedSpan is 1 or 5 or 15 ? savedSpan : 1;

        var savedGpuSpan = SettingsManager.Get("GpuChartSpanMinutes", 1);
        _gpuChartSpanMinutes = savedGpuSpan is 1 or 5 or 15 ? savedGpuSpan : 1;

        var savedCpuSpan = SettingsManager.Get("CpuChartSpanMinutes", 1);
        _cpuChartSpanMinutes = savedCpuSpan is 1 or 5 or 15 ? savedCpuSpan : 1;

        // GPU clock writes are opt-in. Default off for existing installs so an update never
        // starts writing clocks on a machine that has been tuned by another tool.
        _manageGpuClocks = NvidiaGpuManager.IsClockManagementEnabled();
        _gpuClockStatusText = _manageGpuClocks
            ? Loc.T("Nitrous manages GPU clocks and the thermal limit. Per-profile values apply at startup, profile switches, AC/DC, resume, and the 30-second watchdog.")
            : Loc.T("Nitrous is not managing GPU clocks. Offsets below are read from the driver and are never written. Enable the switch to apply per-profile core offsets, memory offsets and the thermal limit.");

        _deepGpuTelemetry = SettingsManager.Get("DeepGpuTelemetry", 1) == 1;
        if (!_deepGpuTelemetry) ClearDeepTelemetryUI();

        _trayTelemetryHistory = SettingsManager.Get("TrayTelemetryHistory", 0) == 1;

        _deepCpuTelemetry = SettingsManager.Get("DeepCpuTelemetry", 1) == 1;
        if (!_deepCpuTelemetry) ClearCpuClockUI();

        var activeFan = Enum.TryParse(SettingsManager.Get("LastFanMode", "Auto"), out FanProfile f)
            ? f
            : FanProfile.Auto;
        IsCustomFanEnabled = activeFan == FanProfile.Medium;

        // Initialize settings state.
        _chargeLimit = SettingsManager.Get("ChargeLimit", 0) == 1;
        _chargeOnceActive = ChargeOnce.IsActive;
        _chargeOnceStatus = _chargeOnceActive ? Loc.T("Charging once to 100% — the 80% limit returns automatically.") : "";
        _autoSwitch = SettingsManager.Get("AutoSwitch", 0) == 1;
        _refreshAutoSwitch = SettingsManager.Get("RefreshAutoSwitch", 0) == 1;

        ActivePowerProfile = (PowerProfile)SettingsManager.Get("LastPowerMode", (int)PowerProfile.Performance);

        _gpuAsleep = GpuPowerState.IsAsleep;

        Task.Run(() =>
        {
            var isTurbo = AcerWmiManager.IsTurboModeSupported();
            var isEco = AcerWmiManager.IsEcoModeSupported();
            var configurationOnly = AcerCapabilitiesProvider.Current.PowerModesConfigurationOnly;
            var nvidia = NvidiaTools.Find();
            var isTaskEnabled = StartupManager.CheckStartupTask();
            var gpuAsleep = GpuPowerState.IsAsleep;
            int core = 0, memory = 0;
            string? clockError = null;
            var hasClocks = !gpuAsleep && _gpuManager.TryGetClocks(out core, out memory, out clockError);
            if (!hasClocks && !gpuAsleep && !string.IsNullOrEmpty(clockError))
                Logger.Info($"GPU OC: initial clock read failed: {clockError}");

            System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
            {
                IsTurboSupported = isTurbo;
                SettingsManager.Save("TurboModeSupported", isTurbo ? 1 : 0);
                IsEcoSupported = isEco;
                PowerModesConfigurationOnly = configurationOnly;

                RefreshPowerAvailability(
                    System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus ==
                    System.Windows.Forms.PowerLineStatus.Online);

                IsNvidiaToolAvailable = nvidia is not null;
                if (nvidia is { } vendorTool) NvidiaToolLabel = vendorTool.Label;

                _runOnStartup = isTaskEnabled;
                OnPropertyChanged(nameof(RunOnStartup));

                // Never overwrite the user's saved offsets with 0 just because the GPU was asleep.
                if (hasClocks)
                {
                    SetGpuOffsets(core, memory);
                }
                else if (gpuAsleep || _gpuManager.IsGpuSleeping)
                {
                    GpuAsleep = true;
                    if (ManageGpuClocks) ShowSavedGpuOffsetsWhileAsleep();
                }
            });
        });

        // Vendor GPU software is launched, never reimplemented.
        OpenNvidiaToolCommand = new RelayCommand(_ => NvidiaTools.Open());

        // Setup commands.
        SetPowerCommand = new RelayCommand(async param =>
        {
            try
            {
                if (!Enum.TryParse(param?.ToString(), out PowerProfile mode)) return;

                var isOnline = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus ==
                               System.Windows.Forms.PowerLineStatus.Online;

                // The source rules come first: an unlisted mode becomes Balanced on this source.
                mode = AcerWmiManager.ClampModeForSource(mode, isOnline);
                var previous = ActivePowerProfile;
                var seq = ++_powerSwitchSeq;
                _powerSwitchInFlight++;
                var switched = false;
                try
                {
                    ActivePowerProfile = mode;

                    // The firmware keeps its own mode when it refuses the write, so the saved one and
                    // the header both have to go back to what was actually in force.
                    if (!await AcerWmiManager.SetPowerModeAsync(mode))
                    {
                        Logger.Warn($"Power: {mode} was refused; the firmware kept its mode.");
                        if (seq == _powerSwitchSeq) ActivePowerProfile = previous;
                        return;
                    }

                    // A newer click superseded this switch before the firmware call finished.
                    if (seq != _powerSwitchSeq) return;

                    SettingsManager.Save("LastPowerMode", (int)mode);
                    SettingsManager.Save(isOnline ? "LastAcPowerMode" : "LastDcPowerMode", (int)mode);
                    switched = true;
                }
                finally
                {
                    _powerSwitchInFlight--;
                    if (_powerSwitchInFlight == 0) PowerModeSwitchCompleted?.Invoke();
                }

                if (!switched) return;

                // Eco keeps the fans on Auto, as Acer's software does.
                if (AcerWmiManager.FansLockedForMode(mode))
                    await ApplyFanModeAsync(FanProfile.Auto);

                // A profile click does not touch the CPU cap or the GPU tuning: both follow their
                // tuning profile, which only an explicit cap or GPU action writes.

                // The request lives in settings; show it now rather than on the next sync tick.
                WhisperModeActive = WhisperMode.IsActiveFor(mode);

                if (ManageCpuPower)
                    await CpuPowerManager.ApplyProfileLimitsAsync(mode, isOnline);

                if (!GpuPowerState.IsAsleep)
                {
                    if (_gpuManager.TryGetClocks(out var c, out var m, out var error))
                    {
                        SetGpuOffsets(c, m);
                    }
                    else
                    {
                        Logger.Info($"GPU OC: could not read clocks after switching to {mode}: {error}");
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn("Power: failed to switch profile.", ex);
            }
            finally
            {
                AppProfileChangeSignal.Notify();
            }
        });

        SetFanCommand = new RelayCommand(async param =>
        {
            try
            {
                if (!Enum.TryParse(param?.ToString(), out FanProfile mode)) return;
                if (FansLocked && mode != FanProfile.Auto) return;

                var seq = ++_fanSwitchSeq;
                await ApplyFanModeAsync(mode, seq);
            }
            catch (Exception ex)
            {
                Logger.Warn("Fan: failed to switch mode.", ex);
            }
            finally
            {
                AppProfileChangeSignal.Notify();
            }
        });

        ApplyGpuClocksCommand = new RelayCommand(async _ => await ApplyGpuTuningAsync("apply"));

        ToggleCpuChartCommand = new RelayCommand(_ => ShowCpuChart = !ShowCpuChart);
        ToggleGpuChartCommand = new RelayCommand(_ => ShowGpuChart = !ShowGpuChart);

        ResetGpuClocksCommand = new RelayCommand(async _ =>
        {
            // Never zero the sliders while an apply is writing: the in-flight apply captured
            // its inputs already, so resetting now would stage values nothing applies.
            if (_isApplyingClocks) return;

            // All four go back to neutral: stock offsets, the driver's own temperature, no clock cap.
            GpuCoreOffset = 0;
            GpuMemoryOffset = 0;
            if (GpuThermalMaximum > 0) GpuThermalLimit = GpuThermalMaximum;
            if (GpuClockMaximum > 0) GpuClockCap = GpuClockMaximum;

            await ApplyGpuTuningAsync("reset");
        });

        RestoreBoostCommand = new RelayCommand(async _ => await RestoreBoostAsync());
        DisableAcerServicesCommand = new RelayCommand(async _ => await DisableAcerServicesAsync());
        RestoreAcerServicesCommand = new RelayCommand(async _ => await RestoreAcerServicesAsync());
    }

    /// <summary>
    /// Starts the background work: the boost-mode list, the Acer service scan and the firmware
    /// polling. The dashboard calls this once its first frame is on screen, so none of it competes
    /// with the XAML parse and the first layout - which is the startup CPU spike.
    /// </summary>
    public void Start()
    {
        _ = LoadBoostModesAsync();
        _ = RefreshAcerServicesAsync();
        StartTelemetryPolling();
        RefreshHistoryFromTray();
    }

    // --- FAN PROPERTIES & LOGIC ---
    private int _cpuFanSpeed;
    public int CpuFanSpeed
    {
        get => _cpuFanSpeed;
        set
        {
            value = FanSafety.Clamp(value);
            if (!SetProperty(ref _cpuFanSpeed, value)) return;

            if (IsUnifiedFans) GpuFanSpeed = value;
            TriggerFanSave();
        }
    }

    private int _gpuFanSpeed;
    public int GpuFanSpeed
    {
        get => _gpuFanSpeed;
        set
        {
            value = FanSafety.Clamp(value);
            if (!SetProperty(ref _gpuFanSpeed, value)) return;

            if (IsUnifiedFans) CpuFanSpeed = value;
            TriggerFanSave();
        }
    }

    private bool _isUnifiedFans;
    public bool IsUnifiedFans
    {
        get => _isUnifiedFans;
        set
        {
            if (SetProperty(ref _isUnifiedFans, value))
            {
                SettingsManager.Save("UnifiedFans", value ? 1 : 0);
                if (value) GpuFanSpeed = CpuFanSpeed;
            }
        }
    }

    /// <summary>How fast the curve engine may lower the fans; see <see cref="FanRamp"/>.</summary>
    public string[] FanRampOptions => FanRamp.Options;

    private string _fanRampDown = FanRamp.Balanced;
    public string FanRampDown
    {
        get => _fanRampDown;
        set
        {
            // Stored values are canonical (Off/Gentle/Balanced/Fast); anything else - e.g. a
            // localized label saved before Tag binding - falls back to Balanced.
            if (!FanRamp.Options.Contains(value)) value = FanRamp.Balanced;
            if (SetProperty(ref _fanRampDown, value))
                SettingsManager.Save("FanRampDown", value);
        }
    }

    private string _fanCurveResponse = Nitrous.Helpers.FanCurveResponse.Instant;
    public string FanCurveResponse
    {
        get => _fanCurveResponse;
        set
        {
            var normalized = Nitrous.Helpers.FanCurveResponse.Normalize(value);
            if (SetProperty(ref _fanCurveResponse, normalized))
                SettingsManager.Save(Nitrous.Helpers.FanCurveResponse.SettingKey, normalized);
        }
    }

    private string _fanCurveGpuSleepPolicy = GpuSleepFanPolicy.FollowCpu;
    public string FanCurveGpuSleepPolicy
    {
        get => _fanCurveGpuSleepPolicy;
        set
        {
            var normalized = GpuSleepFanPolicy.Normalize(value);
            if (SetProperty(ref _fanCurveGpuSleepPolicy, normalized))
                SettingsManager.Save(GpuSleepFanPolicy.SettingKey, normalized);
        }
    }

    private int _fanCurveGpuSleepFixedSpeed = GpuSleepFanPolicy.DefaultFixedSpeed;
    public int FanCurveGpuSleepFixedSpeed
    {
        get => _fanCurveGpuSleepFixedSpeed;
        set
        {
            var clamped = FanSafety.Clamp(value);
            if (SetProperty(ref _fanCurveGpuSleepFixedSpeed, clamped))
                SettingsManager.Save(GpuSleepFanPolicy.FixedSpeedSettingKey, clamped);
        }
    }

    private bool _isCustomFanEnabled;
    public bool IsCustomFanEnabled
    {
        get => _isCustomFanEnabled;
        set
        {
            if (!SetProperty(ref _isCustomFanEnabled, value)) return;
            if (!value) _fanDebouncer.Cancel();

            OnPropertyChanged(nameof(CustomFanOpacity));
            OnPropertyChanged(nameof(IsManualSliderEnabled));
            OnPropertyChanged(nameof(IsCurveModeEnabled));
        }
    }

    public double CustomFanOpacity => FansLocked ? 0.35 : IsCustomFanEnabled ? 1.0 : 0.4;

    /// <summary>One fan write path for the buttons and for Quiet/Eco forcing Auto.</summary>
    private async Task ApplyFanModeAsync(FanProfile mode, int seq = 0)
    {
        // Serialized like SetPower's sequencing: rapid clicks queue behind the gate and a
        // click superseded while queued drops out instead of writing out of order.
        if (seq != 0 && seq != Volatile.Read(ref _fanSwitchSeq)) return;

        await _fanModeGate.WaitAsync();
        try
        {
            if (seq != 0 && seq != Volatile.Read(ref _fanSwitchSeq)) return;

            if (mode != FanProfile.Medium) _fanDebouncer.Cancel();
            IsCustomFanEnabled = mode == FanProfile.Medium;

            // Persist the choice before the WMI calls: the dashboard is a separate process
            // and may be closed while the async hardware write is still in flight.
            SettingsManager.Save("LastFanMode", mode.ToString());
            var isOnline = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus ==
                           System.Windows.Forms.PowerLineStatus.Online;
            SettingsManager.Save(isOnline ? "LastAcFanMode" : "LastDcFanMode", mode.ToString());

            if (mode == FanProfile.Medium)
                await AcerWmiManager.SetCustomFansAsync(CpuFanSpeed, GpuFanSpeed);
            else
                await AcerWmiManager.SetFansAsync(mode);
        }
        finally
        {
            _fanModeGate.Release();
        }
    }

    private void TriggerFanSave()
    {
        if (!IsCustomFanEnabled || FansLocked) return;

        _fanDebouncer.Debounce(250, () =>
        {
            // Re-check at fire time: the mode may have left Custom while this was pending.
            if (!IsCustomFanEnabled || FansLocked || IsCurveModeEnabled) return;
            var cpu = FanSafety.Clamp(CpuFanSpeed);
            var gpu = FanSafety.Clamp(GpuFanSpeed);
            SettingsManager.Save("CustomFanSpeedCpu", cpu);
            SettingsManager.Save("CustomFanSpeedGpu", gpu);
            _ = AcerWmiManager.SetCustomFansAsync(cpu, gpu);
        });
    }

    // --- SETTINGS PROPERTIES & LOGIC ---
    private bool _batteryHealthAvailable;
    public bool BatteryHealthAvailable
    {
        get => _batteryHealthAvailable;
        set => SetProperty(ref _batteryHealthAvailable, value);
    }

    private string _batteryHealthDetail = "";
    public string BatteryHealthDetail
    {
        get => _batteryHealthDetail;
        set => SetProperty(ref _batteryHealthDetail, value);
    }

    /// <summary>"92% · 63 cycles", for the cards that only have one line.</summary>
    private string _batteryHealthShort = "";
    public string BatteryHealthShort
    {
        get => _batteryHealthShort;
        set => SetProperty(ref _batteryHealthShort, value);
    }

    private double _batteryHealthPercent;
    public double BatteryHealthPercent
    {
        get => _batteryHealthPercent;
        private set => SetProperty(ref _batteryHealthPercent, value);
    }

    private string _batteryHealthPercentText = "—";
    public string BatteryHealthPercentText
    {
        get => _batteryHealthPercentText;
        private set => SetProperty(ref _batteryHealthPercentText, value);
    }

    private string _batteryCapacityText = "";
    public string BatteryCapacityText
    {
        get => _batteryCapacityText;
        private set => SetProperty(ref _batteryCapacityText, value);
    }

    private string _batteryCyclesText = "";
    public string BatteryCyclesText
    {
        get => _batteryCyclesText;
        private set => SetProperty(ref _batteryCyclesText, value);
    }

    /// <summary>Read once on open: design and full-charge capacity do not change while running.</summary>
    public async Task LoadBatteryHealthAsync()
    {
        var health = await Task.Run(SystemInfoManager.GetBatteryHealth);
        if (health is null) return;

        var detail = Loc.F("{0}% · {1:0.0} Wh of {2:0.0} Wh when new",
                           health.Percent, health.FullChargeCapacityMwh / 1000.0, health.DesignCapacityMwh / 1000.0) +
                     (health.CycleCount is { } cycles ? Loc.F(" · {0} cycles", cycles) : "");

        var brief = $"{health.Percent}%" +
                    (health.CycleCount is { } count ? Loc.F(" · {0} cycles", count) : "");

        var capacity = $"{health.FullChargeCapacityMwh / 1000.0:0.0} / {health.DesignCapacityMwh / 1000.0:0.0} Wh" +
                       (health.CycleCount is { } capCycles ? Loc.F(" · {0} cycles", capCycles) : "");
        var cyclesOnly = health.CycleCount is { } c ? Loc.F("{0} cycles", c) : "";

        await RunOnUiAsync(() =>
        {
            BatteryHealthDetail = detail;
            BatteryHealthShort = brief;
            BatteryHealthPercent = Math.Clamp(health.Percent, 0, 100);
            BatteryHealthPercentText = $"{health.Percent}%";
            BatteryCapacityText = capacity;
            BatteryCyclesText = cyclesOnly;
            BatteryHealthAvailable = true;
        });
    }

    private bool _chargeLimit;
    public bool ChargeLimit
    {
        get => _chargeLimit;
        set
        {
            if (!SetProperty(ref _chargeLimit, value)) return;

            SettingsManager.Save("ChargeLimit", value ? 1 : 0);
            if (!value)
            {
                ChargeOnce.ClearActive("80% limit turned off");
                ChargeOnceActive = false;
                ChargeOnceStatus = "";
            }
            _ = ApplyChargeLimitAsync(value);
        }
    }

    private string _chargeLimitStatus = "";
    public string ChargeLimitStatus
    {
        get => _chargeLimitStatus;
        set => SetProperty(ref _chargeLimitStatus, value);
    }

    private bool _chargeOnceActive;
    public bool ChargeOnceActive
    {
        get => _chargeOnceActive;
        private set
        {
            if (!SetProperty(ref _chargeOnceActive, value)) return;
            OnPropertyChanged(nameof(ChargeOnceButtonText));
            OnPropertyChanged(nameof(ChargeOnceToolTip));
        }
    }

    public string ChargeOnceButtonText => ChargeOnceActive ? Loc.T("Cancel") : Loc.T("Charge to 100% once");
    public string ChargeOnceToolTip => ChargeOnceActive ? Loc.T("Cancel the one-time charge and turn the 80% charge limit back on.") : Loc.T("Temporarily charges to 100%, then automatically turns the 80% charge limit back on.");

    private string _chargeOnceStatus = "";
    public string ChargeOnceStatus
    {
        get => _chargeOnceStatus;
        private set => SetProperty(ref _chargeOnceStatus, value);
    }

    public async Task StartChargeOnceAsync()
    {
        ChargeOnceStatus = "";
        var result = await ChargeOnce.StartAsync();
        switch (result)
        {
            case ChargeOnce.StartResult.Started:
            case ChargeOnce.StartResult.AlreadyActive:
                ChargeOnceActive = true;
                ChargeOnceStatus = Loc.T("Charging once to 100% — the 80% limit returns automatically.");
                break;
            case ChargeOnce.StartResult.NotOnAc:
                ChargeOnceStatus = Loc.T("Connect the charger to charge to 100%.");
                break;
            case ChargeOnce.StartResult.AlreadyFull:
                ChargeOnceStatus = Loc.T("The battery is already full.");
                break;
            case ChargeOnce.StartResult.CalibrationActive:
                ChargeOnceStatus = Loc.T("Battery calibration is running. The one-time charge is unavailable until it finishes.");
                break;
            case ChargeOnce.StartResult.BatteryUnavailable:
                ChargeOnceStatus = Loc.T("Could not read the battery status.");
                break;
            case ChargeOnce.StartResult.FirmwareRefused:
                ChargeOnceStatus = Loc.T("The firmware refused the change; the limit may still be in force.");
                break;
            case ChargeOnce.StartResult.LimitOff:
                ChargeOnceStatus = "";
                break;
        }
    }

    public async Task CancelChargeOnceAsync()
    {
        var ok = await ChargeOnce.CancelAsync();
        ChargeOnceActive = ChargeOnce.IsActive;
        ChargeOnceStatus = ok ? "" : Loc.T("The firmware refused the change; the limit may still be in force.");
    }

    public Task ToggleChargeOnceAsync() => ChargeOnceActive ? CancelChargeOnceAsync() : StartChargeOnceAsync();

    public void SyncChargeOnceFromSettings()
    {
        var active = ChargeOnce.IsActive;
        if (active == _chargeOnceActive)
        {
            if (active && string.IsNullOrEmpty(_chargeOnceStatus))
                ChargeOnceStatus = Loc.T("Charging once to 100% — the 80% limit returns automatically.");
            return;
        }
        var wasActive = _chargeOnceActive;
        ChargeOnceActive = active;
        if (!active && wasActive)
        {
            var state = ChargeOnce.ReadBatteryState();
            if (state is { Percent: >= 100 } && SettingsManager.Get("ChargeLimit", 0) == 1)
                ChargeOnceStatus = Loc.T("Battery reached 100%; the 80% limit is back on.");
            else if (SettingsManager.Get("ChargeLimit", 0) != 1)
                ChargeOnceStatus = "";
        }
        else if (active)
        {
            ChargeOnceStatus = Loc.T("Charging once to 100% — the 80% limit returns automatically.");
        }
    }

    /// <summary>
    /// The EC has no charge-limit readback, so the only honest signal is whether the write was
    /// accepted. The setting stays where the user put it - the tray re-asserts it on the next power
    /// event - and a refusal is shown instead of leaving the toggle looking successful.
    /// </summary>
    private async Task ApplyChargeLimitAsync(bool enable)
    {
        var seq = Interlocked.Increment(ref _chargeLimitSeq);

        await _chargeLimitGate.WaitAsync();
        try
        {
            if (seq != Volatile.Read(ref _chargeLimitSeq)) return;

            var ok = await AcerWmiManager.SetChargeLimitAsync(enable);

            // A rapid re-toggle superseded this write while it was in flight; drop its status.
            if (seq != Volatile.Read(ref _chargeLimitSeq)) return;

            ChargeLimitStatus = ok
                ? ""
                : enable
                    ? Loc.T("The firmware refused the limit. Connect the charger with the battery below 80%, then try again.")
                    : Loc.T("The firmware refused the change; the limit may still be in force.");
        }
        finally
        {
            _chargeLimitGate.Release();
        }
    }

    private bool _autoSwitch;
    public bool AutoSwitch
    {
        get => _autoSwitch;
        set
        {
            if (SetProperty(ref _autoSwitch, value))
                SettingsManager.Save("AutoSwitch", value ? 1 : 0);
        }
    }

    private bool _refreshAutoSwitch;
    public bool RefreshAutoSwitch
    {
        get => _refreshAutoSwitch;
        set
        {
            if (SetProperty(ref _refreshAutoSwitch, value))
                SettingsManager.Save("RefreshAutoSwitch", value ? 1 : 0);
        }
    }

    private bool _deepGpuTelemetry;
    public bool DeepGpuTelemetry
    {
        get => _deepGpuTelemetry;
        set
        {
            if (!SetProperty(ref _deepGpuTelemetry, value)) return;

            SettingsManager.Save("DeepGpuTelemetry", value ? 1 : 0);
            if (!value) ClearDeepTelemetryUI();
        }
    }

    private bool _trayTelemetryHistory;
    public bool TrayTelemetryHistory
    {
        get => _trayTelemetryHistory;
        set
        {
            if (!SetProperty(ref _trayTelemetryHistory, value)) return;

            SettingsManager.Save("TrayTelemetryHistory", value ? 1 : 0);
        }
    }

    private void ClearDeepTelemetryUI()
    {
        GpuNameText = Loc.T("NVIDIA GPU (NO DATA)");
        GpuArchText = "--";
        GpuStateText = Loc.T("Deep GPU telemetry is off");
        GpuLoadText = Loc.T("-- %");
        GpuLoadColor = ThemeManager.TextMutedHex;
        GpuLoadPercent = 0;
        GpuVramShortText = "--";
        GpuVramPercent = 0;
        GpuDeepTempColor = ThemeManager.TextMutedHex;
        GpuTempMeterText = "--";
        GpuTempPercent = 0;
        GpuPStateText = "--";
        GpuCoreClockText = Loc.T("-- MHz");
        GpuMemClockText = Loc.T("-- MHz");
        GpuPowerValueText = Loc.T("-- W");
        GpuPowerLimitText = "";
        GpuPowerFooterText = "";
        GpuChargerLimited = false;
        GpuAsleep = false;
    }

    private bool _deepCpuTelemetry;
    public bool DeepCpuTelemetry
    {
        get => _deepCpuTelemetry;
        set
        {
            if (!SetProperty(ref _deepCpuTelemetry, value)) return;

            SettingsManager.Save("DeepCpuTelemetry", value ? 1 : 0);
            if (value) SetCpuClockNotice("");
            else ClearCpuClockUI();
        }
    }

    private void SetCpuClockNotice(string text)
    {
        if (_cpuClockNotice == text) return;
        _cpuClockNotice = text;
        OnPropertyChanged(nameof(CpuClockNotice));
        OnPropertyChanged(nameof(HasCpuClockNotice));
    }

    private void ClearCpuClockUI()
    {
        CpuClockText = Loc.T("-- GHz");
        CpuPowerText = Loc.T("-- W");
        _cpuPowerSampler.Reset();
        CpuClockPlotData = null;
        CpuClockLineGeometry = Geometry.Empty;
        CpuPowerLineGeometry = Geometry.Empty;
        CpuClockAreaGeometry = Geometry.Empty;
        CpuClockSamples = Array.Empty<CpuClockPoint>();
        SetCpuClockNotice(Loc.T("Deep CPU telemetry is off. Turn it on in Setup > System."));
    }

    private bool _runOnStartup;
    public bool RunOnStartup
    {
        get => _runOnStartup;
        set
        {
            if (!SetProperty(ref _runOnStartup, value)) return;

            if (StartupManager.ToggleStartupTask(value, System.Windows.Forms.Application.ExecutablePath))
                return;

            // Revert without re-entering the setter.
            _runOnStartup = !value;
            OnPropertyChanged(nameof(RunOnStartup));
            MessageBox.Show(
                Loc.F("Could not {0} the startup task. See the Nitrous log for details.", value ? Loc.T("enable") : Loc.T("disable")),
                "Nitrous", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // --- COMMANDS ---
    public ICommand SetPowerCommand { get; }
    public ICommand SetFanCommand { get; }
    public ICommand ApplyGpuClocksCommand { get; }
    public ICommand ResetGpuClocksCommand { get; }
    public ICommand RestoreBoostCommand { get; }
    public ICommand DisableAcerServicesCommand { get; }
    public ICommand RestoreAcerServicesCommand { get; }

    /// <summary>Pause WMI/NVML polling while the dashboard is hidden or minimized.</summary>
    public void SetTelemetryEnabled(bool enabled)
    {
        var wasEnabled = _telemetryEnabled;
        _telemetryEnabled = enabled;
        if (enabled) _telemetryErrorLogged = false;
        if (!enabled) _cpuPowerSampler.Reset();
        if (enabled && !wasEnabled) RefreshHistoryFromTray();
    }

    public void RefreshHistoryFromTray() => _ = RefreshHistoryFromTrayAsync();

    internal async Task RefreshHistoryFromTrayAsync()
    {
        if (!TrayTelemetryHistory) return;
        if (Interlocked.Exchange(ref _historyRefreshBusy, 1) == 1) return;
        try
        {
            var snapshot = await TelemetryHistoryClient.TryFetchAsync().ConfigureAwait(false);
            if (snapshot is null || snapshot.Length == 0) return;
            lock (_historyGate)
            {
                var merged = TelemetryHistory.Merge(_history, snapshot);
                _history.Clear();
                _history.AddRange(merged);
            }
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is not null)
                _ = dispatcher.InvokeAsync(UpdateHistoryChart, System.Windows.Threading.DispatcherPriority.Background);
            else
                UpdateHistoryChart();
        }
        catch (Exception ex)
        {
            Logger.Warn("Telemetry history: tray snapshot refresh failed.", ex);
        }
        finally
        {
            Volatile.Write(ref _historyRefreshBusy, 0);
        }
    }

    /// <summary>
    /// NVML is polled only while a page that shows GPU figures is on screen: the GPU page, and now
    /// the dashboard, which shows GPU usage next to its temperature. Reading NVML wakes the dGPU,
    /// so every other page leaves it alone.
    /// </summary>
    public void SetGpuTelemetryActive(bool active)
    {
        if (_gpuTelemetryActive == active) return;

        _gpuTelemetryActive = active;
        if (active) _deepTelemetryFailures = 0;
    }

    /// <summary>
    /// The effective clock is sampled only while the SILICON page is on screen, so the Processor plot
    /// keeps what it already recorded and a closed page adds nothing.
    /// </summary>
    public void SetCpuTelemetryActive(bool active)
    {
        _cpuTelemetryActive = active;
        if (!active) _cpuPowerSampler.Reset();
    }

    /// <summary>Drops the RAPL baseline/unavailable latch after suspend/resume so the next tick re-primes.</summary>
    public void ResetCpuPowerSampler() => _cpuPowerSampler.Reset();

    public void StopTelemetryPolling()
    {
        try { _pollingCts?.Cancel(); } catch { }
        _pollingCts?.Dispose();
        _pollingCts = null;
    }

    public Task<Dictionary<string, object?>> GetGpuDiagnosticsAsync(
        CancellationToken cancellationToken = default)
    {
        return _gpuManager.GetDiagnosticsSnapshotAsync(cancellationToken);
    }

    /// <summary>Re-reads the Windows boost modes; the SILICON page calls this when shown.</summary>
    public Task RefreshBoostModesAsync() => LoadBoostModesAsync();

    private async Task LoadBoostModesAsync()
    {
        try
        {
            var snapshot = await Task.Run(CpuPowerManager.GetBoostModeSnapshot);

            await RunOnUiAsync(() =>
            {
                _loadingBoostModes = true;
                BoostModes = snapshot.Options;
                IsBoostSupported = snapshot.Options.Count > 0 && snapshot.SchemeGuid != null;
                // The picker shows the plugged-in value; when the two sides still differ it is the one
                // the next pick overwrites for both.
                BoostMode = snapshot.Options.FirstOrDefault(option => option.Value == snapshot.AcValue) ??
                            snapshot.Options.FirstOrDefault(option => option.Value == snapshot.DcValue);

                BoostStatusText = snapshot.Error != null
                    ? snapshot.Error
                    : snapshot.SchemeGuid == null
                        ? Loc.T("Could not determine the active Windows power plan.")
                        : snapshot.UsedFallback
                            ? Loc.T("Windows did not expose the supported list; using the standard modes.")
                            : Loc.T("Applies to the active Windows power plan.");
                BoostWarning = false;

                // A disabled boost leaves the CPU at base clock, which a game notices; say so, and say
                // when a scene is the reason the picker disagrees with the hardware. When the fallback
                // list was used its sentence stays in front of the warning.
                if (snapshot.Error == null && snapshot.SchemeGuid != null)
                {
                    var scene = SceneStore.Load().FirstOrDefault(candidate => candidate.Id == SceneStore.ActiveId);
                    var sceneBoost = ManageCpuPower && scene is { SetCpu: true, CpuBoost: >= 0 } ? scene : null;
                    string? warning = null;

                    if (sceneBoost is not null)
                    {
                        var sceneBoostName = !string.IsNullOrEmpty(sceneBoost.CpuBoostName)
                            ? sceneBoost.CpuBoostName
                            : snapshot.Options.FirstOrDefault(option => option.Value == sceneBoost.CpuBoost)?.Name
                              ?? sceneBoost.CpuBoost.ToString();

                        if (sceneBoost.CpuBoost == 0)
                            warning = Loc.F("{0} Active scene '{1}' sets it.", BoostOffWarning, sceneBoost.Name);
                        else if (sceneBoostName != BoostMode?.Name)
                            warning = Loc.F("Active scene '{0}' overrides boost to {1}.", sceneBoost.Name, sceneBoostName);
                    }
                    else if (BoostMode?.Value == 0)
                    {
                        warning = BoostOffWarning;
                    }

                    if (warning is not null)
                        BoostStatusText = snapshot.UsedFallback
                            ? BoostStatusText + " " + warning
                            : warning;

                    BoostWarning = warning is not null;
                }

                _loadingBoostModes = false;
            });
        }
        catch (Exception ex)
        {
            Logger.Warn("CPU boost: could not load the mode state.", ex);
            await RunOnUiAsync(() =>
            {
                IsBoostSupported = false;
                BoostStatusText = Loc.T("Could not read the Windows boost modes.");
                BoostWarning = false;
            });
        }
    }

    private async Task ApplyBoostModeToBothAsync(int value)
    {
        try
        {
            var ac = await CpuPowerManager.ApplyBoostModeAsync(isOnline: true, value);
            var dc = await CpuPowerManager.ApplyBoostModeAsync(isOnline: false, value);

            if (ac.Success || dc.Success)
                SceneTuningOverlay.CommitBoost();

            if (!ac.Success || !dc.Success)
                await LoadBoostModesAsync();

            await RunOnUiAsync(() =>
            {
                var status = ac.Success && dc.Success
                    ? Loc.F("Boost set to {0} on AC and battery.", BoostMode?.Name ?? value.ToString())
                    : ac.Success ? dc.Message : ac.Message;

                if (ac.Success && dc.Success && value == 0)
                    status += " " + BoostOffWarning;

                BoostStatusText = status;
                BoostWarning = ac.Success && dc.Success && value == 0;
            });
        }
        catch (Exception ex)
        {
            Logger.Warn("CPU boost: apply command failed.", ex);
            await RunOnUiAsync(() =>
            {
                BoostStatusText = ex.Message;
                BoostWarning = false;
            });
        }
    }

    private async Task RestoreBoostAsync()
    {
        if (_boostRestoreInProgress) return;
        _boostRestoreInProgress = true;

        try
        {
            await RunOnUiAsync(() =>
            {
                BoostStatusText = Loc.T("Restoring the original boost values...");
                BoostWarning = false;
            });
            var result = await CpuPowerManager.RestoreBoostOriginalAsync();
            if (result.Success)
                SceneTuningOverlay.CommitBoost();
            await LoadBoostModesAsync();
            await RunOnUiAsync(() =>
            {
                BoostStatusText = result.Message;
                BoostWarning = false;
            });
        }
        catch (Exception ex)
        {
            Logger.Warn("CPU boost: restore command failed.", ex);
            await RunOnUiAsync(() =>
            {
                BoostStatusText = ex.Message;
                BoostWarning = false;
            });
        }
        finally
        {
            _boostRestoreInProgress = false;
        }
    }

    private async Task RefreshAcerServicesAsync()
    {
        if (_acerServiceRefreshInProgress) return;
        _acerServiceRefreshInProgress = true;

        try
        {
            var state = await Task.Run(AcerServiceManager.GetState);
            await RunOnUiAsync(() =>
            {
                if (state.Error != null)
                {
                    AcerServicesStatusText = state.Services.Count > 0
                        ? Loc.F("{0} Acer service(s) detected", state.Services.Count)
                        : Loc.T("Could not read Acer services.");
                    AcerServicesDetailText = state.Error;
                    CanDisableAcerServices = false;
                    CanRestoreAcerServices = false;
                    return;
                }

                AcerServicesStatusText = state.Services.Count == 0
                    ? Loc.T("No Acer-related services were found.")
                    : Loc.F("{0} Acer service(s) detected", state.Services.Count);

                var details = new List<string>
                {
                    Loc.F("{0} enabled", state.EnabledCount),
                    Loc.F("{0} running", state.RunningCount)
                };
                if (state.BackupExists)
                    details.Add(Loc.T("backup ready"));
                else if (state.EnabledCount == 0 && state.RunningCount == 0)
                    details.Add(Loc.T("already disabled; no Nitrous backup to restore"));

                AcerServicesDetailText = string.Join(" · ", details);

                CanDisableAcerServices = state.CanDisable;
                CanRestoreAcerServices = state.CanRestore;
            });
        }
        catch (Exception ex)
        {
            Logger.Warn("Acer services: refresh failed.", ex);
            await RunOnUiAsync(() =>
            {
                AcerServicesStatusText = Loc.T("Could not read Acer services.");
                AcerServicesDetailText = ex.Message;
                CanDisableAcerServices = false;
                CanRestoreAcerServices = false;
            });
        }
        finally
        {
            _acerServiceRefreshInProgress = false;
        }
    }

    private async Task DisableAcerServicesAsync()
    {
        if (_acerServiceOperationInProgress) return;

        try
        {
            var state = await Task.Run(AcerServiceManager.GetState);
            if (state.Error != null)
            {
                await RunOnUiAsync(() =>
                {
                    AcerServicesStatusText = state.Services.Count > 0
                        ? Loc.F("{0} Acer service(s) detected", state.Services.Count)
                        : Loc.T("Could not read Acer services.");
                    AcerServicesDetailText = state.Error;
                });
                return;
            }

            if (state.Services.Count == 0)
            {
                await RunOnUiAsync(() =>
                {
                    AcerServicesStatusText = Loc.T("No Acer-related services were found.");
                    AcerServicesDetailText = "";
                });
                return;
            }

            var names = string.Join(Environment.NewLine, state.Services.Select(service =>
                $"  • {service.DisplayName} ({service.Name})"));

            if (MessageBox.Show(
                    Loc.F("Stop and disable these Acer services?\n\n{0}\n\nOEM hotkeys, lighting, fan tools, or Acer Care may stop working. Nitrous saves their original start types and can restore them later.", names),
                    Loc.T("Disable Acer services"), MessageBoxButton.YesNo, MessageBoxImage.Warning) !=
                MessageBoxResult.Yes)
                return;

            _acerServiceOperationInProgress = true;
            await RunOnUiAsync(() =>
            {
                AcerServicesStatusText = Loc.T("Stopping and disabling Acer services...");
                AcerServicesDetailText = Loc.T("This can take a few seconds.");
                CanDisableAcerServices = false;
                CanRestoreAcerServices = false;
            });

            var result = await AcerServiceManager.DisableAllAsync();
            await RefreshAcerServicesAsync();
            await RunOnUiAsync(() =>
            {
                AcerServicesStatusText = result.Success
                    ? Loc.T("Acer services disabled.")
                    : Loc.T("Acer service change incomplete.");
                AcerServicesDetailText = result.Message;
            });
        }
        catch (Exception ex)
        {
            Logger.Warn("Acer services: disable command failed.", ex);
            await RefreshAcerServicesAsync();
            await RunOnUiAsync(() =>
            {
                AcerServicesStatusText = Loc.T("Could not disable Acer services.");
                AcerServicesDetailText = ex.Message;
            });
        }
        finally
        {
            _acerServiceOperationInProgress = false;
        }
    }

    private async Task RestoreAcerServicesAsync()
    {
        if (_acerServiceOperationInProgress) return;

        try
        {
            if (MessageBox.Show(
                    Loc.T("Restore the Acer services to the start types and running state saved by Nitrous?"),
                    Loc.T("Restore Acer services"), MessageBoxButton.YesNo, MessageBoxImage.Question) !=
                MessageBoxResult.Yes)
                return;

            _acerServiceOperationInProgress = true;
            await RunOnUiAsync(() =>
            {
                AcerServicesStatusText = Loc.T("Restoring Acer services...");
                AcerServicesDetailText = Loc.T("This can take a few seconds.");
                CanDisableAcerServices = false;
                CanRestoreAcerServices = false;
            });

            var result = await AcerServiceManager.RestoreAllAsync();
            await RefreshAcerServicesAsync();
            await RunOnUiAsync(() =>
            {
                AcerServicesStatusText = result.Success
                    ? Loc.T("Acer services restored.")
                    : Loc.T("Acer service restore incomplete.");
                AcerServicesDetailText = result.Message;
            });
        }
        catch (Exception ex)
        {
            Logger.Warn("Acer services: restore command failed.", ex);
            await RefreshAcerServicesAsync();
            await RunOnUiAsync(() =>
            {
                AcerServicesStatusText = Loc.T("Could not restore Acer services.");
                AcerServicesDetailText = ex.Message;
            });
        }
        finally
        {
            _acerServiceOperationInProgress = false;
        }
    }

    private static string FormatBatteryPower(SystemInfoManager.BatteryPowerTelemetry battery)
    {
        if (battery.PowerOnline && battery.Charging && battery.ChargeRateMw > 500)
            return Loc.F("· {0:0} W", Math.Round(battery.ChargeRateMw / 1000.0, MidpointRounding.AwayFromZero));

        if (!battery.PowerOnline && battery.Discharging && battery.DischargeRateMw > 500)
            return Loc.F("· {0:0} W", Math.Round(battery.DischargeRateMw / 1000.0, MidpointRounding.AwayFromZero));

        return "";
    }

    private async Task ApplyGpuClockManagementAsync()
    {
        try
        {
            var profile = NvidiaGpuManager.TuningProfile();
            if (GpuPowerState.IsAsleep)
            {
                await RunOnUiAsync(() =>
                {
                    ShowSavedGpuOffsetsWhileAsleep();
                    GpuClockStatusText =
                        Loc.T("GPU clock management is on. The GPU is asleep; saved tuning will apply when it wakes.");
                });
                return;
            }

            await _gpuManager.ApplyPowerProfileOcAsync(profile, allowStockReset: true, source: "enable");

            var (ok, core, memory, error) = await Task.Run(() =>
            {
                var read = _gpuManager.TryGetClocks(out var c, out var m, out var readError);
                return (read, c, m, readError);
            });

            await RunOnUiAsync(() =>
            {
                if (ok)
                {
                    SetGpuOffsets(core, memory);
                    GpuClockStatusText =
                        Loc.F("Nitrous manages GPU clocks. {0} is active at {1:+#;-#;0}/{2:+#;-#;0} MHz.", Loc.T(profile.ToString()), core, memory);
                }
                else
                {
                    GpuClockStatusText =
                        Loc.F("GPU clock management is on, but the offsets could not be read ({0}). The GPU may be asleep; Nitrous will retry at the next profile change or watchdog tick.", error);
                }
            });
        }
        catch (Exception ex)
        {
            Logger.Warn("GPU OC: enabling clock management failed.", ex);
            await RunOnUiAsync(() =>
                GpuClockStatusText = Loc.F("GPU clock management is on, but applying the offsets failed: {0}", ex.Message));
        }
    }

    /// <summary>
    /// Re-reads the live P0 offsets. Used after a profile change that happened outside this
    /// window (tray hotkey, auto-switch, AC/DC) and after disabling clock management.
    /// The read is skipped off the GPU page and while the dGPU is in D3, because both would
    /// touch NVAPI without showing the result.
    /// </summary>
    public void RefreshGpuOffsets()
    {
        if (!_gpuTelemetryActive) return;

        if (GpuPowerState.IsAsleep)
        {
            _ = RunOnUiAsync(ShowSavedGpuOffsetsWhileAsleep);
            return;
        }

        _ = Task.Run(() =>
        {
            var read = _gpuManager.TryGetClocks(out var core, out var memory, out var error);
            if (!read)
            {
                Logger.Info($"GPU OC: could not read clocks for the offset display: {error}");
                if (_gpuManager.IsGpuSleeping)
                {
                    _ = RunOnUiAsync(ShowSavedGpuOffsetsWhileAsleep);
                }

                return;
            }

            _ = RunOnUiAsync(() =>
            {
                SetGpuOffsets(core, memory);
            });
        });
    }


    /// <summary>The tuning profile's offsets, shown while the dGPU is asleep because it cannot be read.</summary>
    private void ShowSavedGpuOffsetsWhileAsleep()
    {
        var profile = NvidiaGpuManager.TuningProfile();
        SetGpuOffsets(
            SettingsManager.Get($"GpuCore_{profile}", 0),
            SettingsManager.Get($"GpuMemory_{profile}", 0));
        RefreshSavedGpuTuningText();

        GpuClockStatusText = ManageGpuClocks
            ? Loc.T("The GPU is asleep (D3). Tuning is read-only until it wakes; the saved values apply then.")
            : Loc.T("GPU clock management is off. Nitrous will not write GPU clocks. Current offsets are left as they are.");
        OnPropertyChanged(nameof(GpuAsleepSavedNoticeText));
    }
    private bool ConfirmEnableGpuClockManagement()
    {
        var afterburnerRunning = IsAfterburnerRunning();
        var afterburnerStarts = !afterburnerRunning && IsAfterburnerSetToStart();

        var message = new System.Text.StringBuilder();
        message.AppendLine(Loc.T("Nitrous will own the GPU core and memory clock offsets."));
        message.AppendLine();
        message.AppendLine(Loc.T("Per-profile offsets will be written at startup, profile switches, hotkeys, AC/DC changes, resume, and every 30 seconds."));
        message.AppendLine(Loc.T("A profile set to 0/0 MHz returns the GPU to stock clocks."));
        message.AppendLine(Loc.T("Nitrous writes only P0 clock deltas. It cannot preserve a voltage/frequency curve applied by another tool."));

        if (afterburnerRunning)
        {
            message.AppendLine();
            message.AppendLine(Loc.T("MSI Afterburner is running right now. Two tools writing GPU clocks will fight, and your mV curve may reset."));
            message.AppendLine(Loc.T("Before enabling, set Afterburner's Core and Memory sliders to 0 or close Afterburner."));
        }
        else if (afterburnerStarts)
        {
            message.AppendLine();
            message.AppendLine(Loc.T("MSI Afterburner is set to start with Windows. If it also applies clocks, the two tools will fight and your mV curve may reset."));
        }

        message.AppendLine();
        message.Append(Loc.T("Enable GPU clock management?"));

        return MessageBox.Show(
                   message.ToString(),
                   Loc.T("Nitrous GPU clocks"),
                   MessageBoxButton.YesNo,
                   MessageBoxImage.Warning) == MessageBoxResult.Yes;
    }

    private static bool IsAfterburnerRunning()
    {
        try
        {
            return Process.GetProcessesByName("MSIAfterburner").Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsAfterburnerSetToStart()
    {
        try
        {
            foreach (var hive in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
            {
                using var runKey = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                if (runKey == null) continue;

                foreach (var valueName in runKey.GetValueNames())
                {
                    var command = runKey.GetValue(valueName) as string;
                    if (command != null &&
                        command.Contains("MSIAfterburner", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
        }
        catch
        {
            // Detection is advisory only; never block the toggle on a registry error.
        }

        return false;
    }

    private static Task RunOnUiAsync(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        return dispatcher.InvokeAsync(action).Task;
    }

    private static string FormatGpuName(string name)
    {
        var display = name.Trim();

        if (display.StartsWith("NVIDIA GeForce ", StringComparison.OrdinalIgnoreCase))
            display = "NVIDIA " + display["NVIDIA GeForce ".Length..];
        else if (display.StartsWith("GeForce ", StringComparison.OrdinalIgnoreCase))
            display = display["GeForce ".Length..].TrimStart();

        if (display.EndsWith(" GPU", StringComparison.OrdinalIgnoreCase))
            display = display[..^" GPU".Length].TrimEnd();

        if (string.IsNullOrWhiteSpace(display))
            return Loc.T("NVIDIA GPU");

        if (display.StartsWith("NVIDIA ", StringComparison.OrdinalIgnoreCase))
            return display;

        if (display.StartsWith("RTX ", StringComparison.OrdinalIgnoreCase) ||
            display.StartsWith("GTX ", StringComparison.OrdinalIgnoreCase))
            return "NVIDIA " + display;

        return display;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    /// <summary>
    /// CPU usage from the idle/total delta between polls. Kernel time includes idle, so the total
    /// is kernel + user. Null on the first call, which only records the baseline.
    /// </summary>
    private int? ReadCpuUsage()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return null;

        if (!_haveCpuSample)
        {
            _haveCpuSample = true;
            _cpuIdle = idle;
            _cpuKernel = kernel;
            _cpuUser = user;
            return null;
        }

        var idleDelta = idle - _cpuIdle;
        var total = (kernel - _cpuKernel) + (user - _cpuUser);
        _cpuIdle = idle;
        _cpuKernel = kernel;
        _cpuUser = user;

        if (total == 0) return null;
        return (int)Math.Round(100.0 * ((double)total - idleDelta) / total);
    }

    /// <summary>
    /// Appends one timestamped sample. A zero (the EC could not answer) is kept as "no reading" rather
    /// than drawn at the floor, so a sleeping dGPU does not look like a drop to freezing.
    /// </summary>
    private void AppendHistory(int cpuTemp, int gpuTemp, int cpuRpm, int gpuRpm,
        int? cpuUsage, int? gpuUsage, int gpuClock, double gpuPower, double gpuPowerLimit,
        int cpuClock, double cpuPower)
    {
        if (cpuTemp <= 0 && gpuTemp <= 0) return;

        lock (_historyGate)
        {
            _history.Add(new HistorySample(
                ChartPlotSnapshot.NowHighRes(),
                cpuTemp,
                Math.Max(0, gpuTemp),
                Math.Max(0, cpuRpm),
                Math.Max(0, gpuRpm),
                Math.Max(0, cpuUsage ?? 0),
                Math.Max(0, gpuUsage ?? 0),
                Math.Max(0, gpuClock),
                Math.Max(0, gpuPower),
                Math.Max(0, gpuPowerLimit),
                Math.Max(0, cpuClock),
                Math.Max(0, cpuPower)));

            if (_history.Count > HistoryCapacity) _history.RemoveAt(0);
        }
    }

    /// <summary>
    /// Rebuilds the visible window: overscanned plot snapshots for <see cref="Controls.SmoothTimePlot"/>,
    /// the axis, the stats and the hover metadata. Runs once per poll on the UI thread; the curve
    /// rasterization itself runs off-thread on the CPU.
    /// </summary>
    private void UpdateHistoryChart()
    {
        DateTime end = ChartPlotSnapshot.NowHighRes();
        TimeSpan span = TimeSpan.FromMinutes(_chartSpanMinutes);
        DateTime begin = end - span;
        var overscan = TimeSpan.FromMilliseconds(
            Math.Max(span.TotalMilliseconds * ChartRasterizer.OverscanFraction, 6000.0));
        DateTime overscanBegin = begin - overscan;
        bool showCpu = _showCpuChart;
        bool showGpu = _showGpuChart;

        var visible = new List<HistorySample>(_chartSpanMinutes * 30);
        var drawn = new List<HistorySample>(_chartSpanMinutes * 36);
        HistorySample? leadBeforeOverscan = null;
        int yMin, yMax;

        lock (_historyGate)
        {
            foreach (var sample in _history)
            {
                if (sample.At >= begin)
                    visible.Add(sample);

                if (sample.At >= overscanBegin)
                    drawn.Add(sample);
                else
                    leadBeforeOverscan = sample;
            }

            if (leadBeforeOverscan is { } lead)
                drawn.Insert(0, lead);

            (yMin, yMax) = ChooseRange(visible, showCpu, showGpu);
        }

        var samples = new List<ChartSample>(visible.Count);
        foreach (var sample in visible)
        {
            var x = ChartX(sample.At, begin, span, _thermalWidth);
            samples.Add(new ChartSample(
                x,
                sample.Cpu > 0 ? ChartY(sample.Cpu, yMin, yMax, _thermalHeight) : double.NaN,
                sample.Gpu > 0 ? ChartY(sample.Gpu, yMin, yMax, _thermalHeight) : double.NaN,
                sample.At, sample.Cpu, sample.Gpu));
        }

        var gapMs = ChartGap.TotalMilliseconds;
        var gpuRuns = ChartCurveMath.SplitRuns(
            drawn, static s => ChartPlotSnapshot.ToChartMs(s.At), static s => s.Gpu > 0 ? s.Gpu : null, gapMs);
        var cpuRuns = ChartCurveMath.SplitRuns(
            drawn, static s => ChartPlotSnapshot.ToChartMs(s.At), static s => s.Cpu > 0 ? s.Cpu : null, gapMs);

        var bothShown = showCpu && showGpu;
        var latestMs = drawn.Count > 0 ? ChartPlotSnapshot.ToChartMs(drawn[^1].At) : 0.0;
        var oldestMs = drawn.Count > 0 ? ChartPlotSnapshot.ToChartMs(drawn[0].At) : 0.0;

        ThermalPlotData = new ChartPlotSnapshot
        {
            ContentKey = ThermalPlotContentKey,
            LatestSampleMs = latestMs,
            OldestSampleMs = oldestMs,
            WindowEndMs = ChartPlotSnapshot.ToChartMs(end),
            SpanMs = span.TotalMilliseconds,
            IntervalMs = 2000.0,
            IsNewSample = true,
            Series =
            [
                new ChartSeriesSnapshot
                {
                    ColorSlot = 1,
                    ScaleGroup = 0,
                    Runs = gpuRuns,
                    Min = yMin,
                    Max = yMax,
                    FillOpacity = bothShown ? 0.08 : 0.20,
                    Visible = showGpu,
                    ContentKey = 11UL,
                    GeometryHash = ComputeRunsHash(gpuRuns)
                },
                new ChartSeriesSnapshot
                {
                    ColorSlot = 0,
                    ScaleGroup = 0,
                    Runs = cpuRuns,
                    Min = yMin,
                    Max = yMax,
                    FillOpacity = bothShown ? 0.14 : 0.20,
                    Visible = showCpu,
                    ContentKey = 10UL,
                    GeometryHash = ComputeRunsHash(cpuRuns)
                }
            ]
        };

        ChartSamples = samples;
        UpdateSparks(visible);

        ChartAxisTop = TemperatureDisplay.Axis(yMax);
        ChartAxisMid = TemperatureDisplay.Axis((int)Math.Round((yMin + yMax) / 2.0));
        ChartAxisBottom = TemperatureDisplay.Axis(yMin);

        ChartTimeLeft = Loc.F("-{0}m", _chartSpanMinutes);
        ChartTimeMid = FormatChartTimeMid(_chartSpanMinutes);

        (CpuHistoryStatsText, GpuHistoryStatsText, AuxHistoryStatsText) =
            FormatStats(visible, showCpu, showGpu);

        if (_gpuTelemetryActive) UpdateGpuPowerChart(end);
        if (_cpuTelemetryActive) UpdateCpuClockChart(end);
    }

    /// <summary>
    /// Rebuilds the GPU page's power plot snapshot. Only runs while that page is open: power is
    /// polled there and nowhere else, so a closed page is a gap rather than a zero.
    /// </summary>
    private void UpdateGpuPowerChart(DateTime end)
    {
        TimeSpan span = TimeSpan.FromMinutes(_gpuChartSpanMinutes);
        DateTime begin = end - span;
        var overscan = TimeSpan.FromMilliseconds(
            Math.Max(span.TotalMilliseconds * ChartRasterizer.OverscanFraction, 6000.0));
        DateTime overscanBegin = begin - overscan;

        var samples = new List<HistorySample>(_gpuChartSpanMinutes * 30);
        var drawn = new List<HistorySample>(_gpuChartSpanMinutes * 36);
        HistorySample? leadBeforeOverscan = null;
        lock (_historyGate)
        {
            foreach (var sample in _history)
            {
                if (sample.GpuPower <= 0) continue;

                if (sample.At >= begin)
                    samples.Add(sample);

                if (sample.At >= overscanBegin)
                    drawn.Add(sample);
                else
                    leadBeforeOverscan = sample;
            }
        }

        if (leadBeforeOverscan is { } lead)
            drawn.Insert(0, lead);

        var limit = samples.Count > 0 ? samples[^1].GpuPowerLimit : 0;
        var maxDraw = 0.0;
        foreach (var sample in samples)
            maxDraw = Math.Max(maxDraw, sample.GpuPower);

        var yMax = Math.Max(20.0, Math.Ceiling(Math.Max(limit, maxDraw * 1.05) / 10.0) * 10.0);

        var points = new List<GpuPowerPoint>(samples.Count);
        foreach (var sample in samples)
            points.Add(new GpuPowerPoint(
                ChartX(sample.At, begin, span, _gpuChartWidth),
                PowerY(sample.GpuPower, yMax, _gpuChartHeight),
                sample.At,
                sample.GpuPower));

        var powerRuns = ChartCurveMath.SplitRuns(
            drawn, static s => ChartPlotSnapshot.ToChartMs(s.At), static s => s.GpuPower > 0 ? s.GpuPower : null, ChartGap.TotalMilliseconds);
        var latestMs = drawn.Count > 0 ? ChartPlotSnapshot.ToChartMs(drawn[^1].At) : 0.0;
        var oldestMs = drawn.Count > 0 ? ChartPlotSnapshot.ToChartMs(drawn[0].At) : 0.0;

        GpuPowerPlotData = new ChartPlotSnapshot
        {
            ContentKey = GpuPowerPlotContentKey,
            LatestSampleMs = latestMs,
            OldestSampleMs = oldestMs,
            WindowEndMs = ChartPlotSnapshot.ToChartMs(end),
            SpanMs = span.TotalMilliseconds,
            IntervalMs = 2000.0,
            IsNewSample = true,
            ReferenceValue = limit > 0 ? limit : null,
            ReferenceScaleGroup = 0,
            Series =
            [
                new ChartSeriesSnapshot
                {
                    ColorSlot = 0,
                    ScaleGroup = 0,
                    Runs = powerRuns,
                    Min = 0.0,
                    Max = yMax,
                    FillOpacity = 0.24,
                    Visible = true,
                    ContentKey = 20UL,
                    GeometryHash = ComputeRunsHash(powerRuns)
                }
            ]
        };

        GpuPowerSamples = points;
        HasGpuPowerLimit = limit > 0;
        // Keep the 1 px dashed line inside the plot when the limit is the top of the scale.
        GpuPowerLimitY = limit > 0
            ? Math.Clamp(PowerY(limit, yMax, _gpuChartHeight), 0.5, _gpuChartHeight - 0.5)
            : _gpuChartHeight;

        GpuChartTimeLeft = Loc.F("-{0}m", _gpuChartSpanMinutes);
        GpuChartTimeMid = FormatChartTimeMid(_gpuChartSpanMinutes);
    }

    /// <summary>
    /// Rebuilds the Processor clock + package power plot snapshot. Recorded only while the SILICON
    /// page is open, so time spent elsewhere is a gap; samples with no clock start a new figure.
    /// </summary>
    private void UpdateCpuClockChart(DateTime end)
    {
        if (!DeepCpuTelemetry) return;

        TimeSpan span = TimeSpan.FromMinutes(_cpuChartSpanMinutes);
        DateTime begin = end - span;
        var overscan = TimeSpan.FromMilliseconds(
            Math.Max(span.TotalMilliseconds * ChartRasterizer.OverscanFraction, 6000.0));
        DateTime overscanBegin = begin - overscan;

        var samples = new List<HistorySample>(_cpuChartSpanMinutes * 30);
        var drawn = new List<HistorySample>(_cpuChartSpanMinutes * 36);
        HistorySample? leadBeforeOverscan = null;
        lock (_historyGate)
        {
            foreach (var sample in _history)
            {
                if (sample.CpuClock <= 0 && sample.CpuPower <= 0) continue;

                if (sample.At >= begin)
                    samples.Add(sample);

                if (sample.At >= overscanBegin)
                    drawn.Add(sample);
                else
                    leadBeforeOverscan = sample;
            }
        }

        if (leadBeforeOverscan is { } lead)
            drawn.Insert(0, lead);

        var peak = 1000.0;
        foreach (var sample in samples) peak = Math.Max(peak, sample.CpuClock);
        var yMax = Math.Ceiling(peak * 1.05 / 250.0) * 250.0;

        var powerPeak = 0.0;
        foreach (var sample in samples) powerPeak = Math.Max(powerPeak, sample.CpuPower);
        var powerYMax = Math.Max(20.0, Math.Ceiling(powerPeak * 1.15 / 10.0) * 10.0);

        var gapMs = ChartGap.TotalMilliseconds;
        var clockRuns = ChartCurveMath.SplitRuns(
            drawn, static s => ChartPlotSnapshot.ToChartMs(s.At), static s => s.CpuClock > 0 ? s.CpuClock : null, gapMs);
        var powerRuns = ChartCurveMath.SplitRuns(
            drawn, static s => ChartPlotSnapshot.ToChartMs(s.At), static s => s.CpuPower > 0 ? s.CpuPower : null, gapMs);

        var latestMs = drawn.Count > 0 ? ChartPlotSnapshot.ToChartMs(drawn[^1].At) : 0.0;
        var oldestMs = drawn.Count > 0 ? ChartPlotSnapshot.ToChartMs(drawn[0].At) : 0.0;

        CpuClockPlotData = new ChartPlotSnapshot
        {
            ContentKey = CpuClockPlotContentKey,
            LatestSampleMs = latestMs,
            OldestSampleMs = oldestMs,
            WindowEndMs = ChartPlotSnapshot.ToChartMs(end),
            SpanMs = span.TotalMilliseconds,
            IntervalMs = 2000.0,
            IsNewSample = true,
            Series =
            [
                new ChartSeriesSnapshot
                {
                    ColorSlot = 0,
                    ScaleGroup = 0,
                    Runs = clockRuns,
                    Min = 0.0,
                    Max = yMax,
                    FillOpacity = 0.24,
                    Visible = true,
                    ContentKey = 30UL,
                    GeometryHash = ComputeRunsHash(clockRuns)
                },
                new ChartSeriesSnapshot
                {
                    ColorSlot = 1,
                    ScaleGroup = 1,
                    Runs = powerRuns,
                    Min = 0.0,
                    Max = powerYMax,
                    FillOpacity = 0.0,
                    Visible = true,
                    ContentKey = 31UL,
                    GeometryHash = ComputeRunsHash(powerRuns)
                }
            ]
        };

        var points = new List<CpuClockPoint>(samples.Count);
        foreach (var sample in samples)
        {
            if (sample.CpuClock <= 0) continue;
            points.Add(new CpuClockPoint(
                ChartX(sample.At, begin, span, _cpuChartWidth),
                ClockY(sample.CpuClock, yMax, _cpuChartHeight),
                sample.At, sample.CpuClock, sample.CpuUsage, sample.Cpu, sample.CpuPower));
        }
        CpuClockSamples = points;

        CpuChartTimeLeft = Loc.F("-{0}m", _cpuChartSpanMinutes);
        CpuChartTimeMid = FormatChartTimeMid(_cpuChartSpanMinutes);
    }

    private static string FormatChartTimeMid(int spanMinutes)
    {
        var half = spanMinutes / 2.0;
        if (half < 1.0)
            return Loc.F("-{0} s", (int)Math.Round(half * 60.0));
        return half % 1 == 0
            ? Loc.F("-{0:0}m", half)
            : Loc.F("-{0}:{1:00}", (int)half, (int)((half % 1) * 60));
    }

    private static ulong ComputeRunsHash(ChartSamplePoint[][] runs)
    {
        ulong hash = (ulong)runs.Length;
        for (var i = 0; i < runs.Length; i++)
        {
            var run = runs[i];
            if (run.Length == 0) continue;
            var first = run[0];
            var mid = run[run.Length / 2];
            var last = run[^1];
            hash = ChartPlotSnapshot.CombineHash(
                hash,
                (ulong)run.Length,
                (ulong)BitConverter.DoubleToInt64Bits(first.TimeMs),
                (ulong)BitConverter.DoubleToInt64Bits(first.Value),
                (ulong)BitConverter.DoubleToInt64Bits(mid.Value),
                (ulong)BitConverter.DoubleToInt64Bits(last.TimeMs),
                (ulong)BitConverter.DoubleToInt64Bits(last.Value));
        }
        return hash;
    }

    private static double ClockY(int mhz, double yMax, double height) =>
        Math.Clamp((yMax - mhz) / yMax, 0, 1) * height;

    private static double PowerY(double watts, double yMax, double height = ChartHeight) =>
        Math.Clamp((yMax - watts) / yMax, 0, 1) * height;

    /// <summary>
    /// A shared, readable range: at least 20 degrees tall, rounded to fives, so the lines use the plot
    /// without turning two degrees of drift into a mountain range.
    /// </summary>
    private static (int Min, int Max) ChooseRange(List<HistorySample> samples, bool cpu, bool gpu)
    {
        var lo = int.MaxValue;
        var hi = int.MinValue;

        foreach (var sample in samples)
        {
            if (cpu && sample.Cpu > 0)
            {
                lo = Math.Min(lo, sample.Cpu);
                hi = Math.Max(hi, sample.Cpu);
            }

            if (gpu && sample.Gpu > 0)
            {
                lo = Math.Min(lo, sample.Gpu);
                hi = Math.Max(hi, sample.Gpu);
            }
        }

        if (lo == int.MaxValue) return (20, 100);

        if (hi - lo < 20)
        {
            // Centre the short range on the data, then anchor a clean 20-degree window to it.
            var mid = (lo + hi) / 2.0;
            lo = (int)(Math.Floor((mid - 10) / 5.0) * 5);
            hi = lo + 20;
        }
        else
        {
            lo = (int)(Math.Floor(lo / 5.0) * 5);
            hi = (int)(Math.Ceiling(hi / 5.0) * 5);
        }

        lo = Math.Max(0, lo);
        hi = Math.Min(115, hi);
        if (hi - lo < 20) lo = Math.Max(0, hi - 20);

        return (lo, hi);
    }

    private static double ChartX(DateTime at, DateTime begin, TimeSpan span, double width = ChartWidth) =>
        Math.Clamp((at - begin).TotalSeconds / span.TotalSeconds, 0, 1) * width;

    private static double ChartY(int value, int yMin, int yMax, double height = ChartHeight) =>
        Math.Clamp((yMax - value) / (double)(yMax - yMin), 0, 1) * height;

    private static (string Cpu, string Gpu, string Aux) FormatStats(
        List<HistorySample> samples, bool showCpu, bool showGpu)
    {
        var cpu = showCpu ? Range(samples, cpu: true) : "-";
        var gpu = showGpu ? Range(samples, cpu: false) : "-";

        var cpuRpm = 0;
        var gpuRpm = 0;
        var cpuLoad = 0;
        var gpuLoad = 0;

        foreach (var sample in samples)
        {
            cpuRpm = Math.Max(cpuRpm, sample.CpuRpm);
            gpuRpm = Math.Max(gpuRpm, sample.GpuRpm);
            cpuLoad = Math.Max(cpuLoad, sample.CpuUsage);
            gpuLoad = Math.Max(gpuLoad, sample.GpuUsage);
        }

        var aux = new List<string>(2);
        if (cpuRpm > 0) aux.Add(gpuRpm > 0 ? Loc.F("Fans {0}/{1} RPM", cpuRpm, gpuRpm) : Loc.F("Fans {0} RPM", cpuRpm));
        if (cpuLoad > 0) aux.Add(gpuLoad > 0 ? Loc.F("Load {0}/{1}%", cpuLoad, gpuLoad) : Loc.F("Load {0}%", cpuLoad));

        return (Loc.F("CPU {0}", cpu), Loc.F("GPU {0}", gpu), string.Join(" \u00b7 ", aux));
    }

    private static string Range(List<HistorySample> samples, bool cpu)
    {
        var lo = int.MaxValue;
        var hi = int.MinValue;
        long total = 0;
        var count = 0;

        foreach (var sample in samples)
        {
            var value = cpu ? sample.Cpu : sample.Gpu;
            if (value <= 0) continue;

            lo = Math.Min(lo, value);
            hi = Math.Max(hi, value);
            total += value;
            count++;
        }

        return count == 0
            ? "--"
            : Loc.F("{0}\u2013{1} \u00b7 avg {2} {3}", TemperatureDisplay.Convert(lo), TemperatureDisplay.Convert(hi), TemperatureDisplay.Convert((int)Math.Round((double)total / count)), TemperatureDisplay.Unit);
    }

    private void StartTelemetryPolling()
    {
        StopTelemetryPolling();
        _pollingCts = new CancellationTokenSource();
        var token = _pollingCts.Token;

        Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));

            try
            {
                while (!token.IsCancellationRequested)
                {
                    if (!_telemetryEnabled)
                    {
                        await timer.WaitForNextTickAsync(token);
                        continue;
                    }

                    try
                    {
                        var wmiTask = Task.Run(() => AcerWmiManager.GetSystemTelemetry(), token);
                        var batteryTask = Task.Run(() => SystemInfoManager.GetBatteryPowerTelemetry(), token);
                        var gpuAsleep = GpuPowerState.IsAsleep;

                        Task<NvidiaGpuManager.GpuTelemetry>? smiTask = null;
                        if (!gpuAsleep && DeepGpuTelemetry && _gpuTelemetryActive)
                        {
                            smiTask = _gpuManager.GetNvmlTelemetryAsync(token);
                            await Task.WhenAll(wmiTask, batteryTask, smiTask);
                        }
                        else
                        {
                            await Task.WhenAll(wmiTask, batteryTask);
                        }

                        var telemetry = await wmiTask;
                        var battery = await batteryTask;
                        var smi = smiTask != null ? await smiTask : null;
                        gpuAsleep = gpuAsleep || _gpuManager.IsGpuSleeping;
                        var cpuUsage = ReadCpuUsage();
                        var cpuClock = 0;
                        double cpuPower = 0;
                        if (DeepCpuTelemetry && _cpuTelemetryActive)
                        {
                            if (_cpuClock.TryRead(out var cpuMhz))
                                cpuClock = (int)Math.Round(cpuMhz);
                            if (_cpuPowerSampler.TrySample(out var watts))
                                cpuPower = watts;
                        }
                        else
                        {
                            _cpuPowerSampler.Reset();
                        }
                        _telemetryErrorLogged = false;

                        // The EC reports 0 for the dGPU on some models, and while it sits in a low
                        // power state. Prefer whatever the driver already answered this tick, and
                        // only ask NVML for a second reading when it was not polled at all - the
                        // earlier order meant an enabled Deep GPU Telemetry suppressed the fallback
                        // it was meant to feed, leaving the dashboard on "-- C".
                        var driverGpuTemp = smi is { HasData: true, CoreTemp: > 0 } ? smi.CoreTemp : 0;
                        if (smiTask == null && DeepGpuTelemetry && !gpuAsleep &&
                            telemetry.GpuTemp == 0 && GpuPowerState.IsAwake)
                        {
                            var fallback = await _gpuManager.GetNvmlTelemetryAsync(token);
                            if (fallback is { HasData: true, CoreTemp: > 0 })
                                driverGpuTemp = fallback.CoreTemp;
                        }

                        // Only meaningful when the EC is answering at all: an unelevated or failed
                        // read returns 0 for the CPU too, and that is not this model`s quirk.
                        if (telemetry.GpuTemp == 0 && telemetry.CpuTemp > 0 && driverGpuTemp > 0 &&
                            !_gpuTempFromDriverLogged)
                        {
                            // One line per session: if this model always needs it, the number is
                            // coming from the driver and a diagnostics bundle should say so.
                            _gpuTempFromDriverLogged = true;
                            Logger.Info($"GPU temp: the EC reports 0; using the driver's {driverGpuTemp} C.");
                        }

                        var chartCpuTemp = telemetry.CpuTemp;
                        var chartGpuTemp = telemetry.GpuTemp > 0 ? telemetry.GpuTemp : driverGpuTemp;
                        AppendHistory(chartCpuTemp, chartGpuTemp, telemetry.CpuRpm, telemetry.GpuRpm,
                            cpuUsage, smi is { HasData: true } ? smi.GpuLoad : null,
                            smi is { HasData: true } ? smi.CurrentCoreClock : 0,
                            smi is { HasData: true } ? smi.PowerDrawW : 0,
                            smi is { HasData: true } ? smi.EnforcedPowerLimitW : 0,
                            cpuClock, cpuPower);

                        if (smi != null && !smi.HasData && DeepGpuTelemetry)
                        {
                            if (gpuAsleep)
                            {
                                // Expected on battery: the device is in D3 and Nitrous does not
                                // wake it to read sensors. This is not a driver failure.
                                _deepTelemetryFailures = 0;
                            }
                            else if (++_deepTelemetryFailures >= 3)
                            {
                                // The device is powered but NVML still returns nothing (for
                                // example a driver whose power sensors stopped working after a
                                // resume). Stop polling and say so.
                                _deepTelemetryFailures = 0;
                                _ = RunOnUiAsync(() =>
                                {
                                    if (!DeepGpuTelemetry) return;

                                    DeepGpuTelemetry = false;
                                    GpuClockStatusText =
                                        Loc.T("The GPU is powered but NVML stopped returning data. Deep GPU Telemetry was turned off automatically.");
                                    Logger.Info("GPU telemetry: dGPU is awake but NVML returned no data; telemetry turned off automatically.");
                                });
                            }
                        }
                        else
                        {
                            _deepTelemetryFailures = 0;
                        }

                        _ = System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
                        {
                            LastSampleAt = DateTime.Now;
                            PowerPillWattsText = FormatBatteryPower(battery);

                            CpuTempText = TemperatureDisplay.Reading(telemetry.CpuTemp);
                            CpuRpmText = telemetry.CpuRpm > 0 ? Loc.F("{0} RPM", telemetry.CpuRpm) : Loc.T("-- RPM");
                            LiveCpuTempC = telemetry.CpuTemp;
                            LiveCpuRpm = telemetry.CpuRpm;
                            CpuUsageText = cpuUsage is { } usage ? Loc.F("{0}%", usage) : Loc.T("--%");
                            CpuClockText = cpuClock > 0 ? Loc.F("{0:0.00} GHz", cpuClock / 1000.0) : Loc.T("-- GHz");
                            CpuPowerText = cpuPower > 0 ? Loc.F("{0:0.0} W", cpuPower) : Loc.T("-- W");
                            CpuTempColor = telemetry.CpuTemp > 85 ? ThemeManager.DangerHex : ThemeManager.TextPrimaryHex;
                            CpuArcPercent = Math.Clamp(telemetry.CpuTemp, 0, 100);
                            CpuTempValueText = telemetry.CpuTemp > 0
                                ? TemperatureDisplay.Convert(telemetry.CpuTemp).ToString()
                                : "--";
                            TemperatureUnitText = TemperatureDisplay.Unit;
                            CpuFanPercent = FanPercent(telemetry.CpuRpm);

                            var gpuTemp = chartGpuTemp;
                            GpuTempText = TemperatureDisplay.Reading(gpuTemp);
                            GpuRpmText = telemetry.GpuRpm > 0 ? Loc.F("{0} RPM", telemetry.GpuRpm) : Loc.T("-- RPM");
                            LiveGpuTempC = gpuTemp;
                            LiveGpuRpm = telemetry.GpuRpm;
                            GpuUsageText = smi is { HasData: true } ? Loc.F("{0}%", smi.GpuLoad) : Loc.T("--%");
                            GpuTempColor = gpuTemp > 85 ? ThemeManager.DangerHex : ThemeManager.TextPrimaryHex;
                            GpuArcPercent = Math.Clamp(gpuTemp, 0, 100);
                            GpuTempValueText = gpuTemp > 0 ? TemperatureDisplay.Convert(gpuTemp).ToString() : "--";
                            GpuFanPercent = FanPercent(telemetry.GpuRpm);

                            UpdateHistoryChart();

                            if (DeepCpuTelemetry && _cpuTelemetryActive && !_cpuClock.Supported)
                                SetCpuClockNotice(Loc.T("Windows is not reporting an effective clock on this machine."));

                            GpuAsleep = gpuAsleep;
                            GpuStateText = smi is { HasData: true } state
                                ? Loc.F("{0} · awake", state.PState)
                                : gpuAsleep ? Loc.T("Asleep · D3")
                                : DeepGpuTelemetry ? Loc.T("Waiting for the driver")
                                : Loc.T("Deep GPU telemetry is off");

                            if (smi is { HasData: true } gpuData)
                            {
                                GpuNameText = FormatGpuName(gpuData.Name);
                                GpuArchText = gpuData.Architecture;

                                GpuLoadText = Loc.F("{0}%", gpuData.GpuLoad);
                                GpuLoadPercent = Math.Clamp(gpuData.GpuLoad, 0, 100);
                                GpuLoadColor = gpuData.GpuLoad >= 95 ? ThemeManager.DangerHex : (gpuData.GpuLoad >= 80 ? ThemeManager.WarnHex : ThemeManager.TextPrimaryHex);

                                var target = GpuThermalTargetNow > 0
                                    ? GpuThermalTargetNow
                                    : GpuThermalMaximum > 0 ? GpuThermalMaximum : 87;
                                GpuTempMeterText = Loc.F("{0} / {1} {2}", TemperatureDisplay.Convert(gpuData.CoreTemp), TemperatureDisplay.Convert(target), TemperatureDisplay.Unit);
                                GpuTempPercent = Math.Clamp(100.0 * gpuData.CoreTemp / target, 0, 100);

                                GpuVramShortText = gpuData.VramTotalMb > 0
                                    ? Loc.F("{0:0.0} / {1:0.0} GB", gpuData.VramUsedMb / 1024.0, gpuData.VramTotalMb / 1024.0)
                                    : "--";
                                GpuVramPercent = gpuData.VramTotalMb > 0
                                    ? Math.Clamp(100.0 * gpuData.VramUsedMb / gpuData.VramTotalMb, 0, 100)
                                    : 0;

                                GpuDeepTempColor = gpuData.CoreTemp >= 85 ? ThemeManager.DangerHex : (gpuData.CoreTemp >= 78 ? ThemeManager.WarnHex : ThemeManager.TextPrimaryHex);

                                GpuPStateText = gpuData.PState;
                                GpuCoreClockText = Loc.F("{0} MHz", gpuData.CurrentCoreClock);
                                GpuMemClockText = Loc.F("{0} MHz", gpuData.CurrentMemoryClock);

                                GpuPowerValueText = Loc.F("{0:0.0} W", gpuData.PowerDrawW);
                                GpuPowerLimitText = gpuData.EnforcedPowerLimitW > 0 ? Loc.F("/ {0:0} W", gpuData.EnforcedPowerLimitW) : "";
                                var chargerLimited = ChargerLimitsDevice(
                                    System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus ==
                                    System.Windows.Forms.PowerLineStatus.Online,
                                    AcerCapabilitiesProvider.CachedAdapterStatus,
                                    gpuData.EnforcedPowerLimitW,
                                    gpuData.MaxPowerLimitW);
                                GpuPowerFooterText = gpuData.EnforcedPowerLimitW > 0
                                    ? chargerLimited
                                        ? Loc.F("{0:0} W enforced · charger limited", gpuData.EnforcedPowerLimitW)
                                        : gpuData.MaxPowerLimitW > 0
                                            ? Loc.F("{0:0} W enforced · {1:0} W max", gpuData.EnforcedPowerLimitW, gpuData.MaxPowerLimitW)
                                            : Loc.F("{0:0} W enforced", gpuData.EnforcedPowerLimitW)
                                    : "";
                                GpuChargerLimited = gpuData.EnforcedPowerLimitW > 0 && chargerLimited;
                            }
                            else
                            {
                                // No NVML data. The GPU is either in D3 (expected, and Nitrous
                                // deliberately does not wake it) or NVML is not reporting yet.
                                GpuLoadText = "--";
                                GpuLoadPercent = 0;
                                GpuVramShortText = "--";
                                GpuVramPercent = 0;
                                GpuTempMeterText = "--";
                                GpuTempPercent = 0;
                                GpuPStateText = gpuAsleep ? Loc.T("Asleep") : "--";
                                GpuCoreClockText = Loc.T("-- MHz");
                                GpuMemClockText = Loc.T("-- MHz");
                                GpuPowerValueText = Loc.T("-- W");
                                GpuPowerLimitText = "";
                                GpuPowerFooterText = "";
                                GpuChargerLimited = false;
                            }
                        }, System.Windows.Threading.DispatcherPriority.Background);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        if (!_telemetryErrorLogged)
                        {
                            Logger.Warn("Telemetry: poll failed; will retry.", ex);
                            _telemetryErrorLogged = true;
                        }
                    }

                    await timer.WaitForNextTickAsync(token);
                }
            }
            catch (OperationCanceledException) { }
        }, token);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        StopTelemetryPolling();

        // Persist the last slider position even if the window is closed before the 250 ms
        // debounce elapses - but only while Custom is still the mode it was staged in.
        if (IsCustomFanEnabled && !FansLocked && !IsCurveModeEnabled) _fanDebouncer.Flush();
        else _fanDebouncer.Cancel();
        _fanDebouncer.Dispose();
        _gpuManager.Dispose();
        _cpuClock.Dispose();
    }
}
