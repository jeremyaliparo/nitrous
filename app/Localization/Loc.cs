using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using Nitrous.Managers;

namespace Nitrous.Localization;

public sealed record Language(string Code, string NativeName);

internal static class Loc
{
    public const string SettingKey = "UiLanguage";

    private static readonly (Language Language, string Culture)[] Catalog =
    [
        (new Language("en", "English"), "en-US"),
        (new Language("ru", "Русский"), "ru-RU"),
        (new Language("uk", "Українська"), "uk-UA"),
        (new Language("tr", "Türkçe"), "tr-TR"),
        (new Language("pt", "Português"), "pt-BR"),
        (new Language("es", "Español"), "es-ES"),
        (new Language("de", "Deutsch"), "de-DE"),
        (new Language("fr", "Français"), "fr-FR"),
        (new Language("id", "Bahasa Indonesia"), "id-ID"),
    ];

    private static volatile ImmutableDictionary<string, string> _map =
        ImmutableDictionary.Create<string, string>(StringComparer.Ordinal);

    public static string Code { get; private set; } = "en";

    public static IReadOnlyList<Language> Languages { get; } =
        Array.AsReadOnly(Array.ConvertAll(Catalog, entry => entry.Language));

    public static void Initialize()
    {
        UseLanguage(SettingsManager.Get(SettingKey, "en"));
    }

    public static void UseLanguage(string? code)
    {
        var normalized = TryNormalize(code, out var parsed) ? parsed : "en";
        var map = normalized == "en" ? ImmutableDictionary<string, string>.Empty : Load(normalized);

        _map = map;
        Code = normalized;

        var cultureName = "en-US";
        for (var i = 0; i < Catalog.Length; i++)
        {
            if (Catalog[i].Language.Code == normalized)
            {
                cultureName = Catalog[i].Culture;
                break;
            }
        }

        var culture = CultureInfo.GetCultureInfo(cultureName);
        Thread.CurrentThread.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
    }

    public static bool TryNormalize(string? code, out string normalized)
    {
        if (!string.IsNullOrWhiteSpace(code))
        {
            var trimmed = code.Trim().ToLowerInvariant();
            var separator = trimmed.IndexOfAny(['-', '_']);
            if (separator >= 0) trimmed = trimmed[..separator];

            for (var i = 0; i < Catalog.Length; i++)
            {
                if (Catalog[i].Language.Code == trimmed)
                {
                    normalized = trimmed;
                    return true;
                }
            }
        }

        normalized = "en";
        return false;
    }

    public static string NativeName(string code)
    {
        if (TryNormalize(code, out var normalized))
        {
            for (var i = 0; i < Catalog.Length; i++)
            {
                if (Catalog[i].Language.Code == normalized)
                    return Catalog[i].Language.NativeName;
            }
        }

        return "English";
    }

    public static string T(string english)
    {
        if (string.IsNullOrEmpty(english)) return english;
        return _map.TryGetValue(english, out var translated) && !string.IsNullOrEmpty(translated)
            ? translated
            : english;
    }

    internal static bool IsTranslationOf(string english, string candidate)
    {
        if (string.Equals(english, candidate, StringComparison.Ordinal)) return true;

        for (var i = 0; i < Catalog.Length; i++)
        {
            var code = Catalog[i].Language.Code;
            if (code == "en") continue;

            if (Load(code).TryGetValue(english, out var translated) &&
                string.Equals(translated, candidate, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    public static string F(string english, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, T(english), args);

    public static string X(string id) =>
        XamlKeys.TryGet(id, out var source) ? T(source) : id;

    private static ImmutableDictionary<string, string> Load(string code)
    {
        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            using var stream = assembly.GetManifestResourceStream($"Nitrous.Localization.strings.{code}.json");
            if (stream == null) return ImmutableDictionary<string, string>.Empty;

            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
            if (parsed == null) return ImmutableDictionary<string, string>.Empty;

            var builder = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
            foreach (var pair in parsed)
            {
                if (!string.IsNullOrEmpty(pair.Value))
                    builder[pair.Key] = pair.Value;
            }

            return builder.ToImmutable();
        }
        catch (Exception)
        {
            return ImmutableDictionary<string, string>.Empty;
        }
    }
}
