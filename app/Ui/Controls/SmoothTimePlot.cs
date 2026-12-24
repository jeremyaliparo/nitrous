using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Nitrous.Ui.Charts;

using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Colors = System.Windows.Media.Colors;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;
using Size = System.Windows.Size;

namespace Nitrous.Ui.Controls;

/// <summary>One series reading evaluated at the live scrolled hover position.</summary>
public readonly record struct ChartHoverSeriesValue(
    int ColorSlot,
    double Value,
    double ScreenY,
    bool HasValue);

/// <summary>Live hover readout returned by <see cref="SmoothTimePlot.TryEvaluateHover"/>.</summary>
public readonly struct ChartHoverEvaluation
{
    public required double ColumnX { get; init; }
    public required double TimeMs { get; init; }
    public required double AgeSeconds { get; init; }
    public required bool RefreshText { get; init; }
    public required ChartHoverSeriesValue Primary { get; init; }
    public required ChartHoverSeriesValue Secondary { get; init; }
}

/// <summary>
/// Argus-inspired smooth live time-series chart control for WPF.
///
/// Rasterizes each revision ONCE on a background CPU thread into an overscanned, sub-texel
/// phase-locked 2x supersampled <see cref="System.Windows.Media.Imaging.BitmapSource"/> and
/// composites it via lightweight <see cref="DrawingVisual"/> transform updates (zero per-frame
/// geometry builds, zero per-frame <see cref="OnRender"/>, zero Direct3D/DXGI/dGPU calls).
/// </summary>
public sealed class SmoothTimePlot : FrameworkElement, IChartAnimatable
{
    /// <summary>Argus hover text throttle while pointer rests (<c>charts.rs:READOUT_EVERY</c>).</summary>
    private const double HoverTextThrottleMs = 100.0;

    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(
        nameof(Data), typeof(ChartPlotSnapshot), typeof(SmoothTimePlot),
        new FrameworkPropertyMetadata(null, OnDataChanged));

    public static readonly DependencyProperty PrimaryBrushProperty = DependencyProperty.Register(
        nameof(PrimaryBrush), typeof(Brush), typeof(SmoothTimePlot),
        new FrameworkPropertyMetadata(null, OnStyleChanged));

    public static readonly DependencyProperty SecondaryBrushProperty = DependencyProperty.Register(
        nameof(SecondaryBrush), typeof(Brush), typeof(SmoothTimePlot),
        new FrameworkPropertyMetadata(null, OnStyleChanged));

    public static readonly DependencyProperty ReferenceBrushProperty = DependencyProperty.Register(
        nameof(ReferenceBrush), typeof(Brush), typeof(SmoothTimePlot),
        new FrameworkPropertyMetadata(null, OnStyleChanged));

