using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Nitrous.Managers;

using ComboBox = System.Windows.Controls.ComboBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using KeyEventHandler = System.Windows.Input.KeyEventHandler;
using PasswordBox = System.Windows.Controls.PasswordBox;
using Point = System.Windows.Point;
using RangeBase = System.Windows.Controls.Primitives.RangeBase;
using ScrollBar = System.Windows.Controls.Primitives.ScrollBar;
using Selector = System.Windows.Controls.Primitives.Selector;
using TextBoxBase = System.Windows.Controls.Primitives.TextBoxBase;

namespace Nitrous.Ui;

/// <summary>
/// Persisted feel preset for <see cref="SmoothWheel"/>. Cached in memory so scroll events never hit
/// the registry.
/// </summary>
internal static class SmoothScrollSettings
{
    private const string SettingKey = "SmoothScrollMode";
    private static SmoothScrollMode? _cachedSavedMode;

    public static SmoothScrollMode SavedMode =>
        _cachedSavedMode ??= Parse(SettingsManager.Get(SettingKey, nameof(SmoothScrollMode.Smooth)));

    public static SmoothScrollMode Reload()
    {
        var loaded = Parse(SettingsManager.Get(SettingKey, nameof(SmoothScrollMode.Smooth)));
        _cachedSavedMode = loaded;
        return loaded;
    }

    public static SmoothScrollMode EffectiveMode =>
        !SystemParameters.ClientAreaAnimation ? SmoothScrollMode.Off : SavedMode;

    public static void Save(SmoothScrollMode mode)
    {
        _cachedSavedMode = mode;
        SettingsManager.Save(SettingKey, mode.ToString());
        SmoothWheel.OnModeChanged();
    }

    public static SmoothScrollMode Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return SmoothScrollMode.Smooth;

        return value.Trim().ToLowerInvariant() switch
        {
            "snappy" or "fast" or "crisp" => SmoothScrollMode.Snappy,
            "gentle" or "soft" or "slow" => SmoothScrollMode.Gentle,
            "off" or "none" or "false" or "0" => SmoothScrollMode.Off,
            "smooth" or "default" => SmoothScrollMode.Smooth,
            _ => SmoothScrollMode.Smooth
        };
    }
}

/// <summary>
/// Argus-style smooth scrolling for every <see cref="ScrollViewer"/> in every dashboard window:
/// discrete wheel notches and PageUp/PageDown/Home/End glide on a 3rd-order critically damped
/// spring (~170 ms settle, zero initial jolt, even velocity on continuous wheel turning, instant
/// reversal without whip), while precision touchpads pass straight through without double smoothing.
///
/// Pure WPF + managed C# with zero GPU/dGPU/DirectComposition calls and zero idle cost: the
/// <see cref="CompositionTarget.Rendering"/> hook exists only while a glide is actively running.
/// Reduced motion (<see cref="SystemParameters.ClientAreaAnimation"/>) and multiline text boxes
/// keep stock scrolling.
/// </summary>
internal static class SmoothWheel
{
    private static bool _installed;
    private static ScrollViewer? _target;
    private static SmoothScrollGlide _glide;
    private static WheelInputClassifier _classifier;
    private static double _layoutScale = 1.0;
    private static double _deviceScale = 1.0;
    private static bool _renderingHooked;
    private static TimeSpan _lastRenderingTime = TimeSpan.MinValue;

