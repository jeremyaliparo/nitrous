using System;
using System.Drawing;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using Nitrous.Ui.Theme;
using Xunit;

using Color = System.Windows.Media.Color;

namespace Nitrous.Tests;

internal static class EmbeddedXaml
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    public static XDocument Load(string resourceName)
    {
        using var stream = typeof(EmbeddedXaml).Assembly.GetManifestResourceStream(resourceName);
        Assert.NotNull(stream);
        return XDocument.Load(stream!);
    }

    public static XDocument LoadSetupPage() => Load("Nitrous.Tests.DesktopSetupPage.xaml");
    public static XDocument LoadDesktopDashboard() => Load("Nitrous.Tests.DesktopDashboard.xaml");
    public static XDocument LoadCompactDashboard() => Load("Nitrous.Tests.NitrousDashboard.xaml");

    public static XElement ByName(XDocument doc, string localName, string name) =>
        Assert.Single(doc.Descendants(), e =>
            e.Name.LocalName == localName &&
            ((string?)e.Attribute(XamlNs + "Name") == name || (string?)e.Attribute("Name") == name));

    public static string Attr(XElement el, string localName) =>
        (string?)el.Attribute(localName) ?? "";
}

internal static class ThemeTestHelper
{
    public static ResourceDictionary Build(
        bool light,
        Color? accent = null,
        ThemePalette.ThemeSurface? surface = null,
        ThemePalette.ThemeCard card = ThemePalette.ThemeCard.Default) =>
        ThemePalette.Build(
            accent ?? ThemePalette.DefaultAccent,
            surface ?? (light ? ThemePalette.ThemeSurface.Paper : ThemePalette.ThemeSurface.Midnight),
            card,
            light);

    public static Color GetColor(ResourceDictionary dict, string key) =>
        Assert.IsType<SolidColorBrush>(dict[key]).Color;

    public static double Contrast(Color a, Color b)
    {
        var la = ThemePalette.Luminance(a);
        var lb = ThemePalette.Luminance(b);
        var hi = Math.Max(la, lb);
        var lo = Math.Min(la, lb);
        return (hi + 0.05) / (lo + 0.05);
    }
}

internal static class BitmapTestHelper
{
    public static int CountNonTransparentPixels(Bitmap bmp)
    {
        var count = 0;
        for (var y = 0; y < bmp.Height; y++)
            for (var x = 0; x < bmp.Width; x++)
                if (bmp.GetPixel(x, y).A > 0)
                    count++;
        return count;
    }

    public static bool PixelsDiffer(Bitmap a, Bitmap b)
    {
        if (a.Width != b.Width || a.Height != b.Height) return true;
        for (var y = 0; y < a.Height; y++)
            for (var x = 0; x < a.Width; x++)
                if (a.GetPixel(x, y) != b.GetPixel(x, y))
                    return true;
        return false;
    }
}
