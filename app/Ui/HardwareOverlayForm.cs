using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Nitrous.Diagnostics;
using Nitrous.Enums;
using Nitrous.Helpers;
using Nitrous.Localization;
using Nitrous.Managers;

namespace Nitrous.Ui;

/// <summary>
/// Click-through, top-most hardware monitoring HUD hosted in the tray process.
/// Renders into a single persistent 32 bpp premultiplied DIB section via UpdateLayeredWindow,
/// skipping redraws whenever the formatted readings and style signature are unchanged.
/// </summary>
internal sealed class HardwareOverlayForm : Form
{
    private const byte AC_SRC_OVER = 0x00;
    private const byte AC_SRC_ALPHA = 0x01;
    private const int ULW_ALPHA = 0x00000002;
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    private const int MDT_EFFECTIVE_DPI = 0;
    private const int WS_EX_TOPMOST = 0x00000008;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;

    private LayeredSurface? _surface;
    private RenderCache? _cache;
    private Bitmap? _measureBitmap;
    private Graphics? _measureGraphics;

    private readonly List<MetricEntry> _entries = new(16);
    private readonly List<HorizontalGroup> _groups = new(4);
    private readonly List<HorizontalGroup> _groupPool = new(6);
    private readonly StringBuilder _signatureBuilder = new(256);

    private string _lastSignature = string.Empty;
    private DateTime _lastTopmostRaise = DateTime.MinValue;
    private bool _forceLayout = true;
    private bool _updateFailed;

    private bool _hasResolvedStyle;
    private OverlayThemeMode _resolvedThemeMode;
    private int _resolvedOpacityPercent;
    private string _resolvedFontChoice = string.Empty;
    private OverlayPalette _resolvedPalette;
    private string _resolvedLabelFont = string.Empty;
    private string _resolvedValueFont = string.Empty;

    private readonly record struct MetricEntry(
        string Group,
        string Label,
        string Value,
        int ValueArgb,
        int GroupArgb,
        int MeterPercent);

    private sealed class HorizontalGroup
    {
        public string Name = string.Empty;
        public int AccentArgb;
        public readonly List<MetricEntry> Items = new(6);
    }

