using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Nitrous.Managers;

using Application = System.Windows.Application;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using MouseEventHandler = System.Windows.Input.MouseEventHandler;
using Path = System.Windows.Shapes.Path;
using Point = System.Windows.Point;
using RepeatButton = System.Windows.Controls.Primitives.RepeatButton;

namespace Nitrous.Ui;

/// <summary>
/// Persisted toggle for Argus-style hover micro-motions on navigation, titlebar and action icons.
/// Defaults to on and follows Windows Animation effects.
/// </summary>
internal static class IconMotionSettings
{
    private const string SettingKey = "IconAnimations";
    private static bool? _cachedSaved;

    /// <summary>Set true by <see cref="UiCapture"/> so offscreen captures render icons at rest.</summary>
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
        IconMotion.OnSettingChanged();
    }
}

/// <summary>
/// Plays Argus-style finite hover micro-motions on icon <see cref="Path"/> elements inside
/// dashboard buttons, toggles and navigation tabs. Pure WPF transforms with zero idle overhead:
/// <see cref="CompositionTarget.Rendering"/> is attached only while an icon is actively moving.
/// </summary>
internal static class IconMotion
{
    private static readonly string[] KnownIconKeys =
    [
        "IconGear", "IconFan", "IconRestart", "IconSync",
        "IconPin", "IconCoffee", "IconKey", "IconBolt",
        "IconSound", "IconScene", "IconKeyboard", "IconDownload",
        "IconTray", "IconPlay", "IconFolder", "IconDash",
        "IconChip", "IconCpu", "IconGpu", "IconPower",
        "IconScreen", "IconInfo", "IconShield", "IconThermo",
        "IconPlug", "IconBattery", "IconClose", "IconCheck",
        "IconWarn", "IconPause"
    ];

    private sealed class ActivePlay
    {
        public required Path Target { get; init; }
        public required Transform? OriginalTransform { get; init; }
        public required Point OriginalOrigin { get; init; }
        public required double OriginalOpacity { get; init; }
        public required ScaleTransform Scale { get; init; }
        public required RotateTransform Rotate { get; init; }
        public required TranslateTransform Translate { get; init; }
        public required IconMotionSpec Spec { get; set; }
        public required long StartTicks { get; set; }
    }

    private static readonly List<ActivePlay> Active = new(4);
    private static Dictionary<Geometry, IconMotionSpec>? _geometrySpecs;
    private static bool _installed;
    private static bool _renderingHooked;
    private static TimeSpan _lastRenderingTime = TimeSpan.MinValue;

    public static void Install()
    {
        if (_installed)
            return;

        _installed = true;
        EventManager.RegisterClassHandler(
            typeof(ButtonBase),
            UIElement.MouseEnterEvent,
            new MouseEventHandler(OnButtonMouseEnter),
            false);
    }

    internal static void OnSettingChanged()
    {
        if (!IconMotionSettings.EffectiveEnabled)
            StopAll();
    }

    /// <summary>Plays Argus's springy entrance motion when a stateful icon swaps glyphs.</summary>
    public static void PlayEnter(Path? icon)
    {
        if (!IconMotionSettings.EffectiveEnabled || icon is not { IsLoaded: true, IsVisible: true })
            return;

        StartPlay(icon, IconMotionSpec.Enter);
    }

    /// <summary>Plays the icon's hover micro-motion when a toggle or action button changes state.</summary>
    public static void PlayOn(ButtonBase? button)
    {
        if (!IconMotionSettings.EffectiveEnabled ||
            button is not { IsLoaded: true, IsVisible: true, IsEnabled: true })
            return;

        if (FindIconPath(button) is { IsLoaded: true, IsVisible: true } icon)
            StartPlay(icon, ResolveSpec(icon));
    }

    private static void OnButtonMouseEnter(object sender, MouseEventArgs e)
    {
        if (!IconMotionSettings.EffectiveEnabled)
            return;

        if (sender is not ButtonBase button || !button.IsEnabled)
            return;

        if (button is CheckBox or RepeatButton)
            return;

        if (button.Name is "BtnMinimize" or "BtnMaximize" or "BtnClose")
            return;

        if (HasAncestor<ComboBox>(button))
            return;

        var icon = FindIconPath(button);
        if (icon is null || !icon.IsLoaded || !icon.IsVisible)
            return;

        var spec = ResolveSpec(icon);
        StartPlay(icon, spec);
    }

