using System;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Nitrous.Ui;

/// <summary>
/// The transition a live plot plays when a sample arrives: the finished series travels the one
/// sample distance into place instead of jumping there. It runs for a fraction of the poll
/// interval and then stops, so the plot is still between samples - a permanent render loop would
/// keep re-rasterising the plot area every frame for no visible gain.
/// </summary>
internal static class UiMotion
{
    public static void SlideIn(TranslateTransform? transform, double distance, double milliseconds = 200)
    {
        if (transform is null || distance < 0.5) return;

        var duration = TimeSpan.FromMilliseconds(milliseconds);

        // Drop the previous run: its held end value would otherwise win over the new start.
        transform.BeginAnimation(TranslateTransform.XProperty, null);
        transform.X = distance;
        transform.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(distance, 0, duration)
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
    }

    /// <summary>The pixel distance one sample covers at the current width and time span.</summary>
    public static double Step(double pixelWidth, TimeSpan interval, int spanMinutes)
    {
        var span = Math.Max(1, spanMinutes) * 60.0;
        return pixelWidth * interval.TotalSeconds / span;
    }
}
