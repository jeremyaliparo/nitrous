using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Nitrous.Diagnostics;
using Nitrous.Managers;

namespace Nitrous.Ui.Motion;

/// <summary>
/// Small, finite interaction animations. Frozen timelines are shared, and each use detaches
/// its generated clock on completion so no completed animation is retained.
/// </summary>
internal static class MotionAnimator
{
    private static readonly TimeSpan MotionDuration = TimeSpan.FromMilliseconds(140);
    private static readonly TimeSpan PageSwitchDuration = TimeSpan.FromMilliseconds(180);
    private static readonly TimeSpan ReducedPageSwitchDuration = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan NavPillDuration = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan HoverDuration = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan PressDuration = TimeSpan.FromMilliseconds(140);
    private static readonly TimeSpan PressReleaseDuration = TimeSpan.FromMilliseconds(160);
    private static readonly TimeSpan RevealDuration = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan ProfileSelectDuration = TimeSpan.FromMilliseconds(160);
    private static readonly TimeSpan BurstQuietPeriod = TimeSpan.FromMilliseconds(500);
    private const double BurstCpuLimitMilliseconds = 30;

    private static readonly DoubleAnimationUsingKeyFrames FadeIn = CreateAnimation(
        0, 1, new KeySpline(0.23, 1, 0.32, 1));

    private static readonly DoubleAnimationUsingKeyFrames RaiseIn = CreateAnimation(
        8, 0, new KeySpline(0.77, 0, 0.175, 1), MotionDuration);

    private static readonly DoubleAnimationUsingKeyFrames PageFadeIn = CreateAnimation(
        0, 1, new KeySpline(0.23, 1, 0.32, 1), PageSwitchDuration);

    private static readonly DoubleAnimationUsingKeyFrames PageSlideIn = CreateAnimation(
        8, 0, new KeySpline(0.23, 1, 0.32, 1), PageSwitchDuration);

    private static readonly DoubleAnimationUsingKeyFrames ReducedPageFadeIn = CreateAnimation(
        0, 1, new KeySpline(0.23, 1, 0.32, 1), ReducedPageSwitchDuration);

    private static readonly DoubleAnimationUsingKeyFrames ReducedPageSlideIn = CreateAnimation(
        8, 0, new KeySpline(0.23, 1, 0.32, 1), ReducedPageSwitchDuration);

    private static readonly DoubleAnimationUsingKeyFrames NavPillSlide = CreateAnimation(
        0, 1, new KeySpline(0.77, 0, 0.175, 1), NavPillDuration);

    private static readonly DoubleAnimationUsingKeyFrames HoverMove = CreateAnimation(
        0, 1, new KeySpline(0.23, 1, 0.32, 1), HoverDuration);

    private static readonly DoubleAnimationUsingKeyFrames PressMove = CreateAnimation(
        0, 1, new KeySpline(0.77, 0, 0.175, 1), PressDuration);

    private static readonly DoubleAnimationUsingKeyFrames PressReleaseMove = CreateAnimation(
        0, 1, new KeySpline(0.77, 0, 0.175, 1), PressReleaseDuration);

    private static readonly DoubleAnimationUsingKeyFrames RevealFadeIn = CreateAnimation(
        0, 1, new KeySpline(0.23, 1, 0.32, 1), RevealDuration);

    private static readonly DoubleAnimationUsingKeyFrames RevealSlideIn = CreateAnimation(
        4, 0, new KeySpline(0.23, 1, 0.32, 1), RevealDuration);

    private static readonly DoubleAnimationUsingKeyFrames ProfileSelectFade = CreateAnimation(
        0.86, 1, new KeySpline(0.23, 1, 0.32, 1), ProfileSelectDuration);

    private static readonly ConditionalWeakTable<System.Windows.Controls.Primitives.ButtonBase, ButtonMotionState> ButtonMotionStates = new();
    private static bool _buttonMotionHandlersRegistered;

    private static DateTime _lastMotionCompletedUtc = DateTime.MinValue;
    private static double _burstCpuMilliseconds;
    private static bool _burstCapped;
    private static bool _motionInProgress;
    private static bool _useReducedPageSwitch;

    private sealed class ButtonMotionState(TranslateTransform translate)
    {
        public TranslateTransform Translate { get; } = translate;
        public double RestY { get; } = translate.Y;
        public double TargetY { get; set; } = translate.Y;
        public bool IsHovered { get; set; }
        public bool IsPressed { get; set; }
    }

