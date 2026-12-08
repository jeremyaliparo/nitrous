using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Nitrous.Ui;

/// <summary>
/// One wheel notch normally jumps the page 48 px in a single frame. This eases the same distance over
/// ~150 ms instead, for every <see cref="ScrollViewer"/> in every dashboard window.
///
/// Cost is bounded to the gesture: the frame hook is attached on the first notch and released when
/// the page settles, so there is no timer and no idle work. The system "reduce motion" preference
/// and text boxes are left with their stock scrolling.
/// </summary>
internal static class SmoothWheel
{
    private const double LineHeight = 16;   // ScrollViewer's own wheel line
    private const double MinDurationMs = 90;
    private const double MaxDurationMs = 240;

    private static ScrollViewer? _target;
    private static double _from, _to, _last, _startMs, _durationMs;

    public static void Install() =>
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewMouseWheelEvent,
            new MouseWheelEventHandler(OnWheel), true);

    private static void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || e.Delta == 0 || Keyboard.Modifiers != ModifierKeys.None) return;
        if (!SystemParameters.ClientAreaAnimation) return;
        if (Find<ScrollViewer>(e.OriginalSource as DependencyObject) is not { } sv) return;
        if (sv.ScrollableHeight <= 0 || sv.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled) return;
        if (Find<System.Windows.Controls.Primitives.TextBoxBase>(sv) is not null) return;

        // Same distance as the stock wheel: N lines, or a viewport when the user asked for pages.
        var lines = SystemParameters.WheelScrollLines;
        var step = lines < 0 ? sv.ViewportHeight : lines * LineHeight;
        var target = Math.Clamp(
            (ReferenceEquals(sv, _target) ? _to : sv.VerticalOffset) + (e.Delta > 0 ? -step : step),
            0, sv.ScrollableHeight);
        if (target == sv.VerticalOffset) return;

        e.Handled = true;
        if (!ReferenceEquals(sv, _target))
        {
            Stop();
            _target = sv;
            CompositionTarget.Rendering += OnFrame;
        }

        _from = _last = sv.VerticalOffset;
        _to = target;
        _startMs = Now;
        _durationMs = Math.Clamp(Math.Abs(target - _from) * 2, MinDurationMs, MaxDurationMs);
    }

    private static void OnFrame(object? sender, EventArgs e)
    {
        var sv = _target!;

        // The thumb or a key moved the page: yield to it rather than fight it.
        if (Math.Abs(sv.VerticalOffset - _last) > 1) { Stop(); return; }

        var p = Math.Min(1, (Now - _startMs) / _durationMs);
        var eased = 1 - Math.Pow(1 - p, 3);
        _last = p >= 1 ? _to : _from + (_to - _from) * eased;
        sv.ScrollToVerticalOffset(_last);
        if (p >= 1) Stop();
    }

    private static void Stop()
    {
        if (_target is null) return;
        CompositionTarget.Rendering -= OnFrame;
        _target = null;
    }

    private static double Now => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

    private static T? Find<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node is not null)
        {
            if (node is T match) return match;
            node = node is Visual or Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        return null;
    }
}
