using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Nitrous.Ui;

/// <summary>
/// One wheel notch normally jumps the page 48 px in a single frame. This eases the same distance
/// with frame-rate-independent exponential damping, for every <see cref="ScrollViewer"/> in every
/// dashboard window.
///
/// Cost is bounded to the gesture: the render hook exists only while the page is settling, then it
/// is released, so there is no timer and no idle work. The system "reduce motion" preference and
/// text boxes keep their stock scrolling.
/// </summary>
internal static class SmoothWheel
{
    private const double LineHeight = 16;   // ScrollViewer's own wheel line
    private const double Damping = 14;      // higher stops sooner; ~150 ms to settle
    private const double MaxStepSeconds = 0.05;

    private static ScrollViewer? _target;
    private static double _to, _last;
    private static TimeSpan _lastFrame;
    private static bool _writing;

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
        var to = Math.Clamp(
            (ReferenceEquals(sv, _target) ? _to : sv.VerticalOffset) + (e.Delta > 0 ? -step : step),
            0, sv.ScrollableHeight);
        if (to == sv.VerticalOffset) return;

        e.Handled = true;
        if (!ReferenceEquals(sv, _target))
        {
            Stop();
            _target = sv;
            sv.ScrollChanged += OnScrollChanged;
            CompositionTarget.Rendering += OnFrame;
            _lastFrame = TimeSpan.Zero;
        }

        _to = to;
        _last = sv.VerticalOffset;
    }

    private static void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // Our own offset writes raise this too; anything else is the thumb or a key.
        if (_writing || _target is not { } sv || Math.Abs(e.VerticalChange) < 0.01) return;
        if (Math.Abs(sv.VerticalOffset - _last) <= 1) return;
        Stop();
    }

    private static void OnFrame(object? sender, EventArgs e)
    {
        if (_target is not { IsLoaded: true } sv)
        {
            Stop();
            return;
        }
        if (e is not RenderingEventArgs args) return;
        var now = args.RenderingTime;

        if (_lastFrame == TimeSpan.Zero) { _lastFrame = now; return; }

        var dt = Math.Min((now - _lastFrame).TotalSeconds, MaxStepSeconds);
        _lastFrame = now;
        if (dt <= 0) return;

        var current = sv.VerticalOffset;
        var delta = _to - current;
        _writing = true;
        try
        {
            if (Math.Abs(delta) < 0.5)
            {
                sv.ScrollToVerticalOffset(_to);
                Stop();
                return;
            }

            _last = current + delta * (1 - Math.Exp(-Damping * dt));
            sv.ScrollToVerticalOffset(_last);
        }
        finally
        {
            _writing = false;
        }
    }

    private static void Stop()
    {
        if (_target is null) return;
        CompositionTarget.Rendering -= OnFrame;
        _target.ScrollChanged -= OnScrollChanged;
        _target = null;
    }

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
