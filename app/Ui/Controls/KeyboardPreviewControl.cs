using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Nitrous.Ui.Theme;

using Brush = System.Windows.Media.Brush;
using Pen = System.Windows.Media.Pen;
using FontFamily = System.Windows.Media.FontFamily;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace Nitrous.Ui.Controls;

/// <summary>
/// The blueprint's keyboard stage: a 5-row ANSI grid drawn key by key, tinted by the four zone
/// colours, with the lid's N under it. Effects are animated from one rendering tick at about 30 fps
/// and only while <see cref="IsActive"/> is true, so a page that is not open costs nothing.
///
/// Everything is drawn in <see cref="OnRender"/>: 75 keycaps are two rounded rectangles each, which
/// is far cheaper than 75 elements in the visual tree and keeps the animation allocation-free.
/// </summary>
public sealed class KeyboardPreviewControl : FrameworkElement
{
    /// <summary>Row layouts from the blueprint: key widths in units, 15 units per row.</summary>
    private static readonly double[][] Rows =
    [
        [1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 2, 1],
        [1.5, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1.5],
        [1.75, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1.25],
        [1.25, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0.75, 1],
        [1, 1, 1, 1.25, 5, 1.25, 1, 1, 1, 1]
    ];

    public static readonly DependencyProperty ZoneColorsProperty = DependencyProperty.Register(
        nameof(ZoneColors), typeof(IList<Color>), typeof(KeyboardPreviewControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly SolidColorBrush KeyCapFallbackBrush = CreateFrozenBrush(Color.FromRgb(0x1A, 0x1E, 0x28));
    private static readonly Pen KeyEdgeFallbackPen = CreateFrozenPen(Color.FromRgb(0x2A, 0x30, 0x40), 1);
    private static readonly Typeface LidTypeface = new(
        new FontFamily("Bahnschrift"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    private readonly Dictionary<Color, SolidColorBrush> _brushCache = new(16);
    private Brush? _cachedEdgeBrush;
    private Pen? _cachedEdgePen;
    private Brush? _cachedLineBrush;
    private Pen? _cachedLinePen;

    public KeyboardPreviewControl()
    {
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ThemeManager.Changed -= InvalidateVisual;
        ThemeManager.Changed += InvalidateVisual;
        UpdateAnimationState();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ThemeManager.Changed -= InvalidateVisual;
        Stop();
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Pen CreateFrozenPen(Color color, double thickness)
    {
        var pen = new Pen(CreateFrozenBrush(color), thickness);
        pen.Freeze();
        return pen;
    }

    private SolidColorBrush GetFrozenBrush(Color color)
    {
        if (_brushCache.TryGetValue(color, out var brush))
            return brush;

        if (_brushCache.Count >= 256)
            _brushCache.Clear();

        brush = CreateFrozenBrush(color);
        _brushCache[color] = brush;
        return brush;
    }

    /// <summary>The effect name: Static, Breathing, Neon, Wave, Ripple, Zoom, Snake or Disco.</summary>
    public static readonly DependencyProperty EffectNameProperty = DependencyProperty.Register(
        nameof(EffectName), typeof(string), typeof(KeyboardPreviewControl),
        new FrameworkPropertyMetadata("Static", FrameworkPropertyMetadataOptions.AffectsRender, OnEffectNameChanged));

    public static readonly DependencyProperty BrightnessProperty = DependencyProperty.Register(
        nameof(Brightness), typeof(double), typeof(KeyboardPreviewControl),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SpeedProperty = DependencyProperty.Register(
        nameof(Speed), typeof(int), typeof(KeyboardPreviewControl),
        new FrameworkPropertyMetadata(4, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LidColorProperty = DependencyProperty.Register(
        nameof(LidColor), typeof(Color), typeof(KeyboardPreviewControl),
        new FrameworkPropertyMetadata(Colors.White, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>
    /// The cover logo's own level, 0..1. It is separate from <see cref="Brightness"/> because the
    /// lid has its own slider in the Area preset; the Global preset passes the global level.
    /// </summary>
    public static readonly DependencyProperty LidBrightnessProperty = DependencyProperty.Register(
        nameof(LidBrightness), typeof(double), typeof(KeyboardPreviewControl),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowLidProperty = DependencyProperty.Register(
        nameof(ShowLid), typeof(bool), typeof(KeyboardPreviewControl),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>True only while the LIGHT page is the visible page; stops the animation clock.</summary>
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
        nameof(IsActive), typeof(bool), typeof(KeyboardPreviewControl),
        new FrameworkPropertyMetadata(false, OnActiveChanged));

    public static readonly DependencyProperty SelectedZoneIndexProperty = DependencyProperty.Register(
        nameof(SelectedZoneIndex), typeof(int), typeof(KeyboardPreviewControl),
        new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsZonePickingEnabledProperty = DependencyProperty.Register(
        nameof(IsZonePickingEnabled), typeof(bool), typeof(KeyboardPreviewControl),
        new FrameworkPropertyMetadata(false, OnPickingChanged));

    public event Action<int>? ZoneClicked;

    private Rect _lastGridRect;

    public IList<Color>? ZoneColors
    {
        get => (IList<Color>?)GetValue(ZoneColorsProperty);
        set => SetValue(ZoneColorsProperty, value);
    }

    public string EffectName
    {
        get => (string)GetValue(EffectNameProperty);
        set => SetValue(EffectNameProperty, value);
    }

    public double Brightness
    {
        get => (double)GetValue(BrightnessProperty);
        set => SetValue(BrightnessProperty, value);
    }

    public int Speed
    {
        get => (int)GetValue(SpeedProperty);
        set => SetValue(SpeedProperty, value);
    }

    public Color LidColor
    {
        get => (Color)GetValue(LidColorProperty);
        set => SetValue(LidColorProperty, value);
    }

    public double LidBrightness
    {
        get => (double)GetValue(LidBrightnessProperty);
        set => SetValue(LidBrightnessProperty, value);
    }

    public bool ShowLid
    {
        get => (bool)GetValue(ShowLidProperty);
        set => SetValue(ShowLidProperty, value);
    }

    public bool IsActive
    {
        get => (bool)GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    public int SelectedZoneIndex
    {
        get => (int)GetValue(SelectedZoneIndexProperty);
        set => SetValue(SelectedZoneIndexProperty, value);
    }

    public bool IsZonePickingEnabled
    {
        get => (bool)GetValue(IsZonePickingEnabledProperty);
        set => SetValue(IsZonePickingEnabledProperty, value);
    }

    private static void OnPickingChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        var preview = (KeyboardPreviewControl)element;
        preview.Cursor = (bool)e.NewValue ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow;
    }

    protected override void OnMouseLeftButtonDown(System.Windows.Input.MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!IsZonePickingEnabled || _lastGridRect.Width <= 1) return;

        var p = e.GetPosition(this);
        if (!_lastGridRect.Contains(p)) return;

        var count = ZoneColors is { Count: > 1 } z ? z.Count : 4;
        var fraction = Math.Clamp((p.X - _lastGridRect.Left) / _lastGridRect.Width, 0, 0.999);
        var zone = Math.Min(count - 1, (int)(fraction * count));
        ZoneClicked?.Invoke(zone);
    }

    private static void OnActiveChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        var preview = (KeyboardPreviewControl)element;
        preview.UpdateAnimationState();
        if (!(bool)e.NewValue)
            preview.InvalidateVisual();
    }

    private static void OnEffectNameChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        ((KeyboardPreviewControl)element).UpdateAnimationState();
    }

    private void UpdateAnimationState()
    {
        if (IsActive && IsLoaded && !IsStatic)
            Start();
        else
            Stop();
    }

    private bool _running;
    private TimeSpan _lastFrame;
    private double _clock;

    private void Start()
    {
        if (_running) return;

        _running = true;
        _lastFrame = TimeSpan.MinValue;
        CompositionTarget.Rendering += OnFrame;
    }

    private void Stop()
    {
        if (!_running) return;

        _running = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    /// <summary>30 fps is enough for a preview and leaves the CPU alone; a static effect is drawn once.</summary>
    private void OnFrame(object? sender, EventArgs e)
    {
        if (!_running || IsStatic)
            return;

        if (e is not RenderingEventArgs args)
            return;

        if (_lastFrame == TimeSpan.MinValue)
        {
            _lastFrame = args.RenderingTime;
            return;
        }

        var delta = (args.RenderingTime - _lastFrame).TotalMilliseconds;
        if (delta < 33)
            return;

        _clock += delta / 1000.0;
        _lastFrame = args.RenderingTime;
        InvalidateVisual();
    }

    private bool IsStatic => string.Equals(EffectName, "Static", StringComparison.OrdinalIgnoreCase) ||
                             string.IsNullOrWhiteSpace(EffectName);

    private Pen CachedPen(Brush? resource, Pen fallback, ref Brush? cachedBrush, ref Pen? cachedPen)
    {
        if (resource is null)
            return fallback;

        if (!ReferenceEquals(cachedBrush, resource) || cachedPen is null)
        {
            var pen = new Pen(resource, 1);
            if (pen.CanFreeze) pen.Freeze();
            cachedBrush = resource;
            cachedPen = pen;
        }

        return cachedPen;
    }

    protected override Size MeasureOverride(Size availableSize) => new(360, 160);

    protected override void OnRender(DrawingContext dc)
    {
        var width = RenderSize.Width;
        var height = RenderSize.Height;
        if (width <= 1 || height <= 1) return;

        var keyCapBrush = TryFindResource("KeycapBrush") as Brush ?? KeyCapFallbackBrush;
        var edgePen = CachedPen(TryFindResource("KeycapEdgeBrush") as Brush, KeyEdgeFallbackPen, ref _cachedEdgeBrush, ref _cachedEdgePen);
        var wellBrush = TryFindResource("WellBrush") as Brush;
        var linePen = CachedPen(TryFindResource("LineBrush") as Brush, KeyEdgeFallbackPen, ref _cachedLineBrush, ref _cachedLinePen);

        var stage = ShowLid ? height - 34 : height;
        if (wellBrush is not null && stage > 4)
            dc.DrawRoundedRectangle(wellBrush, linePen, new Rect(0, 0, width, stage), 8, 8);

        var keyGap = 3.0;
        var padX = 10.0;
        var padY = 9.0;
        var gridWidth = Math.Max(1, width - (padX * 2));
        var innerStage = Math.Max(1, stage - (padY * 2));
        var rowHeight = Math.Min((innerStage - (4 * keyGap)) / 5.0, (gridWidth - (14 * keyGap)) / 15.0);
        if (rowHeight <= 2) return;

        var totalGridHeight = (5 * rowHeight) + (4 * keyGap);
        var left = (width - gridWidth) / 2;
        var top = Math.Max(padY, (stage - totalGridHeight) / 2);
        _lastGridRect = new Rect(left, top, gridWidth, totalGridHeight);
        var selectedZone = SelectedZoneIndex;
        var zoneCount = ZoneColors is { Count: > 1 } zc ? zc.Count : 4;

        for (var row = 0; row < Rows.Length; row++)
        {
            var weights = Rows[row];
            var totalWeight = 0.0;
            foreach (var weight in weights) totalWeight += weight;

            var usable = gridWidth - (keyGap * (weights.Length - 1));
            var x = left;
            var y = top + (row * (rowHeight + keyGap));

            foreach (var weight in weights)
            {
                var keyWidth = usable * (weight / totalWeight);
                var rect = new Rect(x, y, keyWidth, rowHeight);

                dc.DrawRoundedRectangle(keyCapBrush, edgePen, rect, 3.5, 3.5);

                var centerX = x + (rect.Width / 2);
                var frac = Math.Clamp((centerX - left) / Math.Max(1, gridWidth), 0, 0.999);
                var zoneIdx = Math.Min(zoneCount - 1, (int)(frac * zoneCount));
                var zone = ZoneAt(centerX, left, gridWidth, row, rect);
                var colour = Tint(zone, row, x / Math.Max(1, gridWidth), rect);
                var selFactor = selectedZone >= 0 && selectedZone < zoneCount && zoneIdx != selectedZone ? 0.35 : 1.0;

                if (Brightness > 0.005)
                {
                    var alphaWash = (byte)Math.Clamp(Math.Round(135 * Math.Clamp(Brightness, 0, 1) * selFactor), 0, 190);
                    if (alphaWash > 2)
                        dc.DrawRoundedRectangle(GetFrozenBrush(Color.FromArgb(alphaWash, colour.R, colour.G, colour.B)), null, rect, 3.5, 3.5);
                }

                x += keyWidth + keyGap;
            }
        }

        if (!ShowLid) return;

        // The lid's N: a wide, tracked initial with the logo colour behind it. Its level is the
        // cover logo's own slider - a logo at 0% is off, and the preview has to say so.
        var lidTop = stage + 8;
        var lid = new Rect((width - 72) / 2, lidTop, 72, 26);
        var lidLevel = Math.Clamp(LidBrightness, 0, 1);

        var lidInk = Color.FromRgb(
            (byte)Math.Clamp(LidColor.R * lidLevel, 0, 255),
            (byte)Math.Clamp(LidColor.G * lidLevel, 0, 255),
            (byte)Math.Clamp(LidColor.B * lidLevel, 0, 255));

        if (wellBrush is not null)
            dc.DrawRoundedRectangle(wellBrush, null, lid, 2, 2);

        var glow = GetFrozenBrush(Color.FromArgb((byte)(34 * lidLevel), LidColor.R, LidColor.G, LidColor.B));
        var lidPen = new Pen(GetFrozenBrush(Color.FromArgb((byte)Math.Max(45, 110 * lidLevel), LidColor.R, LidColor.G, LidColor.B)), 1);
        lidPen.Freeze();
        dc.DrawRoundedRectangle(glow, lidPen, lid, 2, 2);

        var text = new FormattedText(
            "N",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Windows.FlowDirection.LeftToRight,
            LidTypeface,
            16,
            GetFrozenBrush(lidInk),
            VisualTreeHelper.GetDpi(this).PixelsPerDip);

        dc.DrawText(text, new Point(lid.X + ((lid.Width - text.Width) / 2), lid.Y + ((lid.Height - text.Height) / 2)));
    }

    /// <summary>
    /// Which of the four zones a key belongs to. The keyboard's zones run left to right, so the
    /// column position decides it; the promise to the user is that Z1..Z4 match the printed order.
    /// </summary>
    private Color ZoneAt(double centreX, double left, double width, int row, Rect rect)
    {
        var zones = ZoneColors;
        if (zones is null || zones.Count == 0) return Color.FromRgb(0xB3, 0x88, 0xFF);

        if (zones.Count == 1) return zones[0];

        var fraction = Math.Clamp((centreX - left) / Math.Max(1, width), 0, 0.999);
        var index = Math.Min(zones.Count - 1, (int)(fraction * zones.Count));
        return zones[index];
    }

    private Color Tint(Color zone, int row, double fraction, Rect rect)
    {
        var effect = EffectName ?? "Static";
        var brightness = Math.Clamp(Brightness, 0, 1);
        var speed = Math.Clamp(Speed, 1, 9);

        // Each effect ends in a 0..1 multiplier on the zone colour; the shape of that curve is the
        // whole difference between them.
        var level = effect switch
        {
            "Breathing" => 0.55 + (0.45 * Math.Sin(_clock * 1.6 * speed / 4)),
            "Neon" => 0.75 + (0.25 * Math.Sin(_clock * 2.4 * speed / 4)),
            "Wave" => 0.5 + (0.5 * Math.Sin((_clock * 1.2 * speed / 4) - (fraction * 6))),
            "Ripple" => Ripple(fraction, row, speed),
            "Zoom" => 0.45 + (0.55 * Math.Abs(Math.Sin((_clock * 1.1 * speed / 4) + (fraction * 3)))),
            "Snake" => Snake(fraction, speed),
            "Disco" => 0.35 + (0.65 * Hash(fraction, row, Math.Floor(_clock * 3 * speed / 4))),
            _ => 1.0
        };

        var scale = brightness * Math.Clamp(level, 0.08, 1);

        // Neon walks the hue instead of dimming the zone colour.
        if (effect == "Neon")
        {
            var shift = (_clock * 40 * speed / 4) % 360;
            var hsl = ToHsl(zone);
            var (s, l) = NeonPalette(hsl.S, hsl.L);
            zone = FromHsl((hsl.H + shift) % 360, s, l);
        }

        return Color.FromRgb(
            (byte)Math.Clamp(zone.R * scale, 0, 255),
            (byte)Math.Clamp(zone.G * scale, 0, 255),
            (byte)Math.Clamp(zone.B * scale, 0, 255));
    }

    private double Ripple(double fraction, int row, int speed)
    {
        var centre = 0.5;
        var distance = Math.Abs(fraction - centre) * 2;
        return 0.35 + (0.65 * Math.Abs(Math.Sin((_clock * 1.4 * speed / 4) - (distance * 3))));
    }

    private double Snake(double fraction, int speed)
    {
        var head = (_clock * 0.25 * speed / 4) % 1.0;
        var distance = Math.Abs(fraction - head);
        distance = Math.Min(distance, 1 - distance);
        return distance < 0.08 ? 1.0 : 0.25;
    }

    private static double Hash(double fraction, int row, double frame)
    {
        var seed = (int)(fraction * 1000) ^ (row * 7919) ^ (int)frame;
        var value = Math.Abs(Math.Sin(seed * 12.9898) * 43758.5453) % 1.0;
        return value;
    }

    /// <summary>A near-white/grey/black base has no hue to walk, so Neon forces a vivid palette.</summary>
    internal static (double S, double L) NeonPalette(double saturation, double lightness) =>
        saturation < 0.25 ? (0.85, 0.55) : (saturation, lightness);

    private static (double H, double S, double L) ToHsl(Color colour)
    {
        double r = colour.R / 255.0, g = colour.G / 255.0, b = colour.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2;
        double h = 0, s = 0;

        if (max != min)
        {
            var d = max - min;
            s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            if (max == r) h = ((g - b) / d) + (g < b ? 6 : 0);
            else if (max == g) h = ((b - r) / d) + 2;
            else h = ((r - g) / d) + 4;
            h *= 60;
        }

        return (h, s, l);
    }

    private static Color FromHsl(double h, double s, double l)
    {
        if (s <= 0) return Color.FromRgb((byte)(l * 255), (byte)(l * 255), (byte)(l * 255));

        var c = (1 - Math.Abs((2 * l) - 1)) * s;
        var x = c * (1 - Math.Abs(((h / 60) % 2) - 1));
        var m = l - (c / 2);

        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };

        return Color.FromRgb(
            (byte)Math.Clamp((r + m) * 255, 0, 255),
            (byte)Math.Clamp((g + m) * 255, 0, 255),
            (byte)Math.Clamp((b + m) * 255, 0, 255));
    }
}
