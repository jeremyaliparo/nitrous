using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Nitrous.Diagnostics;

namespace Nitrous.Managers;

/// <summary>Creates and repairs the per-user Start Menu shortcut used by Windows Search.</summary>
public static class ShortcutManager
{
    private const string ShortcutSetting = "StartMenuShortcutExe";
    private const string ShortcutName = "Nitrous.lnk";

    /// <summary>
    /// Checks the saved target and the shortcut once at engine startup. An empty saved target
    /// means the user chose not to have a Start Menu shortcut.
    /// </summary>
    public static void RepairIfWanted()
    {
        var savedExe = SettingsManager.Get(ShortcutSetting, string.Empty);
        if (string.IsNullOrWhiteSpace(savedExe)) return;

        var shortcutPath = GetShortcutPath();
        if (shortcutPath == null) return;

        var shortcutExists = File.Exists(shortcutPath);
        var currentExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentExe))
        {
            Logger.Warn("Shortcut: could not find the current executable path.");
            return;
        }

        if (shortcutExists && string.Equals(savedExe, currentExe, StringComparison.OrdinalIgnoreCase))
            return;

        if (!WriteShortcut(shortcutPath, currentExe, out var error))
        {
            Logger.Warn($"Shortcut: could not repair '{shortcutPath}': {error}");
            return;
        }

        SettingsManager.TrySave(ShortcutSetting, currentExe);
        Logger.Info($"Shortcut: repaired Start Menu shortcut for '{currentExe}'.");
    }

    /// <summary>Applies the user's Start Menu choice and stores the executable that owns it.</summary>
    public static bool ApplyChoice(bool enabled, out string error)
    {
        error = string.Empty;
        var shortcutPath = GetShortcutPath();
        if (shortcutPath == null)
        {
            error = "The current user's Start Menu folder is unavailable.";
            return false;
        }

        if (!enabled)
        {
            try
            {
                if (File.Exists(shortcutPath))
                    File.Delete(shortcutPath);
            }
            catch (Exception ex)
            {
                Logger.Warn("Shortcut: could not remove the Start Menu shortcut.", ex);
                error = ex.Message;
                return false;
            }

            if (!SettingsManager.TrySave(ShortcutSetting, string.Empty))
            {
                error = "Nitrous could not save the shortcut choice.";
                return false;
            }

            return true;
        }

        var executable = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executable))
        {
            error = "Nitrous could not find its executable path.";
            return false;
        }

        if (!WriteShortcut(shortcutPath, executable, out error))
            return false;

        if (!SettingsManager.TrySave(ShortcutSetting, executable))
        {
            error = "The shortcut was created, but Nitrous could not save the shortcut choice.";
            return false;
        }

        return true;
    }

    private static string? GetShortcutPath()
    {
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        if (string.IsNullOrWhiteSpace(programs)) return null;
        return Path.Combine(programs, ShortcutName);
    }

    private static bool WriteShortcut(string shortcutPath, string executable, out string error)
    {
        object? shell = null;
        object? shortcut = null;

        try
        {
            var programs = Path.GetDirectoryName(shortcutPath);
            if (string.IsNullOrWhiteSpace(programs))
                throw new InvalidOperationException("The Start Menu folder path is invalid.");

            Directory.CreateDirectory(programs);

            var shellType = Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!;
            shell = Activator.CreateInstance(shellType)
                ?? throw new InvalidOperationException("Windows Script Host could not be started.");
            shortcut = shellType.InvokeMember(
                "CreateShortcut",
                BindingFlags.InvokeMethod,
                binder: null,
                target: shell,
                args: new object?[] { shortcutPath })
                ?? throw new InvalidOperationException("Windows Script Host did not create the shortcut object.");

            SetShortcutProperty(shortcut, "TargetPath", executable);
            SetShortcutProperty(shortcut, "WorkingDirectory", Path.GetDirectoryName(executable) ?? string.Empty);
            SetShortcutProperty(shortcut, "IconLocation", $"{executable},0");
            SetShortcutProperty(shortcut, "Description", "Nitrous");
            shortcut.GetType().InvokeMember(
                "Save", BindingFlags.InvokeMethod, binder: null, target: shortcut, args: null);

            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            Logger.Warn("Shortcut: could not create the Start Menu shortcut.", ex);
            error = ex.Message;
            return false;
        }
        finally
        {
            ReleaseComObject(shortcut);
            ReleaseComObject(shell);
        }
    }

    private static void SetShortcutProperty(object shortcut, string property, string value) =>
        shortcut.GetType().InvokeMember(
            property, BindingFlags.SetProperty, binder: null, target: shortcut, args: new object?[] { value });

    private static void ReleaseComObject(object? value)
    {
        try
        {
            if (value != null && Marshal.IsComObject(value))
                Marshal.FinalReleaseComObject(value);
        }
        catch (Exception ex)
        {
            Logger.Warn("Shortcut: could not release a Windows Script Host object.", ex);
        }
    }
}
