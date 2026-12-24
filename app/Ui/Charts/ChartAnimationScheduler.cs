using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Nitrous.Managers;

namespace Nitrous.Ui.Charts;

/// <summary>Global configuration for chart animations (persisted setting + capture override).</summary>
internal static class ChartMotionSettings
{
    private const string SettingKey = "ChartAnimationMode";

    /// <summary>
    /// Set true by <see cref="UiCapture"/> so offscreen screenshots render synchronously at the
    /// latest sample with zero scroll lag.
    /// </summary>
    public static volatile bool ForceOff;

    public static ChartMotionMode SavedMode =>
        Parse(SettingsManager.Get(SettingKey, nameof(ChartMotionMode.Balanced)));

    public static ChartMotionMode EffectiveMode
    {
        get
        {
            if (ForceOff || !SystemParameters.ClientAreaAnimation)
                return ChartMotionMode.Off;

            return SavedMode;
        }
    }

    public static void Save(ChartMotionMode mode)
    {
        SettingsManager.Save(SettingKey, mode.ToString());
        ChartAnimationScheduler.NotifyModeChanged();
    }

    public static ChartMotionMode Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return ChartMotionMode.Balanced;

        return value.Trim().ToLowerInvariant() switch
        {
            "smooth" or "fluid" => ChartMotionMode.Smooth,
            "balanced" => ChartMotionMode.Balanced,
            "powersaving" or "power-saving" or "pixel" => ChartMotionMode.PowerSaving,
            "off" or "none" or "false" or "0" => ChartMotionMode.Off,
            _ => ChartMotionMode.Balanced
        };
    }
}

/// <summary>Interface implemented by live charts managed by <see cref="ChartAnimationScheduler"/>.</summary>
internal interface IChartAnimatable
{
    bool IsAnimationEligible { get; }
    bool IsHostActiveOrHovered { get; }
    bool IsRescaling(long nowTicks);
    bool IsMoving(long nowTicks);
    double? NextPixelDelayMs(long nowTicks);
    void AdvanceFrame(long nowTicks, ChartMotionMode frameMode);
    void OnMotionModeChanged();
}

/// <summary>
/// Single shared frame/timer scheduler for all live charts on the UI thread (port of Argus's
/// <c>ChartLayer</c> tick scheduling in <c>charts.rs:schedule_chart_tick</c>).
///
/// Completely detaches from <see cref="CompositionTarget.Rendering"/> and stops its timer whenever
/// no chart is actively moving or rescaling, keeping idle and minimized CPU cost at zero.
/// </summary>
internal static class ChartAnimationScheduler
{
    // Cap Balanced mode to ~60 Hz (15.5 ms threshold avoids jittery misses on 60 Hz panels while
    // skipping intermediate vblanks on 120/144/165/240 Hz displays).
    private static readonly long BalancedMinStepTicks =
        (long)(Stopwatch.Frequency * (15.5 / 1000.0));

    private static readonly List<IChartAnimatable> Plots = new(6);
    private static bool _renderingHooked;
    private static long _lastBalancedTicks;
    private static TimeSpan _lastRenderingTime = TimeSpan.MinValue;
    private static DispatcherTimer? _pixelTimer;

    public static void Register(IChartAnimatable plot)
    {
        if (!Plots.Contains(plot))
            Plots.Add(plot);
        EnsureScheduled();
    }

    public static void Unregister(IChartAnimatable plot)
    {
        Plots.Remove(plot);
        if (Plots.Count == 0)
            StopAll();
        else
            EnsureScheduled();
    }

    /// <summary>Called when a chart receives new data, starts rescaling, or becomes visible.</summary>
    public static void RequestTick() => EnsureScheduled();

    /// <summary>Applies a new <see cref="ChartMotionSettings"/> mode immediately to every live chart.</summary>
    public static void NotifyModeChanged()
    {
        for (var i = 0; i < Plots.Count; i++)
            Plots[i].OnMotionModeChanged();

        EnsureScheduled();
    }

    private static void EnsureScheduled()
    {
        if (Plots.Count == 0)
        {
            StopAll();
            return;
        }

        var mode = ChartMotionSettings.EffectiveMode;
        if (mode == ChartMotionMode.Off)
        {
            StopAll();
            return;
        }

        var nowTicks = Stopwatch.GetTimestamp();
        var needFrameHook = false;
        var minPixelDelay = double.PositiveInfinity;

        for (var i = 0; i < Plots.Count; i++)
        {
            var plot = Plots[i];
            if (!plot.IsAnimationEligible)
                continue;

            var rescaling = plot.IsRescaling(nowTicks);
            var moving = plot.IsMoving(nowTicks);
            if (!rescaling && !moving)
                continue;

            // Rescale transitions always run smoothly (~60 Hz) for their 420 ms lifetime;
            // horizontal glide follows the configured cadence and steps down to 1-px wakeup when
            // the window is unfocused (e.g. watched on a second monitor).
            var effective = rescaling
                ? (mode == ChartMotionMode.Smooth ? ChartMotionMode.Smooth : ChartMotionMode.Balanced)
                : ResolvePlotCadence(mode, plot.IsHostActiveOrHovered);

            if (effective is ChartMotionMode.Smooth or ChartMotionMode.Balanced)
            {
                needFrameHook = true;
            }
            else if (effective == ChartMotionMode.PowerSaving)
            {
                var delay = plot.NextPixelDelayMs(nowTicks);
                if (delay is { } ms && ms < minPixelDelay)
                    minPixelDelay = ms;
            }
        }

        if (needFrameHook)
        {
            StopPixelTimer();
            HookRendering();
        }
        else
        {
            UnhookRendering();
            if (double.IsFinite(minPixelDelay))
                ArmPixelTimer(minPixelDelay);
            else
                StopPixelTimer();
        }
    }

