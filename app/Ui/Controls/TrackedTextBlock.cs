using System.Globalization;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;

using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using FontFamily = System.Windows.Media.FontFamily;
using FontStyle = System.Windows.FontStyle;
using Point = System.Windows.Point;
using Size = System.Windows.Size;
using SystemFonts = System.Windows.SystemFonts;

namespace Nitrous.Ui.Controls;

/// <summary>
/// A single-line label drawn glyph by glyph so it can be tracked (letter-spaced).
///
/// WPF's TextBlock has no letter-spacing property, and the v2 blueprint tracks every uppercase
/// label from 0.08em to 0.24em. Faking it with thin spaces only gives one fixed width and puts
/// junk characters into the text, so this draws one <see cref="GlyphRun"/> with the advance of
/// every glyph widened by <see cref="Tracking"/>.
///
/// Display only. It is not selectable and exposes no text to automation, which is why it is for
/// headings and labels - never for a value the user might want to copy. Anything the glyph map
/// cannot resolve (a fallback character) is drawn as plain text with no tracking rather than
/// dropped.
/// </summary>
[ContentProperty(nameof(Text))]
public sealed class TrackedTextBlock : FrameworkElement
{
    private static readonly FontFamily DefaultFont = SystemFonts.MessageFontFamily;

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(TrackedTextBlock),
        new FrameworkPropertyMetadata(
            string.Empty,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Extra space between characters, in em (the blueprint's <c>letter-spacing</c>).</summary>
    public static readonly DependencyProperty TrackingProperty = DependencyProperty.Register(
        nameof(Tracking), typeof(double), typeof(TrackedTextBlock),
        new FrameworkPropertyMetadata(
            0.0,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontFamilyProperty = DependencyProperty.Register(
        nameof(FontFamily), typeof(FontFamily), typeof(TrackedTextBlock),
        new FrameworkPropertyMetadata(
            DefaultFont,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontSizeProperty = DependencyProperty.Register(
        nameof(FontSize), typeof(double), typeof(TrackedTextBlock),
        new FrameworkPropertyMetadata(
            12.0,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontWeightProperty = DependencyProperty.Register(
        nameof(FontWeight), typeof(FontWeight), typeof(TrackedTextBlock),
        new FrameworkPropertyMetadata(
            FontWeights.Normal,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontStyleProperty = DependencyProperty.Register(
        nameof(FontStyle), typeof(FontStyle), typeof(TrackedTextBlock),
        new FrameworkPropertyMetadata(
            FontStyles.Normal,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontStretchProperty = DependencyProperty.Register(
        nameof(FontStretch), typeof(FontStretch), typeof(TrackedTextBlock),
        new FrameworkPropertyMetadata(
            FontStretches.Normal,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
        nameof(Foreground), typeof(Brush), typeof(TrackedTextBlock),
        new FrameworkPropertyMetadata(
            Brushes.White,
            FrameworkPropertyMetadataOptions.AffectsRender));

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public double Tracking
    {
        get => (double)GetValue(TrackingProperty);
        set => SetValue(TrackingProperty, value);
    }

    public FontFamily FontFamily
    {
        get => (FontFamily)GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    public double FontSize
    {
        get => (double)GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public FontWeight FontWeight
    {
        get => (FontWeight)GetValue(FontWeightProperty);
        set => SetValue(FontWeightProperty, value);
    }

    public FontStyle FontStyle
    {
        get => (FontStyle)GetValue(FontStyleProperty);
        set => SetValue(FontStyleProperty, value);
    }

    public FontStretch FontStretch
    {
        get => (FontStretch)GetValue(FontStretchProperty);
        set => SetValue(FontStretchProperty, value);
    }

    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    private Typeface Typeface => new(FontFamily, FontStyle, FontWeight, FontStretch);

    protected override Size MeasureOverride(Size availableSize)
    {
        if (TryMeasure(Text, out var width, out var height))
            return new Size(width, height);

        if (string.IsNullOrEmpty(Text))
            return new Size(0, 0);

        // Glyph fallback is what OnRender draws, so measure that instead of collapsing to 0x0.
        var formatted = BuildFallback(Text);
        return new Size(formatted.Width, formatted.Height);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var text = Text;
        if (string.IsNullOrEmpty(text))
            return;

        if (Build(text) is { } run)
        {
            dc.DrawGlyphRun(Foreground, run);
            return;
        }

        DrawFallback(dc, text);
    }

    /// <summary>Width of the tracked run, or false when the font cannot describe the text.</summary>
    private bool TryMeasure(string? text, out double width, out double height)
    {
        width = 0;
        height = 0;

        if (string.IsNullOrEmpty(text) || !Typeface.TryGetGlyphTypeface(out var face))
            return false;

        var map = face.CharacterToGlyphMap;
        var em = FontSize;
        var tracking = Tracking * em;
        var advance = 0.0;

        foreach (var character in text)
        {
            if (!map.TryGetValue(character, out var glyph))
                return false;

            advance += (face.AdvanceWidths[glyph] * em) + tracking;
        }

        // The last character carries no trailing gap.
        width = Math.Max(0, advance - tracking);
        height = face.Height * em;
        return width > 0;
    }

    private GlyphRun? Build(string text)
    {
        if (!Typeface.TryGetGlyphTypeface(out var face))
            return null;

        var map = face.CharacterToGlyphMap;
        var em = FontSize;
        var tracking = Tracking * em;
        var indices = new ushort[text.Length];
        var advances = new double[text.Length];

        for (var index = 0; index < text.Length; index++)
        {
            if (!map.TryGetValue(text[index], out var glyph))
                return null;

            indices[index] = (ushort)glyph;
            advances[index] = (face.AdvanceWidths[glyph] * em) + (index == text.Length - 1 ? 0 : tracking);
        }

        return new GlyphRun(
            face,
            0,
            false,
            em,
            (float)VisualTreeHelper.GetDpi(this).PixelsPerDip,
            indices,
            new Point(0, face.Baseline * em),
            advances,
            null,
            null,
            null,
            null,
            null,
            null);
    }

    private FormattedText BuildFallback(string text) => new(
        text,
        CultureInfo.CurrentUICulture,
        System.Windows.FlowDirection.LeftToRight,
        Typeface,
        FontSize,
        Foreground,
        VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private void DrawFallback(DrawingContext dc, string text)
    {
        var formatted = BuildFallback(text);

        dc.DrawText(
            formatted,
            new Point(0, Math.Max(0, (RenderSize.Height - formatted.Height) / 2)));
    }
}
