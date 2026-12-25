using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using Nitrous.Managers;

namespace Nitrous.Ui;

/// <summary>
/// Pure window show/hide fade math ported from Argus (<c>src-gpui/src/window_motion.rs</c>).
/// </summary>
internal static class WindowFadeMath
{
    public const double ShowDurationMs = 180.0;
    public const double HideDurationMs = 140.0;
    public const double ShowGuardMs = 450.0;
    public const double HideGuardMs = 300.0;

    public static double ComputeDurationMs(byte fromAlpha, byte targetAlpha, bool showing)
    {
        var distance = Math.Abs(targetAlpha - fromAlpha);
        if (distance == 0)
            return 0.0;

        return distance * (showing ? ShowDurationMs : HideDurationMs) / 255.0;
    }

    public static (byte Alpha, bool Done) SampleAlpha(
        byte fromAlpha,
        byte targetAlpha,
        bool showing,
        double elapsedMs,
        double durationMs)
    {
        if (durationMs <= 0.0 || elapsedMs >= durationMs)
            return (targetAlpha, true);

        var progress = Math.Clamp(elapsedMs / durationMs, 0.0, 1.0);
        // Show: quick start with soft cubic-out arrival. Hide: gentle quadratic drop.
        var eased = showing
            ? 1.0 - Math.Pow(1.0 - progress, 3.0)
            : progress * progress;
        var alpha = fromAlpha + ((targetAlpha - fromAlpha) * eased);
        return ((byte)Math.Clamp(Math.Round(alpha), 0.0, 255.0), false);
    }
}

/// <summary>
/// Persisted toggle for smooth window open/close fades across both dashboards.
/// Defaults to on and follows Windows Animation effects.
/// </summary>
internal static class WindowTransitionSettings
{
    private const string SettingKey = "WindowTransitions";
    private static bool? _cachedSaved;

    /// <summary>Set true by <see cref="UiCapture"/> so offscreen captures never fade.</summary>
    public static volatile bool ForceOff;

    public static bool SavedEnabled =>
        _cachedSaved ??= SettingsManager.Get(SettingKey, 1) == 1;

    public static bool Reload()
    {
        var loaded = SettingsManager.Get(SettingKey, 1) == 1;
        _cachedSaved = loaded;
        return loaded;
    }

    public static bool EffectiveEnabled =>
        !ForceOff && SystemParameters.ClientAreaAnimation && SavedEnabled;

    public static void Save(bool enabled)
    {
        _cachedSaved = enabled;
        SettingsManager.Save(SettingKey, enabled ? 1 : 0);
    }
}

/// <summary>
/// Per-window fade driver backed by <see cref="CompositionTarget.Rendering"/>.
/// Latches start time on the first rendered frame so synchronous startup work never eats the fade,
/// caps runaway durations with a guard timeout, and detaches completely when idle.
/// </summary>
internal sealed class WindowFadeController
{
    private byte _fromAlpha;
    private byte _targetAlpha;
    private bool _showing;
    private double _durationMs;
    private double _guardMs;
    private long _startTicks;
    private long _createdTicks;
    private bool _started;
    private bool _active;
    private bool _hooked;
    private TimeSpan _lastRenderingTime = TimeSpan.MinValue;
    private Action<byte>? _applyAlpha;
    private Action? _onCompleted;

    public bool IsActive => _active;
    public byte CurrentAlpha { get; private set; } = 255;

    public void Start(
        byte fromAlpha,
        byte targetAlpha,
        bool showing,
        Action<byte> applyAlpha,
        Action? onCompleted = null)
    {
        _fromAlpha = fromAlpha;
        _targetAlpha = targetAlpha;
        _showing = showing;
        _durationMs = WindowFadeMath.ComputeDurationMs(fromAlpha, targetAlpha, showing);
        _guardMs = showing ? WindowFadeMath.ShowGuardMs : WindowFadeMath.HideGuardMs;
        _createdTicks = Stopwatch.GetTimestamp();
        _startTicks = 0;
        _started = false;
        _applyAlpha = applyAlpha;
        _onCompleted = onCompleted;
        CurrentAlpha = fromAlpha;

        if (_durationMs <= 0.0)
        {
            _active = false;
            Unhook();
            CurrentAlpha = targetAlpha;
            applyAlpha(targetAlpha);
            var done = _onCompleted;
            _onCompleted = null;
            _applyAlpha = null;
            done?.Invoke();
            return;
        }

        _active = true;
        applyAlpha(fromAlpha);
        Hook();
    }

    public void Cancel()
    {
        _active = false;
        _applyAlpha = null;
        _onCompleted = null;
        Unhook();
    }

    private void Hook()
    {
        if (_hooked)
            return;

        _hooked = true;
        _lastRenderingTime = TimeSpan.MinValue;
        CompositionTarget.Rendering += OnRendering;
    }

    private void Unhook()
    {
        if (!_hooked)
            return;

        _hooked = false;
        _lastRenderingTime = TimeSpan.MinValue;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (e is RenderingEventArgs args)
        {
            if (args.RenderingTime == _lastRenderingTime)
                return;
            _lastRenderingTime = args.RenderingTime;
        }

        if (!_active)
        {
            Unhook();
            return;
        }

        var nowTicks = Stopwatch.GetTimestamp();
        var freq = (double)Stopwatch.Frequency;
        if (!_started)
        {
            _started = true;
            _startTicks = nowTicks;
        }

        var elapsedMs = (nowTicks - _startTicks) * 1000.0 / freq;
        var wallMs = (nowTicks - _createdTicks) * 1000.0 / freq;
        var (alpha, done) = wallMs >= _guardMs
            ? (_targetAlpha, true)
            : WindowFadeMath.SampleAlpha(_fromAlpha, _targetAlpha, _showing, elapsedMs, _durationMs);

        CurrentAlpha = alpha;
        _applyAlpha?.Invoke(alpha);

        if (!done)
            return;

        var completed = _onCompleted;
        Cancel();
        completed?.Invoke();
    }
}