    public static void RegisterButtonMotionHandlers()
    {
        if (_buttonMotionHandlersRegistered) return;
        _buttonMotionHandlersRegistered = true;
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.Primitives.ButtonBase), UIElement.MouseEnterEvent,
            (System.Windows.Input.MouseEventHandler)OnButtonMouseEnter, true);
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.Primitives.ButtonBase), UIElement.MouseLeaveEvent,
            (System.Windows.Input.MouseEventHandler)OnButtonMouseLeave, true);
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.Primitives.ButtonBase), UIElement.PreviewMouseDownEvent,
            (MouseButtonEventHandler)OnButtonMouseDown, true);
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.Primitives.ButtonBase), UIElement.PreviewMouseUpEvent,
            (MouseButtonEventHandler)OnButtonMouseUp, true);
    }

    private static void OnButtonMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!TryGetButtonMotionState(sender, out var state)) return;
        state.IsHovered = true;
        if (!state.IsPressed)
            SetButtonMotion(state, state.RestY - 1.25, HoverMove, "hover");
    }

    private static void OnButtonMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!TryGetButtonMotionState(sender, out var state)) return;
        state.IsHovered = false;
        if (!state.IsPressed)
            SetButtonMotion(state, state.RestY, HoverMove, "hover");
    }

    private static void OnButtonMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || !TryGetButtonMotionState(sender, out var state))
            return;

        state.IsPressed = true;
        if (sender is System.Windows.Controls.Primitives.ButtonBase profileButton && profileButton.DataContext is ProfileChip)
            return;
        SetButtonMotion(state, state.RestY + 1.5, PressMove, "press");
    }

    private static void OnButtonMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || !TryGetButtonMotionState(sender, out var state))
            return;

        state.IsPressed = false;
        if (sender is System.Windows.Controls.Primitives.ButtonBase profileButton && profileButton.DataContext is ProfileChip)
            return;
        var targetY = state.IsHovered ? state.RestY - 1.25 : state.RestY;
        SetButtonMotion(state, targetY, PressReleaseMove, "press-release");
    }

    private static bool TryGetButtonMotionState(object sender, out ButtonMotionState state)
    {
        state = null!;
        if (sender is not System.Windows.Controls.Primitives.ButtonBase button ||
            button.Name is "NavDashBtn" or "NavGpuBtn" or "NavKeyboardBtn" or "NavSetBtn" ||
            Window.GetWindow(button) is not NitrousDashboard)
            return false;

        state = ButtonMotionStates.GetValue(button, CreateButtonMotionState);
        return true;
    }

    private static ButtonMotionState CreateButtonMotionState(System.Windows.Controls.Primitives.ButtonBase button)
    {
        var translate = EnsureTranslation(button);
        return new ButtonMotionState(translate);
    }

    private static TranslateTransform EnsureTranslation(FrameworkElement element)
    {
        if (element.RenderTransform is TranslateTransform translate)
            return translate;
        if (element.RenderTransform == Transform.Identity)
        {
            translate = new TranslateTransform();
            element.RenderTransform = translate;
            return translate;
        }

        var group = new TransformGroup();
        group.Children.Add(element.RenderTransform);
        translate = new TranslateTransform();
        group.Children.Add(translate);
        element.RenderTransform = group;
        return translate;
    }

    private static void SetButtonMotion(
        ButtonMotionState state,
        double targetY,
        DoubleAnimationUsingKeyFrames template,
        string name)
    {
        if (!IsEnabled)
        {
            state.TargetY = state.RestY;
            state.Translate.BeginAnimation(TranslateTransform.YProperty, null);
            state.Translate.Y = state.RestY;
            return;
        }

        var from = state.Translate.Y;
        state.TargetY = targetY;
        state.Translate.Y = targetY;
        if (Math.Abs(from - targetY) < 0.01 || !TryStartMotion()) return;

        var traceEnabled = IsTraceEnabled;
        var cpuAtStart = ReadProcessCpuTime();
        var animation = (DoubleAnimationUsingKeyFrames)template.Clone();
        animation.KeyFrames[0].Value = from;
        animation.KeyFrames[1].Value = targetY;
        animation.Completed += (_, _) =>
        {
            state.Translate.BeginAnimation(TranslateTransform.YProperty, null);
            state.Translate.Y = state.TargetY;
            CompleteMotion(name, cpuAtStart, traceEnabled);
        };
        state.Translate.BeginAnimation(
            TranslateTransform.YProperty, animation, HandoffBehavior.SnapshotAndReplace);
    }

    public static void Enter(FrameworkElement element, string name)
    {
        if (element.RenderTransform is not TranslateTransform translate)
        {
            element.Opacity = 1;
            return;
        }

        BeginFadeAndSlide(element, translate, FadeIn, RaiseIn, name);
    }

    public static void Reveal(FrameworkElement element)
    {
        var translate = EnsureTranslation(element);
        BeginFadeAndSlide(element, translate, RevealFadeIn, RevealSlideIn, "page-reveal");
    }

    public static void ProfileSelection(FrameworkElement element)
    {
        element.Opacity = 1;
        if (!TryStartMotion()) return;

        var traceEnabled = IsTraceEnabled;
        var cpuAtStart = ReadProcessCpuTime();
        var animation = (DoubleAnimationUsingKeyFrames)ProfileSelectFade.Clone();
        animation.Completed += (_, _) =>
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1;
            CompleteMotion("profile-select", cpuAtStart, traceEnabled);
        };
        element.BeginAnimation(UIElement.OpacityProperty, animation, HandoffBehavior.SnapshotAndReplace);
    }

    private static void BeginFadeAndSlide(
        FrameworkElement element,
        TranslateTransform translate,
        DoubleAnimationUsingKeyFrames fade,
        DoubleAnimationUsingKeyFrames slide,
        string name)
    {
        SetFinalState(element, translate);
        if (!TryStartMotion()) return;

        var traceEnabled = IsTraceEnabled;
        var cpuAtStart = ReadProcessCpuTime();
        var pendingTracks = 2;

        BeginFiniteAnimation(fade, animation => element.BeginAnimation(
            UIElement.OpacityProperty, animation, HandoffBehavior.SnapshotAndReplace), () =>
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1;
            CompleteTrack();
        });

        BeginFiniteAnimation(slide, animation => translate.BeginAnimation(
            TranslateTransform.YProperty, animation, HandoffBehavior.SnapshotAndReplace), () =>
        {
            translate.BeginAnimation(TranslateTransform.YProperty, null);
            translate.Y = 0;
            CompleteTrack();
        });

        void CompleteTrack()
        {
            if (--pendingTracks > 0) return;
            CompleteMotion(name, cpuAtStart, traceEnabled);
        }
    }

    public static void PageSwitch(
        FrameworkElement element,
        TranslateTransform translate,
        TranslateTransform? navPillTranslate,
        double navPillTargetX)
    {
        var navPillStartX = navPillTranslate?.X ?? navPillTargetX;
        SetFinalState(element, translate, navPillTranslate, navPillTargetX);

        if (!TryStartMotion())
            return;

        var traceEnabled = IsTraceEnabled;
        var cpuAtStart = ReadProcessCpuTime();
        var lastCpuMark = cpuAtStart;
        var pageTracks = 2;
        var totalTracks = navPillTranslate == null ? 2 : 3;
        var completedTracks = 0;
        var navPillTrackCompleted = navPillTranslate == null;

        var pageFade = _useReducedPageSwitch ? ReducedPageFadeIn : PageFadeIn;
        var pageSlide = _useReducedPageSwitch ? ReducedPageSlideIn : PageSlideIn;
        BeginFiniteAnimation(pageFade, animation => element.BeginAnimation(
            UIElement.OpacityProperty, animation, HandoffBehavior.SnapshotAndReplace), () =>
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1;
            CompletePageSwitchTrack();
        });

        BeginFiniteAnimation(pageSlide, animation => translate.BeginAnimation(
            TranslateTransform.YProperty, animation, HandoffBehavior.SnapshotAndReplace), () =>
        {
            translate.BeginAnimation(TranslateTransform.YProperty, null);
            translate.Y = 0;
            CompletePageSwitchTrack();
        });

        if (navPillTranslate != null)
        {
            var to = navPillTargetX;
            var pillAnimation = (DoubleAnimationUsingKeyFrames)NavPillSlide.Clone();
            pillAnimation.KeyFrames[0].Value = navPillStartX;
            pillAnimation.KeyFrames[1].Value = to;
            BeginFiniteAnimation(pillAnimation, animation => navPillTranslate.BeginAnimation(
                TranslateTransform.XProperty, animation, HandoffBehavior.SnapshotAndReplace), () =>
            {
                if (navPillTrackCompleted) return;
                navPillTrackCompleted = true;
                navPillTranslate.BeginAnimation(TranslateTransform.XProperty, null);
                navPillTranslate.X = to;
                lastCpuMark = RecordMotionSegment("nav-pill", lastCpuMark, traceEnabled);
                CompleteTransitionTrack();
            });
        }

        void CompletePageSwitchTrack()
        {
            if (--pageTracks == 0)
            {
                lastCpuMark = RecordMotionSegment("page-switch", lastCpuMark, traceEnabled);
                if (_burstCpuMilliseconds >= BurstCpuLimitMilliseconds &&
                    navPillTranslate != null && !navPillTrackCompleted)
                {
                    navPillTrackCompleted = true;
                    navPillTranslate.BeginAnimation(TranslateTransform.XProperty, null);
                    navPillTranslate.X = navPillTargetX;
                    lastCpuMark = RecordMotionSegment("nav-pill", lastCpuMark, traceEnabled);
                    CompleteTransitionTrack();
                }
            }
            CompleteTransitionTrack();
        }

        void CompleteTransitionTrack()
        {
            if (++completedTracks < totalTracks) return;
            FinishMotionBurst(traceEnabled);
        }
    }

    private static bool TryStartMotion()
    {
        if (!IsEnabled) return false;

        if (DateTime.UtcNow - _lastMotionCompletedUtc > BurstQuietPeriod)
        {
            _burstCpuMilliseconds = 0;
            _burstCapped = false;
        }

        // Motion stays serial so a new interaction cannot replace clocks still completing.
        if (_burstCapped || _motionInProgress) return false;

        _motionInProgress = true;
        return true;
    }

    private static void CompleteMotion(string name, TimeSpan cpuAtStart, bool traceEnabled)
    {
        RecordMotionSegment(name, cpuAtStart, traceEnabled);
        FinishMotionBurst(traceEnabled);
    }

    private static TimeSpan RecordMotionSegment(string name, TimeSpan lastCpuMark, bool traceEnabled)
    {
        var now = ReadProcessCpuTime();
        var cpuMilliseconds = Math.Max(0, (now - lastCpuMark).TotalMilliseconds);
        _burstCpuMilliseconds += cpuMilliseconds;
        if (name == "page-switch" && cpuMilliseconds >= BurstCpuLimitMilliseconds)
        {
            _useReducedPageSwitch = true;
            if (traceEnabled)
                Logger.Info("[motion] page-switch exceeded 30 ms CPU; later page switches use 120 ms.");
        }
        if (traceEnabled)
            Logger.Info($"[motion] {name} cpu_ms={cpuMilliseconds:F3}");
        return now;
    }

    private static void FinishMotionBurst(bool traceEnabled)
    {
        _lastMotionCompletedUtc = DateTime.UtcNow;
        _motionInProgress = false;
        if (_burstCpuMilliseconds < BurstCpuLimitMilliseconds) return;

        _burstCapped = true;
        if (traceEnabled)
            Logger.Info("[motion] 30 ms burst CPU cap reached; further motion waits for a 500 ms quiet gap.");
    }

    private static TimeSpan ReadProcessCpuTime()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            return process.TotalProcessorTime;
        }
        catch
        {
            return TimeSpan.Zero;
        }
    }

    private static bool IsEnabled =>
        SystemParameters.ClientAreaAnimation && SettingsManager.Get("WindowAnimationsEnabled", 1) == 1;

    private static bool IsTraceEnabled => string.Equals(
        Environment.GetEnvironmentVariable("NITROUS_TRACE"), "1", StringComparison.Ordinal);

    private static void BeginFiniteAnimation(
        DoubleAnimationUsingKeyFrames frozenTemplate,
        Action<DoubleAnimationUsingKeyFrames> begin,
        Action completed)
    {
        var animation = (DoubleAnimationUsingKeyFrames)frozenTemplate.Clone();
        animation.Completed += (_, _) => completed();
        begin(animation);
    }

    private static void SetFinalState(FrameworkElement element, TranslateTransform translate)
    {
        element.Opacity = 1;
        translate.Y = 0;
    }

    private static void SetFinalState(
        FrameworkElement element,
        TranslateTransform translate,
        TranslateTransform? navPillTranslate,
        double navPillTargetX)
    {
        SetFinalState(element, translate);
        if (navPillTranslate != null)
            navPillTranslate.X = navPillTargetX;
    }

    private static DoubleAnimationUsingKeyFrames CreateAnimation(
        double from,
        double to,
        KeySpline spline,
        TimeSpan? duration = null)
    {
        var animationDuration = duration ?? MotionDuration;
        var animation = new DoubleAnimationUsingKeyFrames
        {
            Duration = new Duration(animationDuration),
            FillBehavior = FillBehavior.Stop
        };
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        animation.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromTimeSpan(animationDuration))
        {
            KeySpline = spline
        });
        animation.Freeze();
        return animation;
    }
}
