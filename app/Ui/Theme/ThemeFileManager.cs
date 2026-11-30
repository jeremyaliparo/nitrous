using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;
using Nitrous.Diagnostics;

using Color = System.Windows.Media.Color;

namespace Nitrous.Ui.Theme;

internal sealed record ThemeFileColors
{
    public Color? Background { get; init; }
    public Color? Foreground { get; init; }
    public Color? Secondary { get; init; }
    public Color? Tertiary { get; init; }
    public Color? Accent { get; init; }
    public Color? Link { get; init; }
    public Color? Warning { get; init; }
    public Color? Critical { get; init; }
    public Color? Success { get; init; }
    public Color? Elevated { get; init; }
}

internal sealed record ThemeFileDocument(
    int Format,
    string Id,
    string Name,
    ThemeFileColors Colors,
    string? Description = null,
    string? Author = null,
    string? License = null,
    string? Homepage = null,
    string? ClosedNotch = null,
    string? FilePath = null);

/// <summary>Strict, bounded import/export for the local format:1 theme file schema.</summary>
internal static class ThemeFileManager
{
    private const int MaximumBytes = 64 * 1024;
    private static readonly string ThemeDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nitrous", "Themes");

    private static readonly HashSet<string> RootKeys = new(StringComparer.Ordinal)
    {
        "format", "id", "name", "description", "author", "license", "homepage", "colors", "closedNotch"
    };

    private static readonly HashSet<string> ColorKeys = new(StringComparer.Ordinal)
    {
        "background", "foreground", "secondary", "tertiary", "accent", "link",
        "warning", "critical", "success", "elevated"
    };

    private static readonly JsonSerializerOptions ExportOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static ThemeFileDocument Import(string sourcePath)
    {
        var source = Path.GetFullPath(sourcePath);
        var bytes = ReadBounded(source);
        var parsed = Parse(bytes);
        Directory.CreateDirectory(ThemeDirectory);
        var target = StoredPath(parsed.Id);

        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
            return parsed with { FilePath = target };

        if (File.Exists(target))
        {
            var existingBytes = ReadBounded(target);
            if (bytes.AsSpan().SequenceEqual(existingBytes))
                return parsed with { FilePath = target };

            throw new IOException($"A theme with id '{parsed.Id}' already exists. The existing file was not overwritten.");
        }

        try
        {
            using var destination = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            destination.Write(bytes);
        }
        catch (IOException) when (File.Exists(target))
        {
            throw new IOException($"A theme with id '{parsed.Id}' already exists. The existing file was not overwritten.");
        }

        return parsed with { FilePath = target };
    }

    public static ThemeFileDocument? LoadStored(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        try
        {
            var fullPath = Path.GetFullPath(path);
            var directory = Path.GetFullPath(ThemeDirectory) + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(directory, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
                return null;

            return Parse(ReadBounded(fullPath)) with { FilePath = fullPath };
        }
        catch (Exception ex)
        {
            Logger.Info($"Theme: saved import could not be loaded ({ex.GetType().Name}); using the built-in palette.");
            return null;
        }
    }

    public static void ExportNewFile(string destinationPath, ThemeFileDocument theme)
    {
        var path = Path.GetFullPath(destinationPath);
        var payload = new ThemeExportFile
        {
            Format = 1,
            Id = theme.Id,
            Name = theme.Name,
            Description = theme.Description,
            Author = theme.Author,
            License = theme.License,
            Homepage = theme.Homepage,
            ClosedNotch = theme.ClosedNotch,
            Colors = new ThemeExportColors
            {
                Background = Hex(theme.Colors.Background),
                Foreground = Hex(theme.Colors.Foreground),
                Secondary = Hex(theme.Colors.Secondary),
                Tertiary = Hex(theme.Colors.Tertiary),
                Accent = Hex(theme.Colors.Accent),
                Link = Hex(theme.Colors.Link),
                Warning = Hex(theme.Colors.Warning),
                Critical = Hex(theme.Colors.Critical),
                Success = Hex(theme.Colors.Success),
                Elevated = Hex(theme.Colors.Elevated)
            }
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, ExportOptions);
        if (bytes.Length > MaximumBytes)
            throw new InvalidDataException("The exported theme exceeds the 64 KB limit.");

        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
    }

    private static ThemeFileDocument Parse(byte[] bytes)
    {
        ReadOnlyMemory<byte> json = bytes;
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            json = bytes.AsMemory(3);

        using var document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = 8
        });

        var root = document.RootElement;
        ValidateObject(root, RootKeys, "theme");
        var format = RequiredInt(root, "format");
        if (format != 1)
            throw new InvalidDataException($"Theme format {format} is not supported.");

