using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Nitrous.Managers;

using Border = System.Windows.Controls.Border;
using CheckBox = System.Windows.Controls.CheckBox;
using Point = System.Windows.Point;
using RadioButton = System.Windows.Controls.RadioButton;
using Size = System.Windows.Size;

namespace Nitrous.Ui;

/// <summary>
/// Persisted toggle for page, tab and category slide transitions, sliding selection indicators,
/// toggle switches and collapsible panels across both dashboards.
/// Defaults to on and follows Windows Animation effects.
/// </summary>
internal static class UiTransitionSettings
{
    private const string SettingKey = "PageTransitions";
    private static bool? _cachedSaved;

    /// <summary>Set true by <see cref="UiCapture"/> so offscreen captures render immediately at rest.</summary>
    public static volatile bool ForceOff;

    /// <summary>Test seam: overrides <see cref="SystemParameters.ClientAreaAnimation"/> when set.</summary>
    internal static bool? ClientAreaAnimationOverride;

    public static bool SavedEnabled =>
        _cachedSaved ??= SettingsManager.Get(SettingKey, 1) == 1;

    public static bool Reload()
    {
        var loaded = SettingsManager.Get(SettingKey, 1) == 1;
        _cachedSaved = loaded;
        return loaded;
    }

    public static bool EffectiveEnabled =>
        !ForceOff && (ClientAreaAnimationOverride ?? SystemParameters.ClientAreaAnimation) && SavedEnabled;

    public static void Save(bool enabled)
    {
        _cachedSaved = enabled;
        SettingsManager.Save(SettingKey, enabled ? 1 : 0);
    }
}

/// <summary>
/// Cubic-bezier easing function wrapping Argus's exact curves from <c>theme.rs</c>.
/// </summary>
public sealed class ArgusCubicBezierEase : EasingFunctionBase
{
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }

    public ArgusCubicBezierEase() { }

    public ArgusCubicBezierEase(double x1, double y1, double x2, double y2)
    {
        X1 = x1;
        Y1 = y1;
        X2 = x2;
        Y2 = y2;
        EasingMode = EasingMode.EaseIn;
    }

    protected override double EaseInCore(double normalizedTime) =>
        IconMotionMath.Bezier(X1, Y1, X2, Y2, normalizedTime);

    protected override Freezable CreateInstanceCore() =>
        new ArgusCubicBezierEase(X1, Y1, X2, Y2);
}

/// <summary>Frozen Argus easing curve singletons (zero per-animation allocations).</summary>
internal static class ArgusEase
{
    public static readonly IEasingFunction Enter = CreateFrozen(0.33, 1.0, 0.68, 1.0);
    public static readonly IEasingFunction Move = CreateFrozen(0.33, 0.0, 0.1, 1.0);
    public static readonly IEasingFunction Out = CreateFrozen(0.1, 0.9, 0.2, 1.0);

    private static ArgusCubicBezierEase CreateFrozen(double x1, double y1, double x2, double y2)
    {
        var ease = new ArgusCubicBezierEase(x1, y1, x2, y2);
        ease.Freeze();
        return ease;
    }
}

/// <summary>
/// Shared lightweight transform-only slide and expand/collapse helpers.
/// Avoids opacity layers (no extra render target per frame) and respects
/// <see cref="UiTransitionSettings"/>.
/// </summary>
internal static class UiTransitions
{
    private static readonly DependencyProperty RevealTokenProperty =
        DependencyProperty.RegisterAttached(
            "RevealToken",
            typeof(int),
            typeof(UiTransitions),
            new PropertyMetadata(0));

