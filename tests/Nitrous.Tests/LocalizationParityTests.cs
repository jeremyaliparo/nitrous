using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Nitrous.Localization;
using Xunit;

namespace Nitrous.Tests;

public sealed class LocalizationParityTests
{
    private static Dictionary<string, string> Load(string code)
    {
        var assembly = typeof(Nitrous.Localization.Loc).Assembly;
        using var stream = assembly.GetManifestResourceStream($"Nitrous.Localization.strings.{code}.json");
        Assert.NotNull(stream);
        var map = JsonSerializer.Deserialize<Dictionary<string, string>>(stream!);
        Assert.NotNull(map);
        return map!;
    }

    private static List<int> PlaceholderIndices(string text)
    {
        var indices = new List<int>();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '{')
            {
                if (i + 1 < text.Length && text[i + 1] == '{')
                {
                    i++;
                    continue;
                }

                var j = i + 1;
                while (j < text.Length && char.IsAsciiDigit(text[j])) j++;
                if (j > i + 1)
                    indices.Add(int.Parse(text[(i + 1)..j], CultureInfo.InvariantCulture));
                while (j < text.Length && text[j] != '}') j++;
                i = j;
            }
            else if (text[i] == '}' && i + 1 < text.Length && text[i + 1] == '}')
            {
                i++;
            }
        }

        indices.Sort();
        return indices;
    }

    private static (string Leading, string Trailing) EdgeWhitespace(string text)
    {
        var start = 0;
        while (start < text.Length && char.IsWhiteSpace(text[start])) start++;
        var end = text.Length;
        while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
        return (text[..start], text[end..]);
    }

    [Fact]
    public void English_IsNonEmpty_AndIdentityMapped()
    {
        var english = Load("en");
        Assert.NotEmpty(english);
        foreach (var pair in english)
        {
            Assert.False(string.IsNullOrEmpty(pair.Value), $"en '{pair.Key}' is empty");
            Assert.Equal(pair.Key, pair.Value);
        }
    }

    [Theory]
    [InlineData("ru")]
    [InlineData("uk")]
    [InlineData("tr")]
    [InlineData("pt")]
    [InlineData("es")]
    [InlineData("de")]
    [InlineData("fr")]
    [InlineData("id")]
    public void Resource_ParityWithEnglish(string code)
    {
        var english = Load("en");
        var map = Load(code);

        var missing = english.Keys.Except(map.Keys).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var extra = map.Keys.Except(english.Keys).OrderBy(k => k, StringComparer.Ordinal).ToList();
        Assert.True(missing.Count == 0, $"{code} missing keys: {string.Join(", ", missing)}");
        Assert.True(extra.Count == 0, $"{code} extra keys: {string.Join(", ", extra)}");

        foreach (var pair in map)
        {
            var key = pair.Key;
            var value = pair.Value;
            var source = english[key];

            Assert.False(string.IsNullOrEmpty(value), $"{code} '{key}' is empty");

            var actualIndices = PlaceholderIndices(value);
            var expectedIndices = PlaceholderIndices(source);
            Assert.True(
                actualIndices.SequenceEqual(expectedIndices),
                $"{code} '{key}' placeholders [{string.Join(",", actualIndices)}] != en [{string.Join(",", expectedIndices)}]");

            Assert.True(
                value.Count(c => c == '\n') == source.Count(c => c == '\n'),
                $"{code} '{key}' newline count differs from en");

            Assert.True(
                EdgeWhitespace(value) == EdgeWhitespace(source),
                $"{code} '{key}' leading/trailing whitespace differs from en");
        }
    }

    [Fact]
    public void UseLanguage_TranslatesNotManaged()
    {
        var english = Load("en");
        var englishValue = english["Not managed"];

        try
        {
            foreach (var code in new[] { "ru", "uk", "tr", "pt", "es", "de", "fr", "id" })
            {
                var map = Load(code);
                Loc.UseLanguage(code);
                var translated = Loc.T("Not managed");
                Assert.Equal(map["Not managed"], translated);
                Assert.NotEqual(englishValue, translated);
            }
        }
        finally
        {
            Loc.UseLanguage("en");
        }
    }
}
