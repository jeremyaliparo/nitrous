using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Nitrous.Localization;
using Xunit;

namespace Nitrous.Tests;

public sealed class LocalizationTests
{
    public static IEnumerable<object[]> NonEnglishCodes =>
        Loc.Languages.Where(l => l.Code != "en").Select(l => new object[] { l.Code });

    private static Dictionary<string, string> Load(string code)
    {
        var assembly = typeof(Loc).Assembly;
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
    public void Catalog_HasValidUniqueEntriesAndEnglishFirst()
    {
        Assert.True(Loc.Languages.Count >= 9);
        Assert.Equal("en", Loc.Languages[0].Code);
        Assert.Equal(Loc.Languages.Count, Loc.Languages.Select(l => l.Code).Distinct(StringComparer.Ordinal).Count());
        foreach (var language in Loc.Languages)
        {
            Assert.False(string.IsNullOrWhiteSpace(language.Code));
            Assert.False(string.IsNullOrWhiteSpace(language.NativeName));
            Assert.Equal(language.NativeName, Loc.NativeName(language.Code));
        }
    }

    [Theory]
    [InlineData(null, false, "en")]
    [InlineData("", false, "en")]
    [InlineData("EN", true, "en")]
    [InlineData("ru-RU", true, "ru")]
    [InlineData("pt_BR", true, "pt")]
    [InlineData("xx", false, "en")]
    public void TryNormalize_HandlesEdgeCases(string? input, bool expectedOk, string expectedCode)
    {
        var ok = Loc.TryNormalize(input, out var normalized);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedCode, normalized);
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
    [MemberData(nameof(NonEnglishCodes))]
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
    public void UseLanguage_TranslatesNotManaged_InAllNonEnglishLocales()
    {
        var englishValue = Load("en")["Not managed"];

        try
        {
            foreach (var language in Loc.Languages.Where(l => l.Code != "en"))
            {
                var map = Load(language.Code);
                Loc.UseLanguage(language.Code);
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

    [Fact]
    public void NoCapText_FitsWidenedGpuClockInput_InAllLocales()
    {
        try
        {
            foreach (var language in Loc.Languages)
            {
                Loc.UseLanguage(language.Code);
                Assert.True(Loc.T("No cap").Length <= 16,
                    $"{language.Code}: '{Loc.T("No cap")}' exceeds MaxLength=16");
            }
        }
        finally
        {
            Loc.UseLanguage("en");
        }
    }

    [Fact]
    public void IsTranslationOf_RecognizesEnglishAndTranslationsOnly()
    {
        Assert.True(Loc.IsTranslationOf("Daily occasion", "Повседневный случай"));
        Assert.True(Loc.IsTranslationOf("Daily occasion", "Daily occasion"));
        Assert.False(Loc.IsTranslationOf("Daily occasion", "Daily"));
    }

    [Fact]
    public void English_Fallback_Format_AndXamlUnknown()
    {
        Loc.UseLanguage("en");
        Assert.Equal("en", Loc.Code);
        Assert.Equal("Held 50 W / 10 A", Loc.F("Held {0} W / {1} A", 50, 10));
        Assert.Equal("Untranslated text", Loc.T("Untranslated text"));
        Assert.Equal("NoSuchKey", Loc.X("NoSuchKey"));
    }

    [Fact]
    public void InvalidCode_FallsBackToEnglish()
    {
        try
        {
            Loc.UseLanguage("zz-unknown");
            Assert.Equal("en", Loc.Code);
        }
        finally
        {
            Loc.UseLanguage("en");
        }
    }
}