    public static void SlideX(UIElement? element, double from, int durationMs = 160)
    {
        if (element is null)
            return;

        if (!UiTransitionSettings.EffectiveEnabled)
        {
            if (element.RenderTransform is TranslateTransform existing)
            {
                existing.BeginAnimation(TranslateTransform.XProperty, null);
                existing.X = 0.0;
            }
            return;
        }

        if (element.RenderTransform is not TranslateTransform shift)
            element.RenderTransform = shift = new TranslateTransform();

        shift.BeginAnimation(TranslateTransform.XProperty, null);
        shift.X = from;
        shift.BeginAnimation(
            TranslateTransform.XProperty,
            new DoubleAnimation(from, 0.0, TimeSpan.FromMilliseconds(durationMs))
            {
                EasingFunction = ArgusEase.Enter
            });
    }

    public static void SlideY(UIElement? element, double from, int durationMs = 150)
    {
        if (element is null)
            return;

        if (!UiTransitionSettings.EffectiveEnabled)
        {
            if (element.RenderTransform is TranslateTransform existing)
            {
                existing.BeginAnimation(TranslateTransform.YProperty, null);
                existing.Y = 0.0;
            }
            return;
        }

        if (element.RenderTransform is not TranslateTransform shift)
            element.RenderTransform = shift = new TranslateTransform();

        shift.BeginAnimation(TranslateTransform.YProperty, null);
        shift.Y = from;
        shift.BeginAnimation(
            TranslateTransform.YProperty,
            new DoubleAnimation(from, 0.0, TimeSpan.FromMilliseconds(durationMs))
            {
                EasingFunction = ArgusEase.Enter
            });
    }

    /// <summary>
    /// Smoothly reveals or collapses a dependent panel using clipped height animation (zero opacity
    /// layers). Rapid toggles increment an attached token so stale completion callbacks cannot
    /// hide or resize the panel out of order.
    /// </summary>
    public static void SetExpanded(
        FrameworkElement? panel,
        bool expanded,
        int expandMs = 180,
        int collapseMs = 140)
    {
        if (panel is null)
            return;

        var token = (int)panel.GetValue(RevealTokenProperty) + 1;
        panel.SetValue(RevealTokenProperty, token);

        if (!UiTransitionSettings.EffectiveEnabled || !panel.IsLoaded || !panel.IsVisible && !expanded)
        {
            panel.BeginAnimation(FrameworkElement.HeightProperty, null);
            panel.ClearValue(FrameworkElement.HeightProperty);
            panel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        if (expanded)
        {
            var isAnimatingHeight = !double.IsNaN(panel.Height);
            if (panel.Visibility == Visibility.Visible && !isAnimatingHeight)
                return;

            var startHeight = panel.Visibility == Visibility.Visible ? panel.ActualHeight : 0.0;
            panel.Visibility = Visibility.Visible;
            panel.ClipToBounds = true;
            panel.BeginAnimation(FrameworkElement.HeightProperty, null);
            panel.ClearValue(FrameworkElement.HeightProperty);

            var availableWidth = panel.Parent is FrameworkElement parent && parent.ActualWidth > 0
                ? parent.ActualWidth
                : panel.ActualWidth > 0
                    ? panel.ActualWidth
                    : double.PositiveInfinity;

            panel.Measure(new Size(availableWidth, double.PositiveInfinity));
            var targetHeight = panel.DesiredSize.Height;
            if (!double.IsFinite(targetHeight) || targetHeight <= 1.0)
                return;

            var anim = new DoubleAnimation(startHeight, targetHeight, TimeSpan.FromMilliseconds(expandMs))
            {
                EasingFunction = ArgusEase.Enter
            };
            anim.Completed += (_, _) =>
            {
                if ((int)panel.GetValue(RevealTokenProperty) != token)
                    return;

                panel.BeginAnimation(FrameworkElement.HeightProperty, null);
                panel.ClearValue(FrameworkElement.HeightProperty);
            };
            panel.Height = startHeight;
            panel.BeginAnimation(FrameworkElement.HeightProperty, anim);
        }
        else
        {
            if (panel.Visibility == Visibility.Collapsed)
                return;

            var currentHeight = panel.ActualHeight;
            if (currentHeight <= 1.0)
            {
                panel.BeginAnimation(FrameworkElement.HeightProperty, null);
                panel.ClearValue(FrameworkElement.HeightProperty);
                panel.Visibility = Visibility.Collapsed;
                return;
            }

            panel.ClipToBounds = true;
            panel.BeginAnimation(FrameworkElement.HeightProperty, null);
            var anim = new DoubleAnimation(currentHeight, 0.0, TimeSpan.FromMilliseconds(collapseMs))
            {
                EasingFunction = ArgusEase.Out
            };
            anim.Completed += (_, _) =>
            {
                if ((int)panel.GetValue(RevealTokenProperty) != token)
                    return;

                panel.Visibility = Visibility.Collapsed;
                panel.BeginAnimation(FrameworkElement.HeightProperty, null);
                panel.ClearValue(FrameworkElement.HeightProperty);
            };
            panel.Height = currentHeight;
            panel.BeginAnimation(FrameworkElement.HeightProperty, anim);
        }
    }
}

/// <summary>Orientation of the sliding accent bar managed by <see cref="SlidingTrack"/>.</summary>
public enum SlidingTrackMode
{
    None,
    BottomBar,
    LeftBar
}

/// <summary>
/// Attached behavior that places a single sliding 2 px accent bar over a segmented tab strip or
/// vertical category rail and animates it cleanly between checked <see cref="RadioButton"/> items.
/// </summary>
public static class SlidingTrack
{
    public static readonly DependencyProperty ModeProperty =
        DependencyProperty.RegisterAttached(
            "Mode",
            typeof(SlidingTrackMode),
            typeof(SlidingTrack),
            new PropertyMetadata(SlidingTrackMode.None, OnModeChanged));