    public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
        nameof(StrokeThickness), typeof(double), typeof(SmoothTimePlot),
        new FrameworkPropertyMetadata(1.5, OnStyleChanged));

    public ChartPlotSnapshot? Data
    {
        get => (ChartPlotSnapshot?)GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public Brush? PrimaryBrush
    {
        get => (Brush?)GetValue(PrimaryBrushProperty);
        set => SetValue(PrimaryBrushProperty, value);
    }

    public Brush? SecondaryBrush
    {
        get => (Brush?)GetValue(SecondaryBrushProperty);
        set => SetValue(SecondaryBrushProperty, value);
    }

    public Brush? ReferenceBrush
    {
        get => (Brush?)GetValue(ReferenceBrushProperty);
        set => SetValue(ReferenceBrushProperty, value);
    }

    public double StrokeThickness
    {
        get => (double)GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    /// <summary>
    /// Raised on every animated frame while <see cref="IsHoverActive"/> is true so host hover dots
    /// ride the gliding monotone cubic curve smoothly.
    /// </summary>
    public event EventHandler? HoverFrameTick;

    /// <summary>Set by the host on pointer enter/leave to enable live hover-dot tracking.</summary>
    public bool IsHoverActive { get; set; }

    private sealed class LayerSlot
    {
        public readonly int ScaleGroup;
        public readonly DrawingVisual Visual = new();
        public readonly MatrixTransform Transform = new();
        public readonly ChartScaleTransition Scale = new();
        public ChartRasterLayer? Current;
        public CancellationTokenSource? PendingCts;
        public ulong RequestedRevision;
        public ulong RequestedContent;

        public LayerSlot(int scaleGroup)
        {
            ScaleGroup = scaleGroup;
            Visual.Transform = Transform;
            RenderOptions.SetBitmapScalingMode(Visual, BitmapScalingMode.Linear);
        }
    }

    private readonly VisualCollection _visuals;
    private readonly Dictionary<int, LayerSlot> _layers = new(2);
    private readonly List<LayerSlot> _orderedLayers = new(2);
    private readonly DrawingVisual _referenceVisual = new();
    private readonly TranslateTransform _referenceTransform = new();
    private readonly ChartMotionClock _clock = new();

    private Window? _hostWindow;
    private double _displayedEndMs;
    private double _lastPixelQuantizedEndMs = double.NaN;
    private double _lastReferenceWidth = -1;
    private Brush? _lastReferenceBrush;
    private ulong _lastContentKey;
    private double _lastSpanMs;

    // Hover readout text throttle state (Argus ReadoutClock).
    private double _lastHoverX = double.NaN;
    private double _lastHoverSampleMs = double.NaN;
    private long _lastHoverTextTicks;

    public SmoothTimePlot()
    {
        _visuals = new VisualCollection(this);
        _referenceVisual.Transform = _referenceTransform;
        _visuals.Add(_referenceVisual);

        ClipToBounds = true;
        IsHitTestVisible = false;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnIsVisibleChanged;
    }

    protected override int VisualChildrenCount => _visuals?.Count ?? 0;
    protected override Visual GetVisualChild(int index) => _visuals[index];
    protected override Size MeasureOverride(Size availableSize) => new(0, 0);

    /// <summary>The right-edge timestamp currently displayed on screen.</summary>
    public double DisplayedEndMs => _displayedEndMs;

    public bool IsAnimationEligible
    {
        get
        {
            if (!IsLoaded || !IsVisible || ActualWidth <= 1 || ActualHeight <= 1 || Data is null)
                return false;

            if (_hostWindow is not null && (!_hostWindow.IsVisible || _hostWindow.WindowState == WindowState.Minimized))
                return false;

            return true;
        }
    }

    public bool IsHostActiveOrHovered =>
        IsHoverActive || (_hostWindow is { } host && (host.IsActive || host.IsMouseOver));

    public bool IsRescaling(long nowTicks)
    {
        for (var i = 0; i < _orderedLayers.Count; i++)
        {
            if (_orderedLayers[i].Scale.IsActive(nowTicks))
                return true;
        }
        return false;
    }

    public bool IsMoving(long nowTicks) => _clock.IsMoving(nowTicks);

    public double? NextPixelDelayMs(long nowTicks)
    {
        if (Data is not { SpanMs: > 0 } data || ActualWidth <= 1)
            return null;

        var dpi = GetDpiScale();
        var geomStart = GetReferenceGeometryStartMs(data);
        return _clock.NextPixelDelayMs(
            nowTicks,
            geomStart,
            data.SpanMs,
            ActualWidth * dpi,
            _lastPixelQuantizedEndMs);
    }

    public void AdvanceFrame(long nowTicks, ChartMotionMode frameMode)
    {
        if (Data is not { } data || ActualWidth <= 1 || ActualHeight <= 1)
            return;

        _clock.Mode = ChartMotionSettings.EffectiveMode;

        var rawEnd = _clock.EndMs(nowTicks);
        var displayEnd = rawEnd;

        if (frameMode == ChartMotionMode.PowerSaving && !IsRescaling(nowTicks))
        {
            var dpi = GetDpiScale();
            var geomStart = GetReferenceGeometryStartMs(data);
            displayEnd = ChartMotionClock.QuantizeToPixel(rawEnd, geomStart, data.SpanMs, ActualWidth * dpi);
            _lastPixelQuantizedEndMs = displayEnd;
        }
        else
        {
            _lastPixelQuantizedEndMs = double.NaN;
        }

        _displayedEndMs = displayEnd;
        ApplyTransforms(data, displayEnd, nowTicks);

        if (IsHoverActive)
            HoverFrameTick?.Invoke(this, EventArgs.Empty);
    }

    public void OnMotionModeChanged()
    {
        var nowTicks = Stopwatch.GetTimestamp();
        _clock.Mode = ChartMotionSettings.EffectiveMode;
        _lastPixelQuantizedEndMs = double.NaN;

        if (Data is not { } data || ActualWidth <= 1 || ActualHeight <= 1)
            return;

        if (_clock.Mode == ChartMotionMode.Off)
        {
            for (var i = 0; i < _orderedLayers.Count; i++)
                _orderedLayers[i].Scale.Snap(_orderedLayers[i].Scale.TargetMin, _orderedLayers[i].Scale.TargetMax);
        }

        _displayedEndMs = data.LatestSampleMs > 0 ? _clock.EndMs(nowTicks) : data.WindowEndMs;
        ApplyTransforms(data, _displayedEndMs, nowTicks);

        if (IsHoverActive)
            HoverFrameTick?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Evaluates the live smooth curves at <paramref name="pointerX"/> (in plot DIPs), returning
    /// exact monotone cubic values and on-screen Y coordinates under the active scroll and rescale.
    /// </summary>
    public bool TryEvaluateHover(double pointerX, bool forceTextRefresh, out ChartHoverEvaluation eval)
    {
        eval = default;
        if (Data is not { SpanMs: > 0 } data || ActualWidth <= 1 || ActualHeight <= 1)
            return false;

        var nowTicks = Stopwatch.GetTimestamp();
        var clampedX = Math.Clamp(pointerX, 0.0, ActualWidth);
        var endMs = _displayedEndMs > 0 ? _displayedEndMs : data.WindowEndMs;
        var startMs = endMs - data.SpanMs;
        var atMs = startMs + ((clampedX / ActualWidth) * data.SpanMs);

        var dpi = GetDpiScale();
        var ySubpixelQuant = 8.0 * dpi; // Argus 1/8 physical pixel dot stabilization.

        ChartHoverSeriesValue primary = default;
        ChartHoverSeriesValue secondary = default;
        var hasAny = false;

        for (var i = 0; i < data.Series.Count; i++)
        {
            var s = data.Series[i];
            if (!s.Visible || s.Runs.Length == 0)
                continue;

            var value = ChartCurveMath.EvaluateAtRuns(s.Runs, atMs);
            if (!double.IsFinite(value))
                continue;

            double screenY;
            if (_layers.TryGetValue(s.ScaleGroup, out var slot))
            {
                screenY = slot.Scale.ValueToScreenY(value, ActualHeight, StrokeThickness, nowTicks);
            }
            else
            {
                var span = Math.Max(s.Max - s.Min, 1e-9);
                var usable = Math.Max(1.0, ActualHeight - (StrokeThickness * 0.5));
                screenY = ActualHeight - (((value - s.Min) / span) * usable);
            }

            // Quantize to 1/8 device pixel so a flat trace does not churn hover dot visuals.
            screenY = Math.Round(Math.Clamp(screenY, 0.0, ActualHeight) * ySubpixelQuant) / ySubpixelQuant;

            var item = new ChartHoverSeriesValue(s.ColorSlot, value, screenY, HasValue: true);
            if (s.ColorSlot == 0)
                primary = item;
            else
                secondary = item;
            hasAny = true;
        }

        if (!hasAny)
            return false;

        // Argus age reference: measures from real-time "now" (displayed end + lag when live).
        var mode = ChartMotionSettings.EffectiveMode;
        var refNowMs = mode == ChartMotionMode.Off
            ? endMs
            : Math.Max(endMs, data.LatestSampleMs);
        var ageSeconds = Math.Max(0.0, (refNowMs - atMs) / 1000.0);

        // Argus ReadoutClock: throttle text updates to 100 ms while pointer rests on a gliding curve.
        var moved = double.IsNaN(_lastHoverX) || Math.Abs(clampedX - _lastHoverX) >= 0.5;
        var newSample = double.IsNaN(_lastHoverSampleMs) || data.LatestSampleMs != _lastHoverSampleMs;
        var elapsedTextMs = (nowTicks - _lastHoverTextTicks) * 1000.0 / Stopwatch.Frequency;
        var refreshText = forceTextRefresh || moved || newSample ||
                          mode is ChartMotionMode.PowerSaving or ChartMotionMode.Off ||
                          elapsedTextMs >= HoverTextThrottleMs;

        if (refreshText)
        {
            _lastHoverX = clampedX;
            _lastHoverSampleMs = data.LatestSampleMs;
            _lastHoverTextTicks = nowTicks;
        }

        eval = new ChartHoverEvaluation
        {
            ColumnX = Math.Round(clampedX) + 0.5,
            TimeMs = atMs,
            AgeSeconds = ageSeconds,
            RefreshText = refreshText,
            Primary = primary,
            Secondary = secondary
        };
        return true;
    }

    public void ResetHoverThrottle()
    {
        _lastHoverX = double.NaN;
        _lastHoverSampleMs = double.NaN;
        _lastHoverTextTicks = 0;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (ActualWidth <= 1 || ActualHeight <= 1)
            return;

        _lastReferenceWidth = -1;
        if (Data is { } data)
        {
            ScheduleRasterAll(data, synchronousIfEmpty: ChartMotionSettings.ForceOff);
            ApplyTransforms(data, _displayedEndMs > 0 ? _displayedEndMs : data.WindowEndMs, Stopwatch.GetTimestamp());
            ChartAnimationScheduler.RequestTick();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachHostWindow();
        ChartAnimationScheduler.Register(this);

        if (Data is { } data && ActualWidth > 1 && ActualHeight > 1)
        {
            ScheduleRasterAll(data, synchronousIfEmpty: true);
            ApplyTransforms(data, _displayedEndMs > 0 ? _displayedEndMs : data.WindowEndMs, Stopwatch.GetTimestamp());
            ChartAnimationScheduler.RequestTick();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ChartAnimationScheduler.Unregister(this);
        DetachHostWindow();
        ReleaseBitmaps();
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            if (Data is { } data && ActualWidth > 1 && ActualHeight > 1)
            {
                ScheduleRasterAll(data, synchronousIfEmpty: true);
                ApplyTransforms(data, _displayedEndMs > 0 ? _displayedEndMs : data.WindowEndMs, Stopwatch.GetTimestamp());
            }
            ChartAnimationScheduler.RequestTick();
        }
        else
        {
            CancelPendingRasters();
            ChartAnimationScheduler.RequestTick();
        }
    }

    private void AttachHostWindow()
    {
        DetachHostWindow();
        _hostWindow = Window.GetWindow(this);
        if (_hostWindow is null)
            return;

        _hostWindow.StateChanged += OnHostWindowStateChanged;
        _hostWindow.Activated += OnHostWindowActivityChanged;
        _hostWindow.Deactivated += OnHostWindowActivityChanged;
        _hostWindow.IsVisibleChanged += OnHostWindowVisibilityChanged;
    }

    private void DetachHostWindow()
    {
        if (_hostWindow is null)
            return;

        _hostWindow.StateChanged -= OnHostWindowStateChanged;
        _hostWindow.Activated -= OnHostWindowActivityChanged;
        _hostWindow.Deactivated -= OnHostWindowActivityChanged;
        _hostWindow.IsVisibleChanged -= OnHostWindowVisibilityChanged;
        _hostWindow = null;
    }

    private void OnHostWindowStateChanged(object? sender, EventArgs e)
    {
        if (_hostWindow?.WindowState == WindowState.Minimized)
            ReleaseBitmaps();
        else if (Data is { } data && ActualWidth > 1 && ActualHeight > 1)
            ScheduleRasterAll(data, synchronousIfEmpty: true);

        ChartAnimationScheduler.RequestTick();
    }

    private void OnHostWindowActivityChanged(object? sender, EventArgs e) =>
        ChartAnimationScheduler.RequestTick();

    private void OnHostWindowVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_hostWindow is { IsVisible: false })
            ReleaseBitmaps();
        ChartAnimationScheduler.RequestTick();
    }

    private static void OnDataChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((SmoothTimePlot)d).HandleDataChanged(e.NewValue as ChartPlotSnapshot);

    private static void OnStyleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((SmoothTimePlot)d).HandleStyleChanged();

    private void HandleStyleChanged()
    {
        _lastReferenceBrush = null;
        if (Data is { } data && ActualWidth > 1 && ActualHeight > 1)
        {
            ScheduleRasterAll(data, synchronousIfEmpty: ChartMotionSettings.ForceOff);
            ApplyTransforms(data, _displayedEndMs > 0 ? _displayedEndMs : data.WindowEndMs, Stopwatch.GetTimestamp());
        }
    }

    private void HandleDataChanged(ChartPlotSnapshot? data)
    {
        if (data is null)
        {
            CancelPendingRasters();
            ReleaseBitmaps();
            _clock.Reset();
            _displayedEndMs = 0;
            return;
        }

        var nowTicks = Stopwatch.GetTimestamp();
        var mode = ChartMotionSettings.EffectiveMode;
        _clock.Mode = mode;

        var sameSeries = data.ContentKey == _lastContentKey && _lastContentKey != 0;
        var sameSpan = Math.Abs(data.SpanMs - _lastSpanMs) < 1.0;
        var continuous = sameSeries && sameSpan;

        if (!sameSeries)
            _clock.Reset();

        _lastContentKey = data.ContentKey;
        _lastSpanMs = data.SpanMs;

        var wallNowMs = ChartPlotSnapshot.NowChartMs(nowTicks);
        if (data.LatestSampleMs > 0)
        {
            // Keep wall clock aligned with the data's own reference frame if captured/synthetic.
            var effectiveWall = Math.Abs(wallNowMs - data.WindowEndMs) > 60_000.0
                ? data.WindowEndMs
                : wallNowMs;

            _clock.Accept(data.LatestSampleMs, data.IntervalMs, data.OldestSampleMs, nowTicks, effectiveWall);
        }

        _displayedEndMs = data.LatestSampleMs > 0 ? _clock.EndMs(nowTicks) : data.WindowEndMs;
        _lastPixelQuantizedEndMs = double.NaN;

        var animateScale = continuous && mode != ChartMotionMode.Off && IsLoaded && IsVisible;
        SyncScaleGroups(data, animateScale, nowTicks);

        if (ActualWidth > 1 && ActualHeight > 1)
        {
            var syncFirst = ChartMotionSettings.ForceOff || !HasAnyDisplayedLayer();
            ScheduleRasterAll(data, synchronousIfEmpty: syncFirst);
            ApplyTransforms(data, _displayedEndMs, nowTicks);
        }

        if (IsHoverActive)
            HoverFrameTick?.Invoke(this, EventArgs.Empty);

        ChartAnimationScheduler.RequestTick();
    }

    private void SyncScaleGroups(ChartPlotSnapshot data, bool animateScale, long nowTicks)
    {
        // Discover distinct scale groups in declaration order.
        var activeGroups = new List<int>(2);
        for (var i = 0; i < data.Series.Count; i++)
        {
            var group = data.Series[i].ScaleGroup;
            if (!activeGroups.Contains(group))
                activeGroups.Add(group);
        }

        // Remove stale scale groups no longer present.
        for (var i = _orderedLayers.Count - 1; i >= 0; i--)
        {
            var slot = _orderedLayers[i];
            if (!activeGroups.Contains(slot.ScaleGroup))
            {
                slot.PendingCts?.Cancel();
                slot.PendingCts?.Dispose();
                slot.PendingCts = null;
                _visuals.Remove(slot.Visual);
                _layers.Remove(slot.ScaleGroup);
                _orderedLayers.RemoveAt(i);
            }
        }

        // Ensure each active group has a visual slot (kept behind _referenceVisual) and updated scale.
        for (var gIdx = 0; gIdx < activeGroups.Count; gIdx++)
        {
            var group = activeGroups[gIdx];
            if (!_layers.TryGetValue(group, out var slot))
            {
                slot = new LayerSlot(group);
                _layers[group] = slot;
                _orderedLayers.Add(slot);
                // Insert before _referenceVisual so the dashed limit line draws on top of area/curve.
                var refIndex = _visuals.IndexOf(_referenceVisual);
                _visuals.Insert(refIndex >= 0 ? refIndex : _visuals.Count, slot.Visual);
            }

            var groupMin = double.PositiveInfinity;
            var groupMax = double.NegativeInfinity;
            for (var i = 0; i < data.Series.Count; i++)
            {
                var s = data.Series[i];
                if (s.ScaleGroup != group) continue;
                if (s.Min < groupMin) groupMin = s.Min;
                if (s.Max > groupMax) groupMax = s.Max;
            }

            if (double.IsFinite(groupMin) && double.IsFinite(groupMax) && groupMax > groupMin)
                slot.Scale.SetTarget(groupMin, groupMax, animateScale, nowTicks);
        }
    }

    private void ScheduleRasterAll(ChartPlotSnapshot data, bool synchronousIfEmpty)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 1 || height <= 1)
            return;

        var dpi = GetDpiScale();
        var primaryColor = ExtractColor(PrimaryBrush);
        var secondaryColor = ExtractColor(SecondaryBrush);
        var stroke = Math.Max(0.75, StrokeThickness);

        // Anchor the rasterized window to the latest sample so the overscan covers both scroll
        // lag and upcoming glide cleanly.
        var geomEnd = data.LatestSampleMs > 0 ? data.LatestSampleMs : data.WindowEndMs;
        var geomStart = geomEnd - data.SpanMs;

        for (var gIdx = 0; gIdx < _orderedLayers.Count; gIdx++)
        {
            var slot = _orderedLayers[gIdx];
            var groupSeries = new List<ChartSeriesSnapshot>(2);
            ulong seriesHash = 0;
            var drawnMin = double.PositiveInfinity;
            var drawnMax = double.NegativeInfinity;

            for (var i = 0; i < data.Series.Count; i++)
            {
                var s = data.Series[i];
                if (s.ScaleGroup != slot.ScaleGroup)
                    continue;

                groupSeries.Add(s);
                if (s.Min < drawnMin) drawnMin = s.Min;
                if (s.Max > drawnMax) drawnMax = s.Max;
                seriesHash = ChartPlotSnapshot.CombineHash(
                    seriesHash,
                    s.ContentKey,
                    s.GeometryHash,
                    (ulong)(s.Visible ? 1 : 0),
                    (ulong)BitConverter.DoubleToInt64Bits(s.FillOpacity),
                    (ulong)(s.Dashed ? 1 : 0));
            }

            if (groupSeries.Count == 0 || !double.IsFinite(drawnMin) || !double.IsFinite(drawnMax) || drawnMax <= drawnMin)
            {
                ClearLayerVisual(slot);
                continue;
            }

            var revisionKey = ChartPlotSnapshot.CombineHash(
                data.ContentKey,
                (ulong)slot.ScaleGroup,
                seriesHash,
                (ulong)BitConverter.DoubleToInt64Bits(geomStart),
                (ulong)BitConverter.DoubleToInt64Bits(data.SpanMs),
                (ulong)BitConverter.DoubleToInt64Bits(drawnMin),
                (ulong)BitConverter.DoubleToInt64Bits(drawnMax),
                (ulong)BitConverter.DoubleToInt64Bits(Math.Round(width, 2)),
                (ulong)BitConverter.DoubleToInt64Bits(Math.Round(height, 2)),
                (ulong)BitConverter.DoubleToInt64Bits(dpi),
                (ulong)BitConverter.DoubleToInt64Bits(stroke),
                PackColor(primaryColor),
                PackColor(secondaryColor));

            if (slot.Current?.RevisionKey == revisionKey)
                continue;

            if (slot.PendingCts is not null && slot.RequestedRevision == revisionKey)
                continue;

            // Cancel stale work for another revision/size/series.
            if (slot.PendingCts is not null)
            {
                slot.PendingCts.Cancel();
                slot.PendingCts.Dispose();
                slot.PendingCts = null;
            }

            // Never leave an unrelated series' bitmap on screen while a new content key renders.
            if (slot.Current is not null && slot.Current.ContentKey != data.ContentKey)
                ClearLayerVisual(slot);

            var request = new ChartRasterizer.RasterRequest(
                slot.ScaleGroup,
                groupSeries,
                geomStart,
                data.SpanMs,
                data.IntervalMs,
                drawnMin,
                drawnMax,
                width,
                height,
                dpi,
                stroke,
                primaryColor,
                secondaryColor,
                data.ContentKey,
                revisionKey);

            slot.RequestedRevision = revisionKey;
            slot.RequestedContent = data.ContentKey;

            if (ChartMotionSettings.ForceOff || (synchronousIfEmpty && slot.Current is null))
            {
                var layer = ChartRasterizer.Rasterize(request, CancellationToken.None);
                ApplyRasterResult(slot, revisionKey, data.ContentKey, layer);
                continue;
            }

            var cts = new CancellationTokenSource();
            slot.PendingCts = cts;
            var token = cts.Token;

            _ = Task.Run(() => ChartRasterizer.Rasterize(request, token), token)
                .ContinueWith(task =>
                {
                    if (token.IsCancellationRequested || task.IsCanceled || task.IsFaulted)
                        return;

                    var result = task.Result;
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (token.IsCancellationRequested || !ReferenceEquals(slot.PendingCts, cts))
                            return;

                        slot.PendingCts = null;
                        cts.Dispose();
                        ApplyRasterResult(slot, revisionKey, data.ContentKey, result);
                    });
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private void ApplyRasterResult(LayerSlot slot, ulong revisionKey, ulong contentKey, ChartRasterLayer? layer)
    {
        if (slot.RequestedContent != contentKey && layer is not null)
            return;

        if (slot.RequestedRevision != revisionKey && layer is null)
            return;

        if (layer is null)
        {
            ClearLayerVisual(slot);
            return;
        }

        slot.Current = layer;
        using (var dc = slot.Visual.RenderOpen())
        {
            dc.DrawImage(layer.Image, new Rect(0, 0, layer.WidthDip, layer.HeightDip));
        }

        if (Data is { } data)
        {
            var nowTicks = Stopwatch.GetTimestamp();
            var endMs = _displayedEndMs > 0 ? _displayedEndMs : data.WindowEndMs;
            ApplyLayerTransform(slot, data, endMs, nowTicks);
            UpdateReferenceLine(data, nowTicks);
        }
    }

    private void ApplyTransforms(ChartPlotSnapshot data, double endMs, long nowTicks)
    {
        for (var i = 0; i < _orderedLayers.Count; i++)
            ApplyLayerTransform(_orderedLayers[i], data, endMs, nowTicks);

        UpdateReferenceLine(data, nowTicks);
    }

    private void ApplyLayerTransform(LayerSlot slot, ChartPlotSnapshot data, double endMs, long nowTicks)
    {
        var layer = slot.Current;
        if (layer is null || ActualWidth <= 1 || ActualHeight <= 1 || data.SpanMs <= 0)
            return;

        var width = ActualWidth;
        var height = ActualHeight;

        var scaleX = (width / Math.Max(1.0, layer.PlotWidth)) * (layer.SpanMs / data.SpanMs);
        var timeShiftX = ((layer.GeometryStartMs - (endMs - data.SpanMs)) / data.SpanMs) * width;
        var offsetX = timeShiftX + (layer.OffsetX * scaleX);

        var sizeScaleY = height / Math.Max(1.0, layer.PlotHeight);
        var (rescaleY, rescaleTranslateY) = slot.Scale.ComputeTransform(
            layer.DrawnMin,
            layer.DrawnMax,
            height,
            layer.StrokeWidth,
            nowTicks);

        var totalScaleY = sizeScaleY * rescaleY;
        var offsetY = rescaleTranslateY;

        if (!double.IsFinite(scaleX) || !double.IsFinite(totalScaleY) ||
            !double.IsFinite(offsetX) || !double.IsFinite(offsetY))
            return;

        slot.Transform.Matrix = new Matrix(scaleX, 0.0, 0.0, totalScaleY, offsetX, offsetY);
    }

    private void UpdateReferenceLine(ChartPlotSnapshot data, long nowTicks)
    {
        if (data.ReferenceValue is not { } refVal || refVal <= 0 || ActualWidth <= 1 || ActualHeight <= 1)
        {
            if (_lastReferenceWidth >= 0)
            {
                using (_referenceVisual.RenderOpen()) { }
                _lastReferenceWidth = -1;
            }
            return;
        }

        var brush = ReferenceBrush;
        if (brush is null)
            return;

        if (Math.Abs(ActualWidth - _lastReferenceWidth) > 0.5 || !ReferenceEquals(_lastReferenceBrush, brush))
        {
            var pen = new Pen(brush, 1.0)
            {
                DashStyle = new DashStyle([3.0, 3.0], 0.0)
            };
            if (pen.CanFreeze) pen.Freeze();

            using (var dc = _referenceVisual.RenderOpen())
            {
                dc.DrawLine(pen, new Point(0, 0), new Point(ActualWidth, 0));
            }

            _lastReferenceWidth = ActualWidth;
            _lastReferenceBrush = brush;
        }

        double y;
        if (_layers.TryGetValue(data.ReferenceScaleGroup, out var slot))
        {
            y = slot.Scale.ValueToScreenY(refVal, ActualHeight, StrokeThickness, nowTicks);
        }
        else
        {
            y = ActualHeight;
        }

        _referenceTransform.Y = Math.Round(Math.Clamp(y, 0.5, ActualHeight - 0.5)) - 0.5;
    }

    private void ClearLayerVisual(LayerSlot slot)
    {
        slot.Current = null;
        using (slot.Visual.RenderOpen()) { }
    }

    private void CancelPendingRasters()
    {
        for (var i = 0; i < _orderedLayers.Count; i++)
        {
            var slot = _orderedLayers[i];
            if (slot.PendingCts is null) continue;
            slot.PendingCts.Cancel();
            slot.PendingCts.Dispose();
            slot.PendingCts = null;
        }
    }

    private void ReleaseBitmaps()
    {
        CancelPendingRasters();
        for (var i = 0; i < _orderedLayers.Count; i++)
            ClearLayerVisual(_orderedLayers[i]);
    }

    private bool HasAnyDisplayedLayer()
    {
        for (var i = 0; i < _orderedLayers.Count; i++)
        {
            if (_orderedLayers[i].Current is not null)
                return true;
        }
        return false;
    }

    private double GetReferenceGeometryStartMs(ChartPlotSnapshot data)
    {
        for (var i = 0; i < _orderedLayers.Count; i++)
        {
            if (_orderedLayers[i].Current is { } current)
                return current.GeometryStartMs;
        }

        var end = data.LatestSampleMs > 0 ? data.LatestSampleMs : data.WindowEndMs;
        return end - data.SpanMs;
    }

    private double GetDpiScale()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        return dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
    }

    private static Color ExtractColor(Brush? brush) =>
        brush switch
        {
            SolidColorBrush solid => Color.FromArgb(
                (byte)Math.Clamp(Math.Round(solid.Color.A * solid.Opacity), 0, 255),
                solid.Color.R,
                solid.Color.G,
                solid.Color.B),
            GradientBrush grad when grad.GradientStops.Count > 0 => grad.GradientStops[0].Color,
            _ => Colors.Transparent
        };

    private static ulong PackColor(Color c) =>
        ((ulong)c.A << 24) | ((ulong)c.R << 16) | ((ulong)c.G << 8) | c.B;
}
