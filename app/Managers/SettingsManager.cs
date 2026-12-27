using System;
using System.Collections.Generic;
using System.Linq;
using System.Security;
using Microsoft.Win32;
using Nitrous.Diagnostics;

namespace Nitrous.Managers;

public static class SettingsManager
{
    private const string RegPath = @"Software\Nitrous";

    public static bool SuppressWrites { get; set; }

#if SANDBOX
    private static readonly object OverlayGate = new();
    private static Dictionary<string, object?>? _overlay;

    /// <summary>In-memory overlay scope: while active, settings read/write the overlay only.</summary>
    internal static IDisposable UseOverlay(IReadOnlyDictionary<string, object?>? seed = null)
    {
        lock (OverlayGate)
        {
            var previous = _overlay;
            _overlay = seed is null
                ? new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, object?>(seed, StringComparer.OrdinalIgnoreCase);
            return new OverlayScope(previous);
        }
    }

    private sealed class OverlayScope : IDisposable
    {
        private Dictionary<string, object?>? _previous;
        private bool _disposed;

        public OverlayScope(Dictionary<string, object?>? previous) => _previous = previous;

        public void Dispose()
        {
            lock (OverlayGate)
            {
                if (_disposed) return;
                _disposed = true;
                _overlay = _previous;
                _previous = null;
            }
        }
    }
#endif

    public static bool TrySave(string key, object value)
    {
#if SANDBOX
        lock (OverlayGate)
        {
            if (_overlay is not null) { _overlay[key] = value; return true; }
        }
#endif
        if (SuppressWrites) return true;
        try
        {
            using RegistryKey regKey = Registry.CurrentUser.CreateSubKey(RegPath);
            regKey.SetValue(key, value);
            return true;
        }
        catch (UnauthorizedAccessException ex) { Logger.Warn($"Settings: access denied saving '{key}'.", ex); }
        catch (SecurityException ex) { Logger.Warn($"Settings: security restriction saving '{key}'.", ex); }
        catch (Exception ex) { Logger.Warn($"Settings: failed to save '{key}'.", ex); }
        return false;
    }

    public static void Save(string key, object value) => TrySave(key, value);

    public static T Get<T>(string key, T defaultValue) =>
        TryGet<T>(key, out var value) ? value : defaultValue;

    public static bool TryGet<T>(string key, out T value)
    {
#if SANDBOX
        lock (OverlayGate)
        {
            if (_overlay is not null)
            {
                if (_overlay.TryGetValue(key, out var overlayValue) && overlayValue != null)
                {
                    try { value = (T)Convert.ChangeType(overlayValue, typeof(T))!; return true; }
                    catch (Exception ex) { Logger.Warn($"Settings: failed to read '{key}'.", ex); }
                }
                value = default!;
                return false;
            }
        }
#endif
        try
        {
            using RegistryKey? regKey = Registry.CurrentUser.OpenSubKey(RegPath);
            object? val = regKey?.GetValue(key);
            if (val != null)
            {
                value = (T)Convert.ChangeType(val, typeof(T))!;
                return true;
            }
        }
        catch (UnauthorizedAccessException) { }
        catch (SecurityException) { }
        catch (Exception ex) { Logger.Warn($"Settings: failed to read '{key}'.", ex); }

        value = default!;
        return false;
    }

    public static string[] GetValueNames()
    {
#if SANDBOX
        lock (OverlayGate)
        {
            if (_overlay is not null) return _overlay.Keys.ToArray();
        }
#endif
        try
        {
            using RegistryKey? regKey = Registry.CurrentUser.OpenSubKey(RegPath);
            return regKey?.GetValueNames() ?? Array.Empty<string>();
        }
        catch (Exception ex)
        {
            Logger.Warn("Settings: failed to enumerate values.", ex);
            return Array.Empty<string>();
        }
    }

    /// <summary>
    /// Returns only Nitrous' own registry values for the diagnostics export. This deliberately
    /// does not expose the rest of HKCU.
    /// </summary>
    public static Dictionary<string, object?> GetAllValues()
    {
#if SANDBOX
        lock (OverlayGate)
        {
            if (_overlay is not null)
                return new Dictionary<string, object?>(_overlay, StringComparer.OrdinalIgnoreCase);
        }
#endif
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using RegistryKey? regKey = Registry.CurrentUser.OpenSubKey(RegPath);
            if (regKey == null) return values;

            foreach (var name in regKey.GetValueNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                var value = regKey.GetValue(name);
                if (value != null) values[name] = value;
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("Settings: failed to read values for diagnostics.", ex);
        }

        return values;
    }

    public static void Delete(string key)
    {
#if SANDBOX
        lock (OverlayGate)
        {
            if (_overlay is not null) { _overlay.Remove(key); return; }
        }
#endif
        if (SuppressWrites) return;
        try
        {
            using RegistryKey? regKey = Registry.CurrentUser.OpenSubKey(RegPath, writable: true);
            regKey?.DeleteValue(key, throwOnMissingValue: false);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Settings: failed to delete '{key}'.", ex);
        }
    }
}