    private static void StartPlay(Path icon, IconMotionSpec spec)
    {
        var nowTicks = Stopwatch.GetTimestamp();
        for (var i = 0; i < Active.Count; i++)
        {
            if (ReferenceEquals(Active[i].Target, icon))
            {
                Active[i].Spec = spec;
                Active[i].StartTicks = nowTicks;
                ApplyPose(Active[i], spec.EvaluatePose(0.0));
                EnsureRenderingHook();
                return;
            }
        }

        var scale = new ScaleTransform(1.0, 1.0);
        var rotate = new RotateTransform(0.0);
        var translate = new TranslateTransform(0.0, 0.0);
        var group = new TransformGroup();
        group.Children.Add(scale);
        group.Children.Add(rotate);
        group.Children.Add(translate);

        var play = new ActivePlay
        {
            Target = icon,
            OriginalTransform = icon.RenderTransform,
            OriginalOrigin = icon.RenderTransformOrigin,
            OriginalOpacity = icon.Opacity,
            Scale = scale,
            Rotate = rotate,
            Translate = translate,
            Spec = spec,
            StartTicks = nowTicks
        };

        icon.RenderTransformOrigin = new Point(0.5, 0.5);
        icon.RenderTransform = group;
        ApplyPose(play, spec.EvaluatePose(0.0));
        Active.Add(play);
        EnsureRenderingHook();
    }

    private static void EnsureRenderingHook()
    {
        if (_renderingHooked)
            return;

        _renderingHooked = true;
        _lastRenderingTime = TimeSpan.MinValue;
        CompositionTarget.Rendering += OnRendering;
    }

    private static void UnhookRendering()
    {
        if (!_renderingHooked)
            return;

        _renderingHooked = false;
        _lastRenderingTime = TimeSpan.MinValue;
        CompositionTarget.Rendering -= OnRendering;
    }

    private static void StopAll()
    {
        for (var i = Active.Count - 1; i >= 0; i--)
        {
            Restore(Active[i]);
            Active.RemoveAt(i);
        }

        UnhookRendering();
    }

    private static void OnRendering(object? sender, EventArgs e)
    {
        if (e is RenderingEventArgs args)
        {
            if (args.RenderingTime == _lastRenderingTime)
                return;
            _lastRenderingTime = args.RenderingTime;
        }

        if (!IconMotionSettings.EffectiveEnabled || Active.Count == 0)
        {
            StopAll();
            return;
        }

        var nowTicks = Stopwatch.GetTimestamp();
        var freq = (double)Stopwatch.Frequency;

        for (var i = Active.Count - 1; i >= 0; i--)
        {
            var play = Active[i];
            var target = play.Target;
            var elapsedMs = (nowTicks - play.StartTicks) * 1000.0 / freq;
            var t = elapsedMs / play.Spec.DurationMs;

            if (!target.IsLoaded || !target.IsVisible || t >= 1.0)
            {
                Restore(play);
                Active.RemoveAt(i);
                continue;
            }

            ApplyPose(play, play.Spec.EvaluatePose(t));
        }

        if (Active.Count == 0)
            UnhookRendering();
    }

    private static void ApplyPose(ActivePlay play, IconPose pose)
    {
        play.Scale.ScaleX = pose.ScaleX;
        play.Scale.ScaleY = pose.ScaleY;
        play.Rotate.Angle = pose.AngleDegrees;
        play.Translate.X = pose.OffsetX;
        play.Translate.Y = pose.OffsetY;
        play.Target.Opacity = play.Spec.Kind == IconMotionKind.Enter ? pose.Opacity : play.OriginalOpacity;
    }

    private static void Restore(ActivePlay play)
    {
        play.Target.RenderTransform = play.OriginalTransform;
        play.Target.RenderTransformOrigin = play.OriginalOrigin;
        play.Target.Opacity = play.OriginalOpacity;
    }

    private static IconMotionSpec ResolveSpec(Path icon)
    {
        if (_geometrySpecs is null && Application.Current is { } app)
        {
            var map = new Dictionary<Geometry, IconMotionSpec>(KnownIconKeys.Length);
            foreach (var key in KnownIconKeys)
            {
                if (app.TryFindResource(key) is Geometry geometry)
                    map[geometry] = IconMotionMath.SpecForKey(key);
            }
            _geometrySpecs = map;
        }

        if (icon.Data is not null &&
            _geometrySpecs is not null &&
            _geometrySpecs.TryGetValue(icon.Data, out var byGeometry))
        {
            return byGeometry;
        }

        return IconMotionMath.SpecForKey(icon.Name);
    }

    private static Path? FindIconPath(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Path path &&
                path.Visibility == Visibility.Visible &&
                path.Data is not null &&
                path.Fill is not null)
            {
                var w = path.ActualWidth > 0.0 ? path.ActualWidth : path.Width;
                var h = path.ActualHeight > 0.0 ? path.ActualHeight : path.Height;
                if (double.IsFinite(w) && double.IsFinite(h) && w > 0.0 && h > 0.0 && w <= 28.0 && h <= 28.0)
                    return path;
            }

            if (FindIconPath(child) is { } nested)
                return nested;
        }

        return null;
    }

    private static bool HasAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node is not null)
        {
            if (node is T)
                return true;
            node = node is Visual
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }

        return false;
    }
}
