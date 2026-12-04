using System;
using System.Diagnostics;
using Nitrous.Diagnostics;

namespace Nitrous.Managers;

/// <summary>
/// Which dashboard the tray opens and the app runs: the compact card or the desktop window. It is
/// one machine-wide choice, so both windows read and write the same key; each window sets it from
/// its own Theme page and hands over to the other process.
/// </summary>
internal static class DashboardModes
{
    public const string Key = "DashboardMode";

    public static bool IsDesktop
    {
        get
        {
            var saved = SettingsManager.Get(Key, "");
            if (!string.IsNullOrWhiteSpace(saved))
                return string.Equals(saved, "Desktop", StringComparison.OrdinalIgnoreCase);

            // No choice yet: an install that has already used the desktop window keeps opening it,
            // so removing the tray's own desktop entry does not change what that click does.
            return SettingsManager.Get("DesktopWidth", 0) > 0;
        }
    }

    public static void Set(bool desktop) => SettingsManager.Save(Key, desktop ? "Desktop" : "Compact");

    /// <summary>
    /// Starts the chosen dashboard. The two modes are separate processes with their own mutex, so
    /// the caller can close itself straight afterwards; the tray is untouched either way.
    /// </summary>
    public static void Open(bool desktop)
    {
        try
        {
            var executable = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(executable)) return;

            Process.Start(new ProcessStartInfo(executable, desktop ? "--ui --desktop" : "--ui")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Logger.Warn("Dashboard: could not open the chosen mode.", ex);
        }
    }
}