    public HardwareOverlayForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        Size = new Size(1, 1);
        SetStyle(ControlStyles.Opaque | ControlStyles.UserPaint | ControlStyles.Selectable, false);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOPMOST;
            cp.ExStyle |= 0x00080000; // WS_EX_LAYERED
            cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
            cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
            cp.ExStyle |= 0x00000020; // WS_EX_TRANSPARENT
            return cp;
        }
    }

    public void RefreshStyle() => _hasResolvedStyle = false;

    public void InvalidateLayout()
    {
        _forceLayout = true;
        _hasResolvedStyle = false;
        _lastSignature = string.Empty;
    }

    public void UpdateTelemetry(in OverlayTelemetrySnapshot snapshot, in MonitorOverlayConfig config)
    {
        if (IsDisposed) return;

        try
        {
            _ = Handle;

            var screens = Screen.AllScreens;
            var screen = Screen.PrimaryScreen ?? (screens.Length > 0 ? screens[0] : null);
            if (screen is null) return;

            var dpi = GetMonitorDpi(screen);
            var scale = (dpi / 96f) * (config.SizePercent / 100f);
            ResolveStyle(in config, out var palette, out var labelFont, out var valueFont);

            BuildEntries(in snapshot, in config, in palette, _entries);
            var signature = BuildSignature(in config, in palette, labelFont, valueFont, dpi, screen.WorkingArea, _entries);

            if (!_forceLayout && string.Equals(signature, _lastSignature, StringComparison.Ordinal))
            {
                if (!Visible)
                {
                    Show();
                    RaiseToTop(force: true);
                }
                return;
            }

            EnsureMeasureGraphics();
            var cache = EnsureCache(labelFont, valueFont, scale, palette, config.Design, config.Layout);

            var measured = MeasureSize(_measureGraphics!, cache, config.Design, config.Layout, scale, _entries, _groups, _groupPool);
            var maxWidth = Math.Max(120, (int)Math.Floor(screen.WorkingArea.Width * 0.92));
            var width = Math.Min(maxWidth, QuantizeWidth(measured.Width));
            var height = Math.Max(16, measured.Height);

            var location = ComputePosition(screen.WorkingArea, width, height, config.Position, scale);
            var sizeChanged = _surface is null || _surface.Width != width || _surface.Height != height;

            if (sizeChanged)
            {
                _surface?.Dispose();
                _surface = null;
                _surface = LayeredSurface.Create(width, height);
                Size = new Size(width, height);
            }

            DrawOverlay(_surface!.Graphics, width, height, cache, config.Design, config.Layout, scale, _entries, _groups);

            if (!Visible)
                Show();

            PresentLayered(_surface, location);
            RaiseToTop(force: _forceLayout || sizeChanged);

            _lastSignature = signature;
            _forceLayout = false;
        }
        catch (Exception ex)
        {
            Logger.Warn("Overlay: render update failed.", ex);
        }
    }

    private void ResolveStyle(
        in MonitorOverlayConfig config,
        out OverlayPalette palette,
        out string labelFont,
        out string valueFont)
    {
        if (!_hasResolvedStyle ||
            _resolvedThemeMode != config.ThemeMode ||
            _resolvedOpacityPercent != config.OpacityPercent ||
            !string.Equals(_resolvedFontChoice, config.FontChoice, StringComparison.OrdinalIgnoreCase))
        {
            _resolvedPalette = MonitorOverlayPreferences.ResolveThemePalette(config.ThemeMode, config.OpacityPercent);
            (_resolvedLabelFont, _resolvedValueFont) = MonitorOverlayPreferences.ResolveFontFamilies(config.FontChoice);
            _resolvedThemeMode = config.ThemeMode;
            _resolvedOpacityPercent = config.OpacityPercent;
            _resolvedFontChoice = config.FontChoice;
            _hasResolvedStyle = true;
        }

        palette = _resolvedPalette;
        labelFont = _resolvedLabelFont;
        valueFont = _resolvedValueFont;
    }

    internal readonly record struct OverlayPreviewRender(
        Bitmap Bitmap,
        int LogicalWidth,
        int LogicalHeight,
        OverlayPalette Palette) : IDisposable
    {
        public void Dispose() => Bitmap.Dispose();
    }

    /// <summary>
    /// Representative gaming sample covering all 18 overlay metrics, with CPU temperature (82°C)
    /// and GPU load (81%) above the warning thresholds so thermal colour alerts visibly respond.
    /// </summary>
    internal static OverlayTelemetrySnapshot CreatePreviewSnapshot(PowerProfile profile = PowerProfile.Performance) => new(
        CpuTemp: 82,
        CpuLoad: 38,
        CpuClockMhz: 4450,
        CpuRpm: 2950,
        GpuTemp: 68,
        GpuLoad: 81,
        GpuClockMhz: 2145,
        GpuPowerW: 84.5,
        GpuVramUsedMb: 5530,
        GpuVramTotalMb: 8192,
        GpuRpm: 2700,
        GpuAsleep: false,
        RamUsedGb: 14.2,
        RamTotalGb: 32.0,
        RamPercent: 44,
        BatteryPercent: 88,
        BatteryOnline: true,
        HasBattery: true,
        Profile: profile,
        FrameRate: new FrameRateSnapshot(144, 6.94, 138, 102, 78));

    /// <summary>
    /// Renders an offscreen preview using the live overlay's exact layout, fonts, palette, and
    /// GDI+ drawing pipeline, returning the bitmap alongside its logical DIP size and palette.
    /// </summary>
    internal static OverlayPreviewRender RenderPreviewResult(
        in MonitorOverlayConfig config,
        float scale = 2f,
        OverlayTelemetrySnapshot? snapshot = null)
    {
        var clampedScale = Math.Clamp(scale, 1f, 4f);
        var sample = snapshot ?? CreatePreviewSnapshot();

        var effectiveScale = clampedScale * (config.SizePercent / 100f);
        var palette = MonitorOverlayPreferences.ResolveThemePalette(config.ThemeMode, config.OpacityPercent);
        var (labelFont, valueFont) = MonitorOverlayPreferences.ResolveFontFamilies(config.FontChoice);

        var entries = new List<MetricEntry>(16);
        var groups = new List<HorizontalGroup>(4);
        BuildEntries(in sample, in config, in palette, entries);

        using var cache = new RenderCache(labelFont, valueFont, effectiveScale, palette, config.Design, config.Layout);
        using var scratch = new Bitmap(1, 1, PixelFormat.Format32bppPArgb);
        using var measureG = Graphics.FromImage(scratch);
        ConfigureGraphics(measureG);

        var measured = MeasureSize(measureG, cache, config.Design, config.Layout, effectiveScale, entries, groups);
        var bitmap = new Bitmap(Math.Max(16, measured.Width), Math.Max(16, measured.Height), PixelFormat.Format32bppPArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            ConfigureGraphics(graphics);
            DrawOverlay(graphics, bitmap.Width, bitmap.Height, cache, config.Design, config.Layout, effectiveScale, entries, groups);
        }

        var logicalWidth = Math.Max(1, (int)Math.Round(bitmap.Width / clampedScale));
        var logicalHeight = Math.Max(1, (int)Math.Round(bitmap.Height / clampedScale));
        return new OverlayPreviewRender(bitmap, logicalWidth, logicalHeight, palette);
    }

    /// <summary>
    /// Renders an offscreen showcase preview bitmap for visual verification without a live tray.
    /// </summary>
    internal static Bitmap RenderPreview(
        OverlayDesign design,
        OverlayLayout layout,
        OverlayThemeMode themeMode,
        string fontChoice,
        int sizePercent,
        int opacityPercent,
        MonitorMetric metrics,
        bool thermalColor,
        float scale = 2f)
    {
        var config = new MonitorOverlayConfig(
            Enabled: true,
            Design: design,
            Layout: layout,
            Position: "Top left",
            SizePercent: sizePercent,
            OpacityPercent: opacityPercent,
            ThemeMode: themeMode,
            FontChoice: fontChoice,
            IntervalMs: 1000,
            ThermalColor: thermalColor,
            Metrics: metrics);

        return RenderPreviewResult(in config, scale).Bitmap;
    }

    private static void BuildEntries(
        in OverlayTelemetrySnapshot s,
        in MonitorOverlayConfig config,
        in OverlayPalette palette,
        List<MetricEntry> entries)
    {
        entries.Clear();
        var mask = config.Metrics;

        if (mask == MonitorMetric.None)
        {
            entries.Add(new MetricEntry(
                Loc.T("SYS"), Loc.T("NITROUS"), Loc.T("NO METRICS"),
                palette.TextMuted.ToArgb(), palette.Accent.ToArgb(), -1));
            return;
        }

        if ((mask & MonitorMetric.CpuTemp) != 0)
        {
            var val = s.CpuTemp > 0 ? TemperatureDisplay.Short(s.CpuTemp) : $"--{TemperatureDisplay.Unit}";
            var color = config.ThermalColor && s.CpuTemp > 0 ? TempColor(s.CpuTemp, palette) : palette.TextPrimary;
            entries.Add(new MetricEntry(Loc.T("CPU"), Loc.T("CPU TEMP"), val, color.ToArgb(), palette.Accent.ToArgb(),
                s.CpuTemp > 0 ? Math.Clamp(s.CpuTemp, 0, 100) : 0));
        }

        if ((mask & MonitorMetric.CpuLoad) != 0)
        {
            var val = s.CpuLoad >= 0 ? $"{s.CpuLoad}%" : "--%";
            var color = config.ThermalColor && s.CpuLoad >= 0 ? LoadColor(s.CpuLoad, palette) : palette.TextPrimary;
            entries.Add(new MetricEntry(Loc.T("CPU"), Loc.T("CPU LOAD"), val, color.ToArgb(), palette.Accent.ToArgb(),
                s.CpuLoad >= 0 ? Math.Clamp(s.CpuLoad, 0, 100) : 0));
        }

        if ((mask & MonitorMetric.CpuClock) != 0)
        {
            var val = s.CpuClockMhz > 0 ? $"{s.CpuClockMhz / 1000.0:0.00} GHz" : "-- GHz";
            entries.Add(new MetricEntry(Loc.T("CPU"), Loc.T("CPU CLK"), val, palette.TextPrimary.ToArgb(), palette.Accent.ToArgb(), -1));
        }

        if ((mask & MonitorMetric.CpuFan) != 0)
        {
            var val = s.CpuRpm > 0 ? $"{s.CpuRpm} RPM" : "-- RPM";
            entries.Add(new MetricEntry(Loc.T("CPU"), Loc.T("CPU FAN"), val, palette.TextPrimary.ToArgb(), palette.Accent.ToArgb(), -1));
        }

        if ((mask & MonitorMetric.GpuTemp) != 0)
        {
            var val = s.GpuTemp > 0
                ? TemperatureDisplay.Short(s.GpuTemp)
                : s.GpuAsleep ? "D3" : $"--{TemperatureDisplay.Unit}";
            var color = s.GpuTemp > 0
                ? (config.ThermalColor ? TempColor(s.GpuTemp, palette) : palette.TextPrimary)
                : palette.TextMuted;
            entries.Add(new MetricEntry(Loc.T("GPU"), Loc.T("GPU TEMP"), val, color.ToArgb(), palette.GpuAccent.ToArgb(),
                s.GpuTemp > 0 ? Math.Clamp(s.GpuTemp, 0, 100) : 0));
        }

        if ((mask & MonitorMetric.GpuLoad) != 0)
        {
            var val = s.GpuLoad >= 0 ? $"{s.GpuLoad}%" : s.GpuAsleep ? "D3" : "--%";
            var color = s.GpuLoad >= 0
                ? (config.ThermalColor ? LoadColor(s.GpuLoad, palette) : palette.TextPrimary)
                : palette.TextMuted;
            entries.Add(new MetricEntry(Loc.T("GPU"), Loc.T("GPU LOAD"), val, color.ToArgb(), palette.GpuAccent.ToArgb(),
                s.GpuLoad >= 0 ? Math.Clamp(s.GpuLoad, 0, 100) : 0));
        }

        if ((mask & MonitorMetric.GpuClock) != 0)
        {
            var val = s.GpuClockMhz > 0 ? $"{s.GpuClockMhz} MHz" : s.GpuAsleep ? "D3" : "-- MHz";
            var color = s.GpuClockMhz > 0 ? palette.TextPrimary : palette.TextMuted;
            entries.Add(new MetricEntry(Loc.T("GPU"), Loc.T("GPU CLK"), val, color.ToArgb(), palette.GpuAccent.ToArgb(), -1));
        }

        if ((mask & MonitorMetric.GpuPower) != 0)
        {
            var val = s.GpuPowerW > 0 ? $"{s.GpuPowerW:0.0} W" : s.GpuAsleep ? "D3" : "-- W";
            var color = s.GpuPowerW > 0 ? palette.TextPrimary : palette.TextMuted;
            entries.Add(new MetricEntry(Loc.T("GPU"), Loc.T("GPU PWR"), val, color.ToArgb(), palette.GpuAccent.ToArgb(), -1));
        }

        if ((mask & MonitorMetric.GpuVram) != 0)
        {
            string val;
            var pct = 0;
            if (s.GpuVramTotalMb > 0)
            {
                val = $"{s.GpuVramUsedMb / 1024.0:0.0}/{s.GpuVramTotalMb / 1024.0:0.0}G";
                pct = Math.Clamp((int)Math.Round(100.0 * s.GpuVramUsedMb / s.GpuVramTotalMb), 0, 100);
            }
            else
            {
                val = s.GpuAsleep ? "D3" : "--";
            }

            var color = s.GpuVramTotalMb > 0
                ? (config.ThermalColor ? LoadColor(pct, palette) : palette.TextPrimary)
                : palette.TextMuted;
            entries.Add(new MetricEntry(Loc.T("GPU"), Loc.T("VRAM"), val, color.ToArgb(), palette.GpuAccent.ToArgb(),
                s.GpuVramTotalMb > 0 ? pct : 0));
        }

        if ((mask & MonitorMetric.GpuFan) != 0)
        {
            var val = s.GpuRpm > 0 ? $"{s.GpuRpm} RPM" : "-- RPM";
            entries.Add(new MetricEntry(Loc.T("GPU"), Loc.T("GPU FAN"), val, palette.TextPrimary.ToArgb(), palette.GpuAccent.ToArgb(), -1));
        }

        if ((mask & MonitorMetric.Ram) != 0)
        {
            var val = s.RamTotalGb > 0
                ? $"{s.RamUsedGb:0.0}/{s.RamTotalGb:0}G"
                : "--";
            var color = config.ThermalColor && s.RamTotalGb > 0
                ? LoadColor(s.RamPercent, palette)
                : palette.TextPrimary;
            entries.Add(new MetricEntry(Loc.T("RAM"), Loc.T("RAM"), val, color.ToArgb(), palette.Accent.ToArgb(),
                s.RamTotalGb > 0 ? s.RamPercent : 0));
        }

        if ((mask & MonitorMetric.Battery) != 0)
        {
            var val = s.HasBattery
                ? (s.BatteryOnline ? $"{s.BatteryPercent}% AC" : $"{s.BatteryPercent}%")
                : "AC";
            var color = config.ThermalColor && s.HasBattery && !s.BatteryOnline && s.BatteryPercent <= 20
                ? palette.Warn
                : palette.TextPrimary;
            entries.Add(new MetricEntry(Loc.T("BAT"), Loc.T("BATTERY"), val, color.ToArgb(), palette.Success.ToArgb(),
                s.HasBattery ? s.BatteryPercent : -1));
        }

        if ((mask & MonitorMetric.FrameMetrics) != 0)
        {
            var frame = s.FrameRate;
            var group = Loc.T("FRAMES");
            var accent = palette.Success.ToArgb();
            if ((mask & MonitorMetric.Fps) != 0)
                AddFrameEntry(entries, group, "FPS", frame.Fps, "0", " FPS", palette, accent);
            if ((mask & MonitorMetric.FrameTime) != 0)
                AddFrameEntry(entries, group, "FRAME TIME", frame.FrameTimeMs, "0.0", " ms", palette, accent);
            if ((mask & MonitorMetric.AverageFps) != 0)
                AddFrameEntry(entries, group, "AVG FPS", frame.AverageFps, "0", " FPS", palette, accent);
            if ((mask & MonitorMetric.LowFps1) != 0)
                AddFrameEntry(entries, group, "1% LOW FPS", frame.LowFps1, "0", " FPS", palette, accent);
            if ((mask & MonitorMetric.LowFps01) != 0)
                AddFrameEntry(entries, group, "0.1% LOW FPS", frame.LowFps01, "0", " FPS", palette, accent);
        }

        if ((mask & MonitorMetric.PowerMode) != 0)
        {
            var shortMode = s.Profile switch
            {
                PowerProfile.Performance => Loc.T("PERF"),
                PowerProfile.Balanced => Loc.T("BAL"),
                PowerProfile.Quiet => Loc.T("QUIET"),
                PowerProfile.Turbo => Loc.T("TURBO"),
                PowerProfile.Eco => Loc.T("ECO"),
                _ => s.Profile.ToString().ToUpperInvariant()
            };
            var modeColor = AdjustModeColor(ModeColors.For(s.Profile), palette.IsLight);
            entries.Add(new MetricEntry(Loc.T("MODE"), Loc.T("MODE"), shortMode, modeColor.ToArgb(), modeColor.ToArgb(), -1));
        }
    }

    private static Color TempColor(int celsius, in OverlayPalette palette) =>
        celsius >= 85 ? palette.Danger : celsius >= 78 ? palette.Warn : palette.TextPrimary;

    private static Color LoadColor(int percent, in OverlayPalette palette) =>
        percent >= 95 ? palette.Danger : percent >= 80 ? palette.Warn : palette.TextPrimary;

    private static void AddFrameEntry(List<MetricEntry> entries, string group, string label,
        double value, string format, string suffix, OverlayPalette palette, int accent)
    {
        var available = double.IsFinite(value) && value > 0;
        entries.Add(new MetricEntry(group, Loc.T(label), available ? value.ToString(format) + suffix : "--",
            (available ? palette.TextPrimary : palette.TextMuted).ToArgb(), accent, -1));
    }

    private static Color AdjustModeColor(Color modeColor, bool isLight)
    {
        if (!isLight) return modeColor;
        // White (Quiet) is unreadable on a light overlay; render dark charcoal instead.
        var lum = 0.2126 * modeColor.R + 0.7152 * modeColor.G + 0.0722 * modeColor.B;
        return lum > 195 ? Color.FromArgb(255, 42, 44, 52) : modeColor;
    }

    private string BuildSignature(
        in MonitorOverlayConfig config,
        in OverlayPalette palette,
        string labelFont,
        string valueFont,
        int dpi,
        Rectangle workingArea,
        List<MetricEntry> entries)
    {
        var sb = _signatureBuilder;
        sb.Clear();
        sb.Append((int)config.Design).Append('|')
          .Append((int)config.Layout).Append('|')
          .Append(config.Position).Append('|')
          .Append(config.SizePercent).Append('|')
          .Append(config.OpacityPercent).Append('|')
          .Append(palette.Background.ToArgb()).Append('|')
          .Append(palette.Accent.ToArgb()).Append('|')
          .Append(labelFont).Append('|')
          .Append(valueFont).Append('|')
          .Append(dpi).Append('|')
          .Append(workingArea.X).Append(',').Append(workingArea.Y).Append(',')
          .Append(workingArea.Width).Append('x').Append(workingArea.Height);

        for (var i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            sb.Append(';').Append(e.Label).Append('=').Append(e.Value)
              .Append('@').Append(e.ValueArgb).Append(':').Append(e.MeterPercent);
        }

        return sb.ToString();
    }

    private static void GroupHorizontalEntries(
        List<MetricEntry> entries,
        List<HorizontalGroup> groups,
        List<HorizontalGroup>? pool = null)
    {
        groups.Clear();
        HorizontalGroup? current = null;
        var poolIndex = 0;

        for (var i = 0; i < entries.Count; i++)
        {
            var item = entries[i];
            if (current is null || !string.Equals(current.Name, item.Group, StringComparison.Ordinal))
            {
                if (pool is not null)
                {
                    if (poolIndex < pool.Count)
                    {
                        current = pool[poolIndex];
                        current.Items.Clear();
                    }
                    else
                    {
                        current = new HorizontalGroup();
                        pool.Add(current);
                    }
                    poolIndex++;
                }
                else
                {
                    current = new HorizontalGroup();
                }

                current.Name = item.Group;
                current.AccentArgb = item.GroupArgb;
                groups.Add(current);
            }
            current.Items.Add(item);
        }
    }

    private static Size MeasureSize(
        Graphics g,
        RenderCache cache,
        OverlayDesign design,
        OverlayLayout layout,
        float scale,
        List<MetricEntry> entries,
        List<HorizontalGroup> groups,
        List<HorizontalGroup>? pool = null)
    {
        if (layout == OverlayLayout.Vertical)
        {
            var padX = (design == OverlayDesign.Minimal ? 8f : 12f) * scale;
            var padY = (design == OverlayDesign.Minimal ? 6f : 10f) * scale;
            var leftAccent = design is OverlayDesign.Nitro or OverlayDesign.Card or OverlayDesign.Meters ? 5f * scale : 0f;
            var dotSpace = design == OverlayDesign.Pill ? 10f * scale : 0f;
            var colGap = 16f * scale;
            var rowH = Math.Max(cache.LabelHeight, cache.ValueHeight) +
                       (design == OverlayDesign.Meters ? 7f * scale : 4f * scale);

            float maxLabel = 0f, maxValue = 0f;
            var groupDividers = 0;
            string? prevGroup = null;

            for (var i = 0; i < entries.Count; i++)
            {
                var item = entries[i];
                if (prevGroup is not null && !string.Equals(prevGroup, item.Group, StringComparison.Ordinal))
                    groupDividers++;
                prevGroup = item.Group;

                maxLabel = Math.Max(maxLabel, MeasureTextWidth(g, item.Label, cache.LabelFont, cache.MeasureFormat));
                maxValue = Math.Max(maxValue, MeasureTextWidth(g, item.Value, cache.ValueFont, cache.MeasureFormat));
            }

            var w = padX * 2f + leftAccent + dotSpace + maxLabel + colGap + maxValue + 4f * scale;
            var h = padY * 2f + entries.Count * rowH + groupDividers * (6f * scale);
            return new Size((int)Math.Ceiling(w), (int)Math.Ceiling(h));
        }

        GroupHorizontalEntries(entries, groups, pool);

        var hPadX = (design == OverlayDesign.Minimal ? 8f : design == OverlayDesign.Pill ? 14f : 12f) * scale;
        var hPadY = (design == OverlayDesign.Minimal ? 6f : design == OverlayDesign.Meters ? 8f : 7f) * scale;
        var accentLead = design is OverlayDesign.Nitro or OverlayDesign.Card or OverlayDesign.Meters ? 6f * scale : 0f;
        var groupGap = 12f * scale;
        var itemGap = 6f * scale;
        var headerGap = 6f * scale;
        var dotW = design == OverlayDesign.Pill ? 10f * scale : 0f;
        var dotTextW = MeasureTextWidth(g, "·", cache.LabelFont, cache.MeasureFormat);

        var totalW = hPadX * 2f + accentLead;
        for (var gi = 0; gi < groups.Count; gi++)
        {
            if (gi > 0) totalW += groupGap;

            var grp = groups[gi];
            totalW += dotW + MeasureTextWidth(g, grp.Name, cache.GroupFont, cache.MeasureFormat) + headerGap;

            for (var ii = 0; ii < grp.Items.Count; ii++)
            {
                if (ii > 0)
                    totalW += itemGap + (design != OverlayDesign.Meters ? dotTextW + itemGap : 0f);

                var valW = MeasureTextWidth(g, grp.Items[ii].Value, cache.ValueFont, cache.MeasureFormat);
                if (design == OverlayDesign.Meters && grp.Items[ii].MeterPercent >= 0)
                    valW = Math.Max(valW, 28f * scale);
                totalW += valW;
            }
        }

        var lineH = Math.Max(cache.GroupHeight, cache.ValueHeight);
        var totalH = hPadY * 2f + lineH + (design == OverlayDesign.Meters ? 8.5f * scale : 0f);
        return new Size((int)Math.Ceiling(totalW + 2f * scale), (int)Math.Ceiling(totalH));
    }

    private static void DrawOverlay(
        Graphics g,
        int width,
        int height,
        RenderCache cache,
        OverlayDesign design,
        OverlayLayout layout,
        float scale,
        List<MetricEntry> entries,
        List<HorizontalGroup> groups)
    {
        g.Clear(Color.Transparent);
        DrawBackdrop(g, width, height, cache, design, layout, scale);

        if (layout == OverlayLayout.Vertical)
            DrawVertical(g, width, height, cache, design, scale, entries);
        else
            DrawHorizontal(g, width, height, cache, design, scale, groups);
    }

    private static void DrawBackdrop(
        Graphics g,
        int width,
        int height,
        RenderCache cache,
        OverlayDesign design,
        OverlayLayout layout,
        float scale)
    {
        if (design == OverlayDesign.Minimal)
            return;

        var bounds = new RectangleF(0.5f, 0.5f, width - 1f, height - 1f);
        using var shape = design switch
        {
            OverlayDesign.Nitro or OverlayDesign.Meters => ChamferedRect(bounds, (layout == OverlayLayout.Horizontal ? 7f : 9f) * scale),
            OverlayDesign.Pill => RoundedRect(bounds, layout == OverlayLayout.Horizontal ? (height - 1f) / 2f : 14f * scale),
            _ => RoundedRect(bounds, 10f * scale)
        };

        if (cache.Palette.Background.A > 0)
        {
            using var bgGrad = new LinearGradientBrush(
                new RectangleF(0, 0, width, height),
                cache.Palette.SurfaceAlt,
                cache.Palette.Background,
                90f);
            g.FillPath(bgGrad, shape);
        }

        if (cache.Palette.Border.A > 0)
            g.DrawPath(cache.BorderPen, shape);

        if (design is OverlayDesign.Nitro or OverlayDesign.Card or OverlayDesign.Meters)
        {
            var barW = 3f * scale;
            var barPad = (layout == OverlayLayout.Horizontal ? 6f : 10f) * scale;
            var barX = 4.5f * scale;
            var barH = Math.Max(4f, height - 2f * barPad);
            using var barRect = design == OverlayDesign.Card
                ? RoundedRect(new RectangleF(barX, barPad, barW, barH), barW / 2f)
                : ChamferedRect(new RectangleF(barX, barPad, barW, barH), 1f * scale);
            g.FillPath(cache.Accent, barRect);
        }
    }

    private static void DrawHorizontal(
        Graphics g,
        int width,
        int height,
        RenderCache cache,
        OverlayDesign design,
        float scale,
        List<HorizontalGroup> groups)
    {
        var padX = (design == OverlayDesign.Minimal ? 8f : design == OverlayDesign.Pill ? 14f : 12f) * scale;
        var accentLead = design is OverlayDesign.Nitro or OverlayDesign.Card or OverlayDesign.Meters ? 6f * scale : 0f;
        var groupGap = 12f * scale;
        var itemGap = 6f * scale;
        var headerGap = 6f * scale;
        var dotSize = 6f * scale;
        var dotW = design == OverlayDesign.Pill ? 10f * scale : 0f;
        var dotTextW = MeasureTextWidth(g, "·", cache.LabelFont, cache.MeasureFormat);

        var lineH = Math.Max(cache.GroupHeight, cache.ValueHeight);
        var centerY = design == OverlayDesign.Meters
            ? (height - 5f * scale) / 2f
            : height / 2f;

        var x = padX + accentLead;

        for (var gi = 0; gi < groups.Count; gi++)
        {
            if (gi > 0)
            {
                if (design is OverlayDesign.Nitro or OverlayDesign.Card or OverlayDesign.Meters)
                {
                    var divX = x + groupGap * 0.45f;
                    var divPad = 7f * scale;
                    g.DrawLine(cache.DividerPen, divX, divPad, divX, height - divPad);
                }
                x += groupGap;
            }

            var grp = groups[gi];
            var grpBrush = cache.BrushForArgb(grp.AccentArgb);

            if (design == OverlayDesign.Pill)
            {
                var dotY = centerY - dotSize / 2f;
                g.FillEllipse(grpBrush, x, dotY, dotSize, dotSize);
                x += dotW;
            }

            DrawText(g, grp.Name, cache.GroupFont, grpBrush, cache, design, x, centerY);
            x += MeasureTextWidth(g, grp.Name, cache.GroupFont, cache.MeasureFormat) + headerGap;

            for (var ii = 0; ii < grp.Items.Count; ii++)
            {
                if (ii > 0)
                {
                    if (design != OverlayDesign.Meters)
                    {
                        x += itemGap;
                        DrawText(g, "·", cache.LabelFont, cache.TextMuted, cache, design, x, centerY);
                        x += dotTextW + itemGap;
                    }
                    else
                    {
                        x += itemGap;
                    }
                }

                var item = grp.Items[ii];
                var valBrush = cache.BrushForArgb(item.ValueArgb);
                var valW = MeasureTextWidth(g, item.Value, cache.ValueFont, cache.MeasureFormat);
                var cellW = design == OverlayDesign.Meters && item.MeterPercent >= 0
                    ? Math.Max(valW, 28f * scale)
                    : valW;

                DrawText(g, item.Value, cache.ValueFont, valBrush, cache, design, x, centerY);

                if (design == OverlayDesign.Meters && item.MeterPercent >= 0)
                {
                    var barY = centerY + lineH * 0.56f;
                    var barH = Math.Max(2f, 2.5f * scale);
                    var barBrush = item.ValueArgb == cache.Palette.TextPrimary.ToArgb()
                        ? grpBrush
                        : valBrush;
                    DrawMeterBar(g, new RectangleF(x, barY, cellW, barH), item.MeterPercent, cache.TrackBrush, barBrush);
                }

                x += cellW;
            }
        }
    }

    private static void DrawVertical(
        Graphics g,
        int width,
        int height,
        RenderCache cache,
        OverlayDesign design,
        float scale,
        List<MetricEntry> entries)
    {
        var padX = (design == OverlayDesign.Minimal ? 8f : 12f) * scale;
        var padY = (design == OverlayDesign.Minimal ? 6f : 10f) * scale;
        var leftAccent = design is OverlayDesign.Nitro or OverlayDesign.Card or OverlayDesign.Meters ? 5f * scale : 0f;
        var dotSpace = design == OverlayDesign.Pill ? 10f * scale : 0f;
        var rowH = Math.Max(cache.LabelHeight, cache.ValueHeight) +
                   (design == OverlayDesign.Meters ? 7f * scale : 4f * scale);

        var startX = padX + leftAccent;
        var rightX = width - padX;
        var y = padY;
        string? prevGroup = null;

        for (var i = 0; i < entries.Count; i++)
        {
            var item = entries[i];
            if (prevGroup is not null && !string.Equals(prevGroup, item.Group, StringComparison.Ordinal))
            {
                if (design != OverlayDesign.Minimal)
                {
                    var divY = y + 2.5f * scale;
                    g.DrawLine(cache.DividerPen, startX, divY, rightX, divY);
                }
                y += 6f * scale;
            }
            prevGroup = item.Group;

            var textY = design == OverlayDesign.Meters
                ? y + (rowH - 5f * scale) / 2f
                : y + rowH / 2f;

            var grpBrush = cache.BrushForArgb(item.GroupArgb);
            if (design == OverlayDesign.Pill)
            {
                var dotSize = 5.5f * scale;
                g.FillEllipse(grpBrush, startX, textY - dotSize / 2f, dotSize, dotSize);
            }

            DrawText(g, item.Label, cache.LabelFont, cache.TextMuted, cache, design, startX + dotSpace, textY);

            var valBrush = cache.BrushForArgb(item.ValueArgb);
            var valW = MeasureTextWidth(g, item.Value, cache.ValueFont, cache.MeasureFormat);
            DrawText(g, item.Value, cache.ValueFont, valBrush, cache, design, Math.Max(startX + dotSpace, rightX - valW), textY);

            if (design == OverlayDesign.Meters && item.MeterPercent >= 0)
            {
                var barY = y + rowH - 4.5f * scale;
                var barH = Math.Max(2f, 2.5f * scale);
                var barBrush = item.ValueArgb == cache.Palette.TextPrimary.ToArgb()
                    ? grpBrush
                    : valBrush;
                DrawMeterBar(g, new RectangleF(startX, barY, Math.Max(10f, rightX - startX), barH),
                    item.MeterPercent, cache.TrackBrush, barBrush);
            }

            y += rowH;
        }
    }

    private static void DrawText(
        Graphics g,
        string text,
        Font font,
        SolidBrush brush,
        RenderCache cache,
        OverlayDesign design,
        float x,
        float centerY)
    {
        if (design == OverlayDesign.Minimal && cache.ShadowBrush.Color.A > 0)
        {
            var offset = Math.Max(1f, cache.Scale);
            g.DrawString(text, font, cache.ShadowBrush, new PointF(x + offset, centerY + offset), cache.DrawFormat);
        }

        g.DrawString(text, font, brush, new PointF(x, centerY), cache.DrawFormat);
    }

    private static void DrawMeterBar(
        Graphics g,
        RectangleF bounds,
        int percent,
        SolidBrush trackBrush,
        SolidBrush fillBrush)
    {
        var r = bounds.Height / 2f;
        using (var trackPath = RoundedRect(bounds, r))
            g.FillPath(trackBrush, trackPath);

        var clamped = Math.Clamp(percent, 0, 100);
        if (clamped <= 0) return;

        var fillW = Math.Max(bounds.Height, bounds.Width * (clamped / 100f));
        var fillBounds = new RectangleF(bounds.X, bounds.Y, Math.Min(bounds.Width, fillW), bounds.Height);
        using var fillPath = RoundedRect(fillBounds, r);
        g.FillPath(fillBrush, fillPath);
    }

    private static float MeasureTextWidth(Graphics g, string text, Font font, StringFormat format) =>
        g.MeasureString(text, font, new PointF(0, 0), format).Width;

    private static int QuantizeWidth(int width) => ((width + 3) / 4) * 4;

    private static Point ComputePosition(Rectangle work, int width, int height, string position, float scale)
    {
        var margin = Math.Max(8, (int)Math.Round(14f * scale));
        var centerX = work.Left + (work.Width - width) / 2;
        var leftX = work.Left + margin;
        var rightX = Math.Max(work.Left, work.Right - width - margin);
        var topY = work.Top + margin;
        var bottomY = Math.Max(work.Top, work.Bottom - height - margin);

        return position switch
        {
            "Top centre" => new Point(centerX, topY),
            "Top right" => new Point(rightX, topY),
            "Bottom left" => new Point(leftX, bottomY),
            "Bottom centre" => new Point(centerX, bottomY),
            "Bottom right" => new Point(rightX, bottomY),
            _ => new Point(leftX, topY)
        };
    }

    private void PresentLayered(LayeredSurface surface, Point location)
    {
        if (Handle == IntPtr.Zero) return;

        var dst = new POINT { X = location.X, Y = location.Y };
        var size = new SIZE { CX = surface.Width, CY = surface.Height };
        var src = new POINT { X = 0, Y = 0 };
        var blend = new BLENDFUNCTION
        {
            BlendOp = AC_SRC_OVER,
            BlendFlags = 0,
            SourceConstantAlpha = 255,
            AlphaFormat = AC_SRC_ALPHA
        };

        if (!UpdateLayeredWindow(Handle, IntPtr.Zero, ref dst, ref size, surface.MemDc, ref src, 0, ref blend, ULW_ALPHA))
        {
            if (!_updateFailed)
            {
                _updateFailed = true;
                Logger.Warn($"Overlay: UpdateLayeredWindow failed (error {Marshal.GetLastWin32Error()}).");
            }
        }
        else
        {
            _updateFailed = false;
        }
    }

    private void RaiseToTop(bool force)
    {
        if (Handle == IntPtr.Zero) return;
        var now = DateTime.UtcNow;
        if (!force && now - _lastTopmostRaise < TimeSpan.FromSeconds(5))
            return;

        _lastTopmostRaise = now;
        SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    private void EnsureMeasureGraphics()
    {
        if (_measureGraphics is not null) return;

        _measureBitmap = new Bitmap(1, 1, PixelFormat.Format32bppPArgb);
        _measureGraphics = Graphics.FromImage(_measureBitmap);
        ConfigureGraphics(_measureGraphics);
    }

    private RenderCache EnsureCache(
        string labelFont,
        string valueFont,
        float scale,
        OverlayPalette palette,
        OverlayDesign design,
        OverlayLayout layout)
    {
        var quantizedScale = (float)Math.Round(scale, 3);
        if (_cache is not null &&
            string.Equals(_cache.LabelFontName, labelFont, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(_cache.ValueFontName, valueFont, StringComparison.OrdinalIgnoreCase) &&
            Math.Abs(_cache.Scale - quantizedScale) < 0.001f &&
            _cache.Palette == palette &&
            _cache.Design == design &&
            _cache.Layout == layout)
        {
            return _cache;
        }

        _cache?.Dispose();
        _cache = new RenderCache(labelFont, valueFont, quantizedScale, palette, design, layout);
        return _cache;
    }

    private static void ConfigureGraphics(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
    }

    private static GraphicsPath ChamferedRect(RectangleF bounds, float cut)
    {
        var path = new GraphicsPath();
        var c = Math.Min(cut, Math.Min(bounds.Width, bounds.Height) / 3f);
        if (c <= 0.5f)
        {
            path.AddRectangle(bounds);
            return path;
        }

        var l = bounds.Left;
        var t = bounds.Top;
        var r = bounds.Right;
        var b = bounds.Bottom;

        path.AddPolygon(
        [
            new PointF(l + c, t),
            new PointF(r - c, t),
            new PointF(r, t + c),
            new PointF(r, b - c),
            new PointF(r - c, b),
            new PointF(l + c, b),
            new PointF(l, b - c),
            new PointF(l, t + c)
        ]);
        path.CloseFigure();
        return path;
    }

    private static GraphicsPath RoundedRect(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Min(radius * 2f, Math.Min(bounds.Width, bounds.Height));
        if (diameter <= 0.5f)
        {
            path.AddRectangle(bounds);
            return path;
        }

        path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static int GetMonitorDpi(Screen screen)
    {
        try
        {
            var point = new POINT { X = screen.Bounds.Left + 1, Y = screen.Bounds.Top + 1 };
            var monitor = MonitorFromPoint(point, MONITOR_DEFAULTTONEAREST);
            if (monitor != IntPtr.Zero &&
                GetDpiForMonitor(monitor, MDT_EFFECTIVE_DPI, out var dpiX, out _) == 0 &&
                dpiX > 0)
            {
                return (int)Math.Round((double)dpiX);
            }
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        catch { }

        return 96;
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void OnPaint(PaintEventArgs e) { }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cache?.Dispose();
            _cache = null;
            _surface?.Dispose();
            _surface = null;
            _measureGraphics?.Dispose();
            _measureGraphics = null;
            _measureBitmap?.Dispose();
            _measureBitmap = null;
        }

        base.Dispose(disposing);
    }

    private sealed class RenderCache : IDisposable
    {
        public string LabelFontName { get; }
        public string ValueFontName { get; }
        public float Scale { get; }
        public OverlayPalette Palette { get; }
        public OverlayDesign Design { get; }
        public OverlayLayout Layout { get; }

        public Font LabelFont { get; }
        public Font ValueFont { get; }
        public Font GroupFont { get; }
        public float LabelHeight { get; }
        public float ValueHeight { get; }
        public float GroupHeight { get; }

        public SolidBrush TextPrimary { get; }
        public SolidBrush TextMuted { get; }
        public SolidBrush Accent { get; }
        public SolidBrush TrackBrush { get; }
        public SolidBrush ShadowBrush { get; }
        public Pen BorderPen { get; }
        public Pen DividerPen { get; }
        public StringFormat MeasureFormat { get; }
        public StringFormat DrawFormat { get; }

        private readonly Dictionary<int, SolidBrush> _brushes = new(12);

        public RenderCache(
            string labelFont,
            string valueFont,
            float scale,
            OverlayPalette palette,
            OverlayDesign design,
            OverlayLayout layout)
        {
            LabelFontName = labelFont;
            ValueFontName = valueFont;
            Scale = scale;
            Palette = palette;
            Design = design;
            Layout = layout;

            LabelFont = MonitorOverlayPreferences.CreateSafeFont(labelFont, 9.5f * scale, FontStyle.Bold);
            ValueFont = MonitorOverlayPreferences.CreateSafeFont(valueFont, 12.5f * scale, FontStyle.Bold);
            GroupFont = MonitorOverlayPreferences.CreateSafeFont(labelFont, 9.0f * scale, FontStyle.Bold);

            LabelHeight = LabelFont.GetHeight();
            ValueHeight = ValueFont.GetHeight();
            GroupHeight = GroupFont.GetHeight();

            TextPrimary = new SolidBrush(palette.TextPrimary);
            TextMuted = new SolidBrush(palette.TextMuted);
            Accent = new SolidBrush(palette.Accent);
            TrackBrush = new SolidBrush(palette.Track);
            var shadowAlpha = (byte)Math.Round(190.0 * Math.Max(35, Math.Min(100, palette.Background.A == 0 ? 75 : (int)Math.Round(palette.Background.A * 100.0 / 255.0))) / 100.0);
            ShadowBrush = new SolidBrush(palette.IsLight
                ? Color.FromArgb(shadowAlpha, 255, 255, 255)
                : Color.FromArgb(shadowAlpha, 0, 0, 0));

            BorderPen = new Pen(palette.Border, Math.Max(1f, scale));
            DividerPen = new Pen(palette.Divider, Math.Max(1f, scale * 0.8f));

            MeasureFormat = new StringFormat(StringFormat.GenericTypographic)
            {
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces
            };

            DrawFormat = new StringFormat(StringFormat.GenericTypographic)
            {
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap
            };
        }

        public SolidBrush BrushForArgb(int argb)
        {
            if (!_brushes.TryGetValue(argb, out var brush))
            {
                brush = new SolidBrush(Color.FromArgb(argb));
                _brushes[argb] = brush;
            }
            return brush;
        }

        public void Dispose()
        {
            LabelFont.Dispose();
            ValueFont.Dispose();
            GroupFont.Dispose();
            TextPrimary.Dispose();
            TextMuted.Dispose();
            Accent.Dispose();
            TrackBrush.Dispose();
            ShadowBrush.Dispose();
            BorderPen.Dispose();
            DividerPen.Dispose();
            MeasureFormat.Dispose();
            DrawFormat.Dispose();

            foreach (var brush in _brushes.Values)
                brush.Dispose();
            _brushes.Clear();
        }
    }

    private sealed class LayeredSurface : IDisposable
    {
        public int Width { get; }
        public int Height { get; }
        public IntPtr MemDc { get; private set; }
        public IntPtr HBitmap { get; private set; }
        public Bitmap Bitmap { get; }
        public Graphics Graphics { get; }

        private IntPtr _oldObject;

        private LayeredSurface(int width, int height, IntPtr memDc, IntPtr hBitmap, IntPtr oldObj, Bitmap bitmap, Graphics graphics)
        {
            Width = width;
            Height = height;
            MemDc = memDc;
            HBitmap = hBitmap;
            _oldObject = oldObj;
            Bitmap = bitmap;
            Graphics = graphics;
        }

        public static LayeredSurface Create(int width, int height)
        {
            var info = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0
                }
            };

            var hBitmap = CreateDIBSection(IntPtr.Zero, ref info, 0, out var bits, IntPtr.Zero, 0);
            if (hBitmap == IntPtr.Zero || bits == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateDIBSection failed.");

            var memDc = CreateCompatibleDC(IntPtr.Zero);
            if (memDc == IntPtr.Zero)
            {
                DeleteObject(hBitmap);
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateCompatibleDC failed.");
            }

            var oldObj = SelectObject(memDc, hBitmap);
            Bitmap? bitmap = null;
            Graphics? graphics = null;
            try
            {
                bitmap = new Bitmap(width, height, width * 4, PixelFormat.Format32bppPArgb, bits);
                graphics = Graphics.FromImage(bitmap);
                ConfigureGraphics(graphics);
                return new LayeredSurface(width, height, memDc, hBitmap, oldObj, bitmap, graphics);
            }
            catch
            {
                graphics?.Dispose();
                bitmap?.Dispose();
                if (oldObj != IntPtr.Zero) SelectObject(memDc, oldObj);
                DeleteDC(memDc);
                DeleteObject(hBitmap);
                throw;
            }
        }

        public void Dispose()
        {
            Graphics.Dispose();
            Bitmap.Dispose();

            if (MemDc != IntPtr.Zero)
            {
                if (_oldObject != IntPtr.Zero) SelectObject(MemDc, _oldObject);
                DeleteDC(MemDc);
                MemDc = IntPtr.Zero;
            }

            if (HBitmap != IntPtr.Zero)
            {
                DeleteObject(HBitmap);
                HBitmap = IntPtr.Zero;
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int CX; public int CY; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BLENDFUNCTION
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RGBQUAD { public byte Blue; public byte Green; public byte Red; public byte Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize;
        public int biWidth;
        public int biHeight;
        public short biPlanes;
        public short biBitCount;
        public int biCompression;
        public int biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public int biClrUsed;
        public int biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public RGBQUAD bmiColors;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst,
        ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y,
        int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("Shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint usage,
        out IntPtr ppvBits, IntPtr hSection, uint offset);
}