    private static ChartMotionMode ResolvePlotCadence(ChartMotionMode configured, bool hostActiveOrHovered) =>
        configured switch
        {
            // Smooth follows the display refresh rate whenever the window is visible (even unfocused
            // on a second monitor, matching Argus), stopping only when minimized or hidden.
            ChartMotionMode.Smooth => ChartMotionMode.Smooth,
            ChartMotionMode.Balanced => hostActiveOrHovered ? ChartMotionMode.Balanced : ChartMotionMode.PowerSaving,
            ChartMotionMode.PowerSaving => ChartMotionMode.PowerSaving,
            _ => ChartMotionMode.Off
        };

    private static void HookRendering()
    {
        if (_renderingHooked)
            return;

        _renderingHooked = true;
        _lastBalancedTicks = 0;
        _lastRenderingTime = TimeSpan.MinValue;
        CompositionTarget.Rendering += OnRendering;
    }

    private static void UnhookRendering()
    {
        if (!_renderingHooked)
            return;

        _renderingHooked = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private static void ArmPixelTimer(double delayMs)
    {
        var clamped = Math.Clamp(delayMs, 16.0, 2000.0);
        if (_pixelTimer is null)
        {
            _pixelTimer = new DispatcherTimer(DispatcherPriority.Render);
            _pixelTimer.Tick += OnPixelTimerTick;
        }

        var target = TimeSpan.FromMilliseconds(clamped);
        if (!_pixelTimer.IsEnabled || Math.Abs((_pixelTimer.Interval - target).TotalMilliseconds) > 8.0)
        {
            _pixelTimer.Stop();
            _pixelTimer.Interval = target;
            _pixelTimer.Start();
        }
    }

    private static void StopPixelTimer()
    {
        if (_pixelTimer is { IsEnabled: true })
            _pixelTimer.Stop();
    }

    private static void StopAll()
    {
        UnhookRendering();
        StopPixelTimer();
    }

    private static void OnRendering(object? sender, EventArgs e)
    {
        // WPF can raise Rendering twice for the same composition pass; skip duplicates.
        if (e is RenderingEventArgs args)
        {
            if (args.RenderingTime == _lastRenderingTime)
                return;
            _lastRenderingTime = args.RenderingTime;
        }

        var mode = ChartMotionSettings.EffectiveMode;
        if (mode == ChartMotionMode.Off || Plots.Count == 0)
        {
            StopAll();
            return;
        }

        var nowTicks = Stopwatch.GetTimestamp();
        var anySmooth = false;
        var balancedDue = _lastBalancedTicks == 0 || (nowTicks - _lastBalancedTicks) >= BalancedMinStepTicks;

        for (var i = 0; i < Plots.Count; i++)
        {
            var plot = Plots[i];
            if (!plot.IsAnimationEligible)
                continue;

            var rescaling = plot.IsRescaling(nowTicks);
            var moving = plot.IsMoving(nowTicks);
            if (!rescaling && !moving)
                continue;

            var effective = rescaling
                ? (mode == ChartMotionMode.Smooth ? ChartMotionMode.Smooth : ChartMotionMode.Balanced)
                : ResolvePlotCadence(mode, plot.IsHostActiveOrHovered);

            if (effective == ChartMotionMode.Smooth)
            {
                anySmooth = true;
                plot.AdvanceFrame(nowTicks, ChartMotionMode.Smooth);
            }
            else if (effective == ChartMotionMode.Balanced && balancedDue)
            {
                plot.AdvanceFrame(nowTicks, ChartMotionMode.Balanced);
            }
            else if (effective == ChartMotionMode.PowerSaving && balancedDue)
            {
                if (plot.NextPixelDelayMs(nowTicks) is <= 1.0)
                    plot.AdvanceFrame(nowTicks, ChartMotionMode.PowerSaving);
            }
        }

        if (balancedDue && !anySmooth)
            _lastBalancedTicks = nowTicks;
        else if (balancedDue)
            _lastBalancedTicks = nowTicks;

        EnsureScheduled();
    }

    private static void OnPixelTimerTick(object? sender, EventArgs e)
    {
        StopPixelTimer();

        var mode = ChartMotionSettings.EffectiveMode;
        if (mode == ChartMotionMode.Off || Plots.Count == 0)
            return;

        var nowTicks = Stopwatch.GetTimestamp();
        for (var i = 0; i < Plots.Count; i++)
        {
            var plot = Plots[i];
            if (!plot.IsAnimationEligible)
                continue;

            if (plot.IsMoving(nowTicks) || plot.IsRescaling(nowTicks))
                plot.AdvanceFrame(nowTicks, ChartMotionMode.PowerSaving);
        }

        EnsureScheduled();
    }
}
