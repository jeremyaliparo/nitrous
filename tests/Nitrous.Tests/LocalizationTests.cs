using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Nitrous.Localization;
using Xunit;

namespace Nitrous.Tests;

public sealed class LocalizationTests
{
    [Fact]
    public void Catalog_HasExactCodesAndNativeNames()
    {
        var expected = new[]
        {
            ("en", "English"),
            ("ru", "Русский"),
            ("uk", "Українська"),
            ("tr", "Türkçe"),
            ("pt", "Português"),
            ("es", "Español"),
            ("de", "Deutsch"),
            ("fr", "Français"),
            ("id", "Bahasa Indonesia"),
        };

        Assert.Equal(expected.Length, Loc.Languages.Count);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i].Item1, Loc.Languages[i].Code);
            Assert.Equal(expected[i].Item2, Loc.Languages[i].NativeName);
            Assert.Equal(expected[i].Item2, Loc.NativeName(expected[i].Item1));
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
    public void EveryCatalogCode_HasEmbeddedJsonResourceObject()
    {
        var assembly = typeof(Loc).Assembly;
        foreach (var language in Loc.Languages)
        {
            using var stream = assembly.GetManifestResourceStream(
                $"Nitrous.Localization.strings.{language.Code}.json");
            Assert.NotNull(stream);
            using var document = JsonDocument.Parse(stream!);
            Assert.Equal(JsonValueKind.Object, document.RootElement.ValueKind);
        }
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
        Loc.UseLanguage("zz-unknown");
        Assert.Equal("en", Loc.Code);
        Loc.UseLanguage("en");
    }
}
