using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Nitrous.Ui;

/// <summary>
/// Shows an element for one window state and hides it otherwise. The maximise button needs two
/// glyphs - maximise when the window is restored, restore when it is maximised - and a style trigger
/// cannot reach template-free content children, so each glyph asks for its own state.
///
/// "Minor" (a minimised window) is treated as Normal: a minimised window is not maximised.
/// </summary>
public sealed class WindowStateVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var maximized = value is WindowState.Maximized;
        var wanted = string.Equals(parameter as string, "Maximized", StringComparison.OrdinalIgnoreCase);

        return maximized == wanted ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