    private static readonly DependencyProperty StateProperty =
        DependencyProperty.RegisterAttached(
            "State",
            typeof(TrackState),
            typeof(SlidingTrack),
            new PropertyMetadata(null));

    public static SlidingTrackMode GetMode(DependencyObject obj) => (SlidingTrackMode)obj.GetValue(ModeProperty);
    public static void SetMode(DependencyObject obj, SlidingTrackMode value) => obj.SetValue(ModeProperty, value);

    private sealed class TrackState
    {
        public required Grid Host { get; init; }
        public required Border Indicator { get; init; }
        public required TranslateTransform Shift { get; init; }
        public required SlidingTrackMode Mode { get; init; }
        public bool Placed { get; set; }
    }

    private static void OnModeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Border border)
            return;

        border.Loaded -= OnBorderLoaded;
        if ((SlidingTrackMode)e.NewValue != SlidingTrackMode.None)
            border.Loaded += OnBorderLoaded;
    }

    private static void OnBorderLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Border border || border.GetValue(StateProperty) is not null)
            return;

        var mode = GetMode(border);
        if (mode == SlidingTrackMode.None || border.Child is not UIElement child)
            return;

        border.Child = null;
        var host = new Grid();
        host.Children.Add(child);

        var shift = new TranslateTransform();
        var indicator = new Border
        {
            IsHitTestVisible = false,
            CornerRadius = new CornerRadius(1),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            VerticalAlignment = mode == SlidingTrackMode.BottomBar
                ? VerticalAlignment.Bottom
                : VerticalAlignment.Top,
            Width = mode == SlidingTrackMode.LeftBar ? 2.0 : 0.0,
            Height = mode == SlidingTrackMode.BottomBar ? 2.0 : 0.0,
            RenderTransform = shift,
            Visibility = Visibility.Collapsed
        };
        indicator.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        System.Windows.Controls.Panel.SetZIndex(indicator, 10);
        host.Children.Add(indicator);
        border.Child = host;

        var state = new TrackState
        {
            Host = host,
            Indicator = indicator,
            Shift = shift,
            Mode = mode
        };
        border.SetValue(StateProperty, state);

        host.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, args) =>
        {
            if (args.OriginalSource is RadioButton rb)
                MoveTo(state, rb, animate: state.Placed && UiTransitionSettings.EffectiveEnabled);
        }));
        host.Loaded += (_, _) => SnapToCurrent(state);
        host.SizeChanged += (_, _) => SnapToCurrent(state);
        host.IsVisibleChanged += (_, _) =>
        {
            if (!host.IsVisible) return;
            SnapToCurrent(state);
            host.Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Loaded,
                new Action(() =>
                {
                    if (host.IsVisible)
                        SnapToCurrent(state);
                }));
        };

        SnapToCurrent(state);
        if (!state.Placed)
            border.Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Loaded,
                new Action(() => SnapToCurrent(state)));
    }

    private static void SnapToCurrent(TrackState state)
    {
        if (FindCheckedRadioButton(state.Host, state.Host) is { } selected)
            MoveTo(state, selected, animate: false);
        else
            state.Indicator.Visibility = Visibility.Collapsed;
    }

    private static void MoveTo(TrackState state, RadioButton selected, bool animate)
    {
        if (!state.Host.IsVisible || !IsShownInHost(selected, state.Host) ||
            selected.ActualWidth < 1.0 || selected.ActualHeight < 1.0)
        {
            state.Indicator.Visibility = Visibility.Collapsed;
            return;
        }

        Point origin;
        try
        {
            origin = selected.TranslatePoint(new Point(0, 0), state.Host);
        }
        catch (InvalidOperationException)
        {
            return;
        }

        state.Indicator.Visibility = Visibility.Visible;

        if (state.Mode == SlidingTrackMode.BottomBar)
        {
            var inset = Math.Min(6.0, selected.ActualWidth * 0.15);
            var targetX = origin.X + inset;
            var targetW = Math.Max(8.0, selected.ActualWidth - (inset * 2.0));

            if (!animate || !state.Placed)
            {
                state.Shift.BeginAnimation(TranslateTransform.XProperty, null);
                state.Indicator.BeginAnimation(FrameworkElement.WidthProperty, null);
                state.Shift.X = targetX;
                state.Indicator.Width = targetW;
                state.Placed = true;
                return;
            }

            state.Shift.BeginAnimation(
                TranslateTransform.XProperty,
                new DoubleAnimation(state.Shift.X, targetX, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = ArgusEase.Move
                });
            state.Indicator.BeginAnimation(
                FrameworkElement.WidthProperty,
                new DoubleAnimation(state.Indicator.Width, targetW, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = ArgusEase.Move
                });
        }
        else
        {
            var targetY = origin.Y + 5.0;
            var targetH = Math.Max(8.0, selected.ActualHeight - 10.0);

            if (!animate || !state.Placed)
            {
                state.Shift.BeginAnimation(TranslateTransform.YProperty, null);
                state.Indicator.BeginAnimation(FrameworkElement.HeightProperty, null);
                state.Shift.Y = targetY;
                state.Indicator.Height = targetH;
                state.Placed = true;
                return;
            }

            state.Shift.BeginAnimation(
                TranslateTransform.YProperty,
                new DoubleAnimation(state.Shift.Y, targetY, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = ArgusEase.Move
                });
            state.Indicator.BeginAnimation(
                FrameworkElement.HeightProperty,
                new DoubleAnimation(state.Indicator.Height, targetH, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = ArgusEase.Move
                });
        }
    }

    /// <summary>
    /// Walks <c>Visibility</c> up the visual tree to <paramref name="host"/> instead of reading
    /// <see cref="UIElement.IsVisible"/>, because WPF propagates <c>IsVisible</c> top-down and
    /// children still report <c>false</c> inside the parent's <c>IsVisibleChanged</c> callback.
    /// </summary>
    private static bool IsShownInHost(UIElement element, UIElement host)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is UIElement ui && ui.Visibility != Visibility.Visible)
                return false;
            if (ReferenceEquals(current, host))
                return true;
            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private static RadioButton? FindCheckedRadioButton(DependencyObject root, UIElement host)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is RadioButton rb && rb.IsChecked == true && IsShownInHost(rb, host))
                return rb;

            if (FindCheckedRadioButton(child, host) is { } nested)
                return nested;
        }

        return null;
    }
}

