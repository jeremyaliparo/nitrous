using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using WpfPanel = System.Windows.Controls.Panel;
using WpfSize = System.Windows.Size;

namespace Nitrous.Ui.Controls;

/// <summary>
/// Compact responsive card layout for the dashboard Overview. The profile card spans the row;
/// metric cards flow in two columns on narrow windows, three at the default width, and four on
/// wider screens.
/// </summary>
public sealed class ResponsiveBentoPanel : WpfPanel
{
    public static readonly DependencyProperty IsFullWidthProperty = DependencyProperty.RegisterAttached(
        "IsFullWidth", typeof(bool), typeof(ResponsiveBentoPanel), new FrameworkPropertyMetadata(false));

    private Window? _observedWindow;

    public ResponsiveBentoPanel()
    {
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public static void SetIsFullWidth(DependencyObject element, bool value) =>
        element.SetValue(IsFullWidthProperty, value);

    public static bool GetIsFullWidth(DependencyObject element) =>
        (bool)element.GetValue(IsFullWidthProperty);

    protected override WpfSize MeasureOverride(WpfSize availableSize)
    {
        var columns = GetColumnCount(availableSize.Width);
        var width = double.IsInfinity(availableSize.Width) ? ActualWidth : availableSize.Width;
        if (width <= 0) width = 520;

        var gap = 10.0;
        var cellWidth = Math.Max(0, (width - gap * (columns - 1)) / columns);
        var rows = BuildRows(InternalChildren.Cast<UIElement>(), columns);
        var height = 0.0;

        foreach (var row in rows)
        {
            var rowHeight = 0.0;
            foreach (var item in row)
            {
                var span = GetIsFullWidth(item) ? columns : 1;
                var itemWidth = cellWidth * span + gap * (span - 1);
                item.Measure(new WpfSize(itemWidth, double.PositiveInfinity));
                rowHeight = Math.Max(rowHeight, item.DesiredSize.Height);
            }

            height += rowHeight + gap;
        }

        if (rows.Count > 0) height -= gap;
        return new WpfSize(width, height);
    }

    protected override WpfSize ArrangeOverride(WpfSize finalSize)
    {
        var columns = GetColumnCount(finalSize.Width);
        var gap = 10.0;
        var cellWidth = Math.Max(0, (finalSize.Width - gap * (columns - 1)) / columns);
        var rows = BuildRows(InternalChildren.Cast<UIElement>(), columns);
        var y = 0.0;

        foreach (var row in rows)
        {
            var rowHeight = row.Max(item => item.DesiredSize.Height);
            var column = 0;
            foreach (var item in row)
            {
                var span = GetIsFullWidth(item) ? columns : 1;
                var itemWidth = cellWidth * span + gap * (span - 1);
                item.Arrange(new Rect(column * (cellWidth + gap), y, itemWidth, rowHeight));
                column += span;
            }

            y += rowHeight + gap;
        }

        return new WpfSize(finalSize.Width, Math.Max(0, y - (rows.Count > 0 ? gap : 0)));
    }

    private static List<List<UIElement>> BuildRows(IEnumerable<UIElement> children, int columns)
    {
        var rows = new List<List<UIElement>>();
        var row = new List<UIElement>(columns);

        foreach (var child in children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;

            if (GetIsFullWidth(child))
            {
                if (row.Count > 0)
                {
                    rows.Add(row);
                    row = new List<UIElement>(columns);
                }

                rows.Add(new List<UIElement> { child });
                continue;
            }

            row.Add(child);
            if (row.Count == columns)
            {
                rows.Add(row);
                row = new List<UIElement>(columns);
            }
        }

        if (row.Count > 0) rows.Add(row);
        return rows;
    }

    private int GetColumnCount(double availableWidth)
    {
        var windowWidth = Window.GetWindow(this)?.ActualWidth ?? availableWidth;
        if (windowWidth >= 1200) return 4;
        return windowWidth >= 900 ? 3 : 2;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var window = Window.GetWindow(this);
        if (ReferenceEquals(window, _observedWindow)) return;

        if (_observedWindow != null) _observedWindow.SizeChanged -= OnWindowSizeChanged;
        _observedWindow = window;
        if (_observedWindow != null) _observedWindow.SizeChanged += OnWindowSizeChanged;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_observedWindow != null) _observedWindow.SizeChanged -= OnWindowSizeChanged;
        _observedWindow = null;
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e) => InvalidateMeasure();
}