    public static void Install()
    {
        if (_installed)
            return;

        _installed = true;
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewMouseWheelEvent,
            new MouseWheelEventHandler(OnWheel), false);
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewKeyDownEvent,
            new KeyEventHandler(OnKeyDown), false);
    }

    internal static void OnModeChanged()
    {
        if (SmoothScrollSettings.EffectiveMode == SmoothScrollMode.Off)
            Stop();
    }

    private static void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || e.Delta == 0 || Keyboard.Modifiers != ModifierKeys.None)
            return;

        var mode = SmoothScrollSettings.EffectiveMode;
        if (mode == SmoothScrollMode.Off)
            return;

        var omega = SmoothScrollMath.OmegaFor(mode);
        var now = NowSeconds();
        var kind = _classifier.Classify(e.Delta, now);

        DependencyObject? node = e.OriginalSource as DependencyObject;
        while (node is not null)
        {
            var sv = Find<ScrollViewer>(node);
            if (sv is null)
                return;

            // Keep stock scrolling for scrollable multiline text boxes; pass through non-scrollable
            // single-line TextBox PART_ContentHosts so the outer page still scrolls.
            if (HasAncestor<TextBoxBase>(sv))
            {
                if (sv.ScrollableHeight > 0 && sv.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled)
                    return;

                node = GetParent(sv);
                continue;
            }

            if (sv.ScrollableHeight <= 0 || sv.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled)
            {
                node = GetParent(sv);
                continue;
            }

            var (layoutScale, deviceScale) = GetVerticalScales(sv);
            var delta = SmoothScrollMath.ComputeWheelStep(
                e.Delta,
                SystemParameters.WheelScrollLines,
                sv.ViewportHeight,
                layoutScale,
                deviceScale);
            if (Math.Abs(delta) < 1e-6)
                return;

            if (kind == WheelInputKind.Precision)
            {
                double baseOffset;
                if (ReferenceEquals(sv, _target) && _glide.IsActive)
                {
                    baseOffset = _glide.To;
                    Stop();
                }
                else
                {
                    baseOffset = sv.VerticalOffset;
                }

                var next = Math.Clamp(baseOffset + delta, 0.0, sv.ScrollableHeight);
                if (Math.Abs(next - sv.VerticalOffset) < 1e-6)
                {
                    node = GetParent(sv);
                    continue;
                }

                e.Handled = true;
                sv.ScrollToVerticalOffset(next);
                return;
            }

            if (TryStartNotchGlide(sv, delta, isAbsolute: false, absoluteTarget: 0.0, now, layoutScale, deviceScale, omega, out var handled))
            {
                e.Handled = handled;
                return;
            }

            node = GetParent(sv);
        }
    }

    private static void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || Keyboard.Modifiers != ModifierKeys.None)
            return;

        var mode = SmoothScrollSettings.EffectiveMode;
        if (mode == SmoothScrollMode.Off)
            return;

        if (e.Key is not (Key.PageUp or Key.PageDown or Key.Home or Key.End))
            return;

        var omega = SmoothScrollMath.OmegaFor(mode);

        if (e.OriginalSource is DependencyObject source &&
            (HasAncestor<TextBoxBase>(source) ||
             HasAncestor<PasswordBox>(source) ||
             HasAncestor<Controls.HotkeyCaptureBox>(source) ||
             HasAncestor<ComboBox>(source) ||
             HasAncestor<Selector>(source) ||
             HasAncestor<RangeBase>(source)))
        {
            return;
        }

        DependencyObject? node = e.OriginalSource as DependencyObject;
        while (node is not null)
        {
            var sv = Find<ScrollViewer>(node);
            if (sv is null)
                return;

            if (HasAncestor<TextBoxBase>(sv) ||
                sv.ScrollableHeight <= 0 ||
                sv.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled)
            {
                node = GetParent(sv);
                continue;
            }

            var (layoutScale, deviceScale) = GetVerticalScales(sv);
            var pageStep = SmoothScrollMath.ComputePageStep(sv.ViewportHeight, deviceScale);
            var now = NowSeconds();

            bool started = e.Key switch
            {
                Key.PageDown => TryStartNotchGlide(sv, pageStep, false, 0.0, now, layoutScale, deviceScale, omega, out _),
                Key.PageUp => TryStartNotchGlide(sv, -pageStep, false, 0.0, now, layoutScale, deviceScale, omega, out _),
                Key.Home => TryStartNotchGlide(sv, 0.0, true, 0.0, now, layoutScale, deviceScale, omega, out _),
                Key.End => TryStartNotchGlide(sv, 0.0, true, sv.ScrollableHeight, now, layoutScale, deviceScale, omega, out _),
                _ => false
            };

            if (started)
            {
                e.Handled = true;
                return;
            }

            node = GetParent(sv);
        }
    }

    private static bool TryStartNotchGlide(
        ScrollViewer sv,
        double delta,
        bool isAbsolute,
        double absoluteTarget,
        double now,
        double layoutScale,
        double deviceScale,
        double omega,
        out bool handled)
    {
        var maxOffset = sv.ScrollableHeight;
        var isSame = ReferenceEquals(sv, _target) && _glide.IsActive;
        var current = isSame ? _glide.Written : sv.VerticalOffset;
        var currentTarget = isSame ? _glide.GetTarget(current) : current;
        var clampedTarget = Math.Clamp(currentTarget, 0.0, maxOffset);

        double next;
        if (isAbsolute)
        {
            next = Math.Clamp(absoluteTarget, 0.0, maxOffset);
        }
        else
        {
            var baseOffset = Math.Clamp(isSame ? _glide.StepFrom(current, delta) : current, 0.0, maxOffset);
            next = Math.Clamp(baseOffset + delta, 0.0, maxOffset);
        }

        if (Math.Abs(next - clampedTarget) < SmoothScrollMath.MinDistanceThreshold)
        {
            if (isSame && Math.Abs(currentTarget - current) >= SmoothScrollMath.MinDistanceThreshold)
            {
                // Keep the running glide heading to the edge rather than letting stock WPF jump.
                handled = true;
                return true;
            }

            handled = false;
            return false;
        }

        if (isSame && Math.Abs(next - current) < SmoothScrollMath.MinDistanceThreshold)
        {
            // A reversal cancelled unconsumed wind-up right back to the current painted offset.
            Stop();
            handled = true;
            return true;
        }

        handled = true;
        StartGlide(sv, current, next, now, layoutScale, deviceScale, omega);
        return true;
    }

    private static void StartGlide(
        ScrollViewer sv,
        double current,
        double next,
        double now,
        double layoutScale,
        double deviceScale,
        double omega)
    {
        if (!ReferenceEquals(sv, _target))
        {
            Stop();
            _target = sv;
            sv.ScrollChanged += OnScrollChanged;
            sv.PreviewMouseLeftButtonDown += OnScrollViewerMouseDown;
            sv.ManipulationStarted += OnManipulationStarted;
        }

        _layoutScale = layoutScale;
        _deviceScale = deviceScale;
        _glide.GlideTo(current, next, now, ScrollCurveMode.Spring, omega);

        if (!_renderingHooked)
        {
            _renderingHooked = true;
            _lastRenderingTime = TimeSpan.MinValue;
            CompositionTarget.Rendering += OnRendering;
        }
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

        if (_target is not { IsLoaded: true, IsVisible: true } sv || !_glide.IsActive)
        {
            Stop();
            return;
        }

        var step = _glide.Advance(NowSeconds(), sv.ScrollableHeight, _layoutScale, _deviceScale);
        if (step.HasUpdate)
            sv.ScrollToVerticalOffset(step.Offset);

        if (step.Ended)
            Stop();
    }

    private static void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_target is not { } sv || !_glide.IsActive || Math.Abs(e.VerticalChange) < 0.01)
            return;

        var expected = Math.Clamp(_glide.Written, 0.0, sv.ScrollableHeight);
        if (Math.Abs(e.VerticalOffset - expected) <= 0.25)
            return;

        // Something external (ScrollToTop, BringIntoView, etc.) moved the viewport: yield to it.
        Stop();
    }

    private static void OnScrollViewerMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (HasAncestor<ScrollBar>(e.OriginalSource as DependencyObject))
            Stop();
    }

    private static void OnManipulationStarted(object? sender, ManipulationStartedEventArgs e) => Stop();

    private static void Stop()
    {
        if (_renderingHooked)
        {
            _renderingHooked = false;
            CompositionTarget.Rendering -= OnRendering;
        }

        if (_target is { } sv)
        {
            sv.ScrollChanged -= OnScrollChanged;
            sv.PreviewMouseLeftButtonDown -= OnScrollViewerMouseDown;
            sv.ManipulationStarted -= OnManipulationStarted;
            _target = null;
        }

        _glide.Cancel();
        _lastRenderingTime = TimeSpan.MinValue;
    }

    private static (double LayoutScale, double DeviceScale) GetVerticalScales(ScrollViewer sv)
    {
        var layoutScale = 1.0;
        try
        {
            if (Window.GetWindow(sv) is { } window && sv.IsDescendantOf(window))
            {
                var transform = sv.TransformToAncestor(window);
                var delta = transform.Transform(new Point(0, 1)) - transform.Transform(new Point(0, 0));
                var mag = Math.Abs(delta.Y);
                if (double.IsFinite(mag) && mag > 0.01)
                    layoutScale = mag;
            }
        }
        catch (InvalidOperationException)
        {
            layoutScale = 1.0;
        }

        var dpiY = VisualTreeHelper.GetDpi(sv).DpiScaleY;
        if (!double.IsFinite(dpiY) || dpiY <= 0.01)
            dpiY = 1.0;

        return (layoutScale, layoutScale * dpiY);
    }

    private static double NowSeconds() =>
        Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    private static bool HasAncestor<T>(DependencyObject? node) where T : DependencyObject =>
        Find<T>(node) is not null;

    private static T? Find<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node is not null)
        {
            if (node is T match)
                return match;
            node = GetParent(node);
        }

        return null;
    }

    private static DependencyObject? GetParent(DependencyObject node) =>
        node is Visual or Visual3D
            ? VisualTreeHelper.GetParent(node)
            : LogicalTreeHelper.GetParent(node);
}