/// <summary>
/// Attached behavior driving toggle switch knob travel and checked overlays smoothly on user
/// interaction while snapping immediately on page open, visibility change, or reduced motion.
/// Expects template parts named <c>KnobShift</c> (<see cref="TranslateTransform"/>),
/// <c>TrackOn</c> (<see cref="UIElement"/>), and <c>KnobOn</c> (<see cref="UIElement"/>).
/// </summary>
public static class ToggleKnobMotion
{
    public static readonly DependencyProperty TravelProperty =
        DependencyProperty.RegisterAttached(
            "Travel",
            typeof(double),
            typeof(ToggleKnobMotion),
            new PropertyMetadata(0.0, OnTravelChanged));

    public static double GetTravel(DependencyObject obj) => (double)obj.GetValue(TravelProperty);
    public static void SetTravel(DependencyObject obj, double value) => obj.SetValue(TravelProperty, value);

    private static void OnTravelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not CheckBox cb)
            return;

        cb.Loaded -= OnLoaded;
        cb.IsVisibleChanged -= OnIsVisibleChanged;
        cb.Checked -= OnToggled;
        cb.Unchecked -= OnToggled;

        if ((double)e.NewValue > 0.0)
        {
            cb.Loaded += OnLoaded;
            cb.IsVisibleChanged += OnIsVisibleChanged;
            cb.Checked += OnToggled;
            cb.Unchecked += OnToggled;
        }
    }

    private static void OnLoaded(object sender, RoutedEventArgs e) =>
        Apply((CheckBox)sender, animate: false);

    private static void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is CheckBox { IsVisible: true } cb)
            Apply(cb, animate: false);
    }

    private static void OnToggled(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox cb)
            return;

        var interactive = cb.IsLoaded && cb.IsVisible &&
                          UiTransitionSettings.EffectiveEnabled &&
                          (cb.IsMouseOver || cb.IsKeyboardFocused);
        Apply(cb, animate: interactive);
    }

    private static void Apply(CheckBox cb, bool animate)
    {
        cb.ApplyTemplate();
        if (cb.Template is null)
            return;

        var travel = GetTravel(cb);
        var isOn = cb.IsChecked == true;
        var targetX = isOn ? travel : 0.0;
        var targetOpacity = isOn ? 1.0 : 0.0;

        var shift = cb.Template.FindName("KnobShift", cb) as TranslateTransform;
        var trackOn = cb.Template.FindName("TrackOn", cb) as UIElement;
        var knobOn = cb.Template.FindName("KnobOn", cb) as UIElement;

        if (!animate)
        {
            if (shift is not null)
            {
                shift.BeginAnimation(TranslateTransform.XProperty, null);
                shift.X = targetX;
            }
            if (trackOn is not null)
            {
                trackOn.BeginAnimation(UIElement.OpacityProperty, null);
                trackOn.Opacity = targetOpacity;
            }
            if (knobOn is not null)
            {
                knobOn.BeginAnimation(UIElement.OpacityProperty, null);
                knobOn.Opacity = targetOpacity;
            }
            return;
        }

        var duration = TimeSpan.FromMilliseconds(160);
        shift?.BeginAnimation(
            TranslateTransform.XProperty,
            new DoubleAnimation(shift.X, targetX, duration) { EasingFunction = ArgusEase.Move });
        trackOn?.BeginAnimation(
            UIElement.OpacityProperty,
            new DoubleAnimation(trackOn.Opacity, targetOpacity, duration) { EasingFunction = ArgusEase.Out });
        knobOn?.BeginAnimation(
            UIElement.OpacityProperty,
            new DoubleAnimation(knobOn.Opacity, targetOpacity, duration) { EasingFunction = ArgusEase.Out });
    }
}