        var id = RequiredString(root, "id", 64);
        if (id.Length == 0 || id.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
            throw new InvalidDataException("Theme id must use only ASCII letters, digits, hyphens, or underscores.");
        var name = RequiredString(root, "name", 100);
        if (name.Length == 0)
            throw new InvalidDataException("Theme name cannot be empty.");

        if (!root.TryGetProperty("colors", out var colorsElement) || colorsElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("The theme must contain a colors object.");
        ValidateObject(colorsElement, ColorKeys, "colors");

        var colors = new ThemeFileColors
        {
            Background = OptionalColor(colorsElement, "background"),
            Foreground = OptionalColor(colorsElement, "foreground"),
            Secondary = OptionalColor(colorsElement, "secondary"),
            Tertiary = OptionalColor(colorsElement, "tertiary"),
            Accent = OptionalColor(colorsElement, "accent"),
            Link = OptionalColor(colorsElement, "link"),
            Warning = OptionalColor(colorsElement, "warning"),
            Critical = OptionalColor(colorsElement, "critical"),
            Success = OptionalColor(colorsElement, "success"),
            Elevated = OptionalColor(colorsElement, "elevated")
        };

        var closedNotch = OptionalString(root, "closedNotch", 16);
        if (closedNotch is not null && closedNotch is not ("black" or "background"))
            throw new InvalidDataException("closedNotch must be 'black' or 'background'.");

        return new ThemeFileDocument(
            format,
            id,
            name,
            colors,
            OptionalString(root, "description", 500),
            OptionalString(root, "author", 100),
            OptionalString(root, "license", 100),
            OptionalString(root, "homepage", 500),
            closedNotch);
    }

    private static void ValidateObject(JsonElement element, HashSet<string> allowed, string label)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"The {label} value must be an object.");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!allowed.Contains(property.Name))
                throw new InvalidDataException($"Unknown {label} key '{property.Name}'.");
            if (!seen.Add(property.Name))
                throw new InvalidDataException($"Duplicate {label} key '{property.Name}'.");
        }
    }

    private static int RequiredInt(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property) ||
            property.ValueKind != JsonValueKind.Number || !property.TryGetInt32(out var value))
            throw new InvalidDataException($"'{propertyName}' must be an integer.");
        return value;
    }

    private static string RequiredString(JsonElement element, string propertyName, int maximumLength)
    {
        var value = OptionalString(element, propertyName, maximumLength);
        return value ?? throw new InvalidDataException($"'{propertyName}' must be a string.");
    }

    private static string? OptionalString(JsonElement element, string propertyName, int maximumLength)
    {
        if (!element.TryGetProperty(propertyName, out var property)) return null;
        if (property.ValueKind == JsonValueKind.Null) return null;
        if (property.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"'{propertyName}' must be a string.");

        var value = property.GetString() ?? string.Empty;
        if (value.Length > maximumLength)
            throw new InvalidDataException($"'{propertyName}' exceeds its {maximumLength}-character limit.");
        return value;
    }

    private static Color? OptionalColor(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property)) return null;
        if (property.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"Color '{propertyName}' must be a string.");
        return ParseColor(property.GetString() ?? string.Empty, propertyName);
    }

    private static Color ParseColor(string value, string label)
    {
        var text = value.Trim();
        if (text.StartsWith('#'))
        {
            var hex = text.AsSpan(1);
            if (hex.Length == 3)
            {
                if (!byte.TryParse(hex[..1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) ||
                    !byte.TryParse(hex.Slice(1, 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) ||
                    !byte.TryParse(hex.Slice(2, 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
                    throw new InvalidDataException($"Color '{label}' is invalid.");
                return Color.FromRgb((byte)(r * 17), (byte)(g * 17), (byte)(b * 17));
            }

            if (hex.Length == 6 && TryHexByte(hex, 0, out var r6) && TryHexByte(hex, 2, out var g6) && TryHexByte(hex, 4, out var b6))
                return Color.FromRgb(r6, g6, b6);

            if (hex.Length == 8 && TryHexByte(hex, 0, out var r8) && TryHexByte(hex, 2, out var g8) &&
                TryHexByte(hex, 4, out var b8) && TryHexByte(hex, 6, out var alpha))
                return Color.FromArgb(alpha, r8, g8, b8);
        }

        if (TryFunction(text, "rgb", out var rgb))
        {
            var values = rgb.Split(',');
            if (values.Length == 3 && TryRgbComponent(values[0], out var r) &&
                TryRgbComponent(values[1], out var g) && TryRgbComponent(values[2], out var b))
                return Color.FromRgb(r, g, b);
        }

        if (TryFunction(text, "hsl", out var hsl))
        {
            var values = hsl.Split(',');
            if (values.Length == 3 &&
                double.TryParse(values[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var hue) &&
                TryPercent(values[1], out var saturation) && TryPercent(values[2], out var lightness))
                return Hsl(hue, saturation, lightness);
        }

        throw new InvalidDataException($"Color '{label}' must be #rgb, #rrggbb, #rrggbbaa, rgb(), or hsl().");
    }

    private static bool TryHexByte(ReadOnlySpan<char> value, int offset, out byte parsed) =>
        byte.TryParse(value.Slice(offset, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out parsed);

    private static bool TryFunction(string text, string name, out string contents)
    {
        contents = string.Empty;
        if (!text.StartsWith(name + "(", StringComparison.OrdinalIgnoreCase) || !text.EndsWith(')'))
            return false;
        contents = text[(name.Length + 1)..^1];
        return true;
    }

    private static bool TryRgbComponent(string text, out byte value)
    {
        value = default;
        var component = text.Trim();
        var percent = component.EndsWith('%');
        var numberText = percent ? component[..^1] : component;
        if (!double.TryParse(numberText, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            return false;
        if (!double.IsFinite(number)) return false;
        var maximum = percent ? 100.0 : 255.0;
        if (number < 0 || number > maximum) return false;
        value = (byte)Math.Round(percent ? number * 2.55 : number);
        return true;
    }

    private static bool TryPercent(string text, out double value)
    {
        value = default;
        var component = text.Trim();
        if (!component.EndsWith('%') ||
            !double.TryParse(component[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
            !double.IsFinite(value) ||
            value is < 0 or > 100)
            return false;
        value /= 100;
        return true;
    }

    private static Color Hsl(double hue, double saturation, double lightness)
    {
        if (!double.IsFinite(hue) || hue is < 0 or > 360)
            throw new InvalidDataException("HSL hue must be between 0 and 360 degrees.");
        if (hue == 360) hue = 0;

        var h = hue / 360;
        double r;
        double g;
        double b;
        if (saturation == 0)
        {
            r = g = b = lightness;
        }
        else
        {
            var q = lightness < 0.5
                ? lightness * (1 + saturation)
                : lightness + saturation - (lightness * saturation);
            var p = (2 * lightness) - q;
            r = HueToRgb(p, q, h + (1.0 / 3));
            g = HueToRgb(p, q, h);
            b = HueToRgb(p, q, h - (1.0 / 3));
        }

        return Color.FromRgb(ToByte(r), ToByte(g), ToByte(b));
    }

    private static double HueToRgb(double p, double q, double t)
    {
        if (t < 0) t += 1;
        if (t > 1) t -= 1;
        if (t < 1.0 / 6) return p + ((q - p) * 6 * t);
        if (t < 1.0 / 2) return q;
        if (t < 2.0 / 3) return p + ((q - p) * (2.0 / 3 - t) * 6);
        return p;
    }

    private static byte ToByte(double value) => (byte)Math.Clamp(Math.Round(value * 255), 0, 255);

    private static byte[] ReadBounded(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("Theme file was not found.", path);
        if (info.Length > MaximumBytes) throw new InvalidDataException("Theme files must be 64 KB or smaller.");
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length > MaximumBytes) throw new InvalidDataException("Theme files must be 64 KB or smaller.");
        return bytes;
    }

    private static string StoredPath(string id) => Path.Combine(ThemeDirectory, id + ".json");

    private static string? Hex(Color? color) => color is Color value
        ? $"#{value.R:X2}{value.G:X2}{value.B:X2}{(value.A == 255 ? string.Empty : value.A.ToString("X2", CultureInfo.InvariantCulture))}"
        : null;

    private sealed class ThemeExportFile
    {
        public int Format { get; init; }
        public string Id { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string? Description { get; init; }
        public string? Author { get; init; }
        public string? License { get; init; }
        public string? Homepage { get; init; }
        public string? ClosedNotch { get; init; }
        public ThemeExportColors Colors { get; init; } = new();
    }

    private sealed class ThemeExportColors
    {
        public string? Background { get; init; }
        public string? Foreground { get; init; }
        public string? Secondary { get; init; }
        public string? Tertiary { get; init; }
        public string? Accent { get; init; }
        public string? Link { get; init; }
        public string? Warning { get; init; }
        public string? Critical { get; init; }
        public string? Success { get; init; }
        public string? Elevated { get; init; }
    }
}
