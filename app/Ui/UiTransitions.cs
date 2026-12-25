using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Nitrous.Managers;

namespace Nitrous.Ui;

/// <summary>
/// Persisted toggle for page, tab and category slide transitions across both dashboards.
/// Defaults to on and follows Windows Animation effects.
/// </summary>
internal static class UiTransitionSettings
{
    private const string SettingKey = "PageTransitions";
    private static bool? _cachedSaved;

    /// <summary>Set true by <see cref="UiCapture"/> so offscreen captures render immediately at rest.</summary>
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
/// Shared lightweight transform-only slide helper for pages, tabs and Setup categories.
/// Avoids opacity layers (no extra render target per frame) and respects
/// <see cref="UiTransitionSettings"/>.
/// </summary>
internal static class UiTransitions
{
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
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
    }
}
