using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Nitrous.Diagnostics;

using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Application = System.Windows.Application;

namespace Nitrous.Ui;

/// <summary>
/// The theme's own contact sheet: every structural token with the hex it resolved to, the type
/// scale, and the icon sprite. Development only - it is reached through
/// <c>--screenshot swatches</c> and is never linked from the UI.
///
/// It reads the same resources the pages read, so a missing key or an icon that did not parse
/// shows up as MISSING instead of as an invisible control on a real page.
/// </summary>
public sealed partial class SwatchWindow : Window
{
    private static readonly string[] TokenKeys =
    [
        "Bg0Brush", "Bg1Brush", "Bg2Brush", "Bg3Brush",
        "ChromeBrush", "Chrome2Brush", "WellBrush",
        "LineBrush", "Line2Brush", "TrackBrush",
        "KeycapBrush", "KeycapEdgeBrush", "CardGradBrush",
        "AccentBrush", "AccentSoftBrush", "AccentDeepBrush",
        "TextPrimaryBrush", "TextMutedBrush", "TextDimBrush",
        "DangerBrush", "WarnBrush", "SuccessBrush", "CyanBrush", "SeriesGpuBrush"
    ];

    public SwatchWindow()
    {
        InitializeComponent();

        TokenList.ItemsSource = TokenKeys.Select(Describe).ToList();
        IconList.ItemsSource = IconResources().Select(Describe).ToList();

        // Synthetic but deterministic, so the sparkline can be judged without live telemetry.
        var points = new double[60];
        for (var index = 0; index < points.Length; index++)
            points[index] = 52 + (16 * Math.Sin(index / 6.5)) + (index * 0.12);

        SparkA.Points = points;
    }

    private static TokenEntry Describe(string key)
    {
        var brush = Lookup(key) as Brush;

        if (brush is null)
        {
            Logger.Warn($"Swatches: '{key}' is not in the application resources.");
            return new TokenEntry(key, Brushes.Transparent, "MISSING");
        }

        return new TokenEntry(key, brush, Hex(brush));
    }

    private static IconEntry Describe(KeyValuePair<string, object> entry) =>
        new(entry.Key, (Geometry)entry.Value);

    private static object? Lookup(string key) =>
        Application.Current.TryFindResource(key);

    /// <summary>Every icon geometry installed from the sprite, by key.</summary>
    private static IEnumerable<KeyValuePair<string, object>> IconResources() =>
        Application.Current.Resources.MergedDictionaries
            .SelectMany(dictionary => dictionary.Keys.Cast<object>()
                .Where(key => key is string name && name.StartsWith("Icon", StringComparison.Ordinal))
                .Select(key => new KeyValuePair<string, object>((string)key, dictionary[key])))
            .OrderBy(pair => pair.Key);

    /// <summary>#RRGGBB, prefixed with the alpha when the brush is translucent.</summary>
    private static string Hex(Brush brush) => brush switch
    {
        SolidColorBrush solid => solid.Color.A == 255
            ? $"#{solid.Color.R:X2}{solid.Color.G:X2}{solid.Color.B:X2}"
            : $"{solid.Color.A:X2}·#{solid.Color.R:X2}{solid.Color.G:X2}{solid.Color.B:X2}",
        LinearGradientBrush gradient when gradient.GradientStops.Count > 0 =>
            $"#{gradient.GradientStops[0].Color.R:X2}{gradient.GradientStops[0].Color.G:X2}{gradient.GradientStops[0].Color.B:X2} … " +
            $"#{gradient.GradientStops[^1].Color.R:X2}{gradient.GradientStops[^1].Color.G:X2}{gradient.GradientStops[^1].Color.B:X2}",
        _ => brush.GetType().Name
    };

    private sealed record TokenEntry(string Key, Brush Brush, string Hex);

    private sealed record IconEntry(string Key, Geometry Data);
}
