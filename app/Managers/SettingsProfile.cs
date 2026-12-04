using System;

namespace Nitrous.Managers;

/// <summary>
/// Which dashboard's settings are being read or written. The compact card and the desktop window
/// are separate processes and carry separate appearance: accent, background, sections, font, mode,
/// scale, opacity, corners, unit, scrollbars, card switches and window size all belong to one mode.
///
/// The compact dashboard keeps the unprefixed keys, so an existing install carries on where it was;
/// the desktop window reads and writes <c>Desktop</c>-prefixed keys and starts from defaults.
/// </summary>
internal static class SettingsProfile
{
    /// <summary>Empty for the compact dashboard, <c>Desktop</c> for the desktop window.</summary>
    public static string Prefix { get; private set; } = string.Empty;

    public static void Use(string prefix) =>
        Prefix = string.IsNullOrWhiteSpace(prefix) ? string.Empty : prefix.Trim();

    public static string Key(string name) => Prefix + name;

    public static T Get<T>(string name, T fallback) => SettingsManager.Get(Key(name), fallback);

    public static void Save(string name, object value) => SettingsManager.Save(Key(name), value);

    public static void Delete(string name) => SettingsManager.Delete(Key(name));
}
