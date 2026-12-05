using System;
using System.Diagnostics;
using Nitrous.Diagnostics;

namespace Nitrous.Helpers;

/// <summary>
/// The links the UI opens in the default browser. Kept in one place so the repository URL is not
/// written out at each call site.
/// </summary>
internal static class AppLinks
{
    /// <summary>The project's GitHub page, which is where issues and releases live.</summary>
    public const string Repository = "https://github.com/jeremyaliparo/nitrous";

    public static bool OpenRepository() => Open(Repository);

    public static bool Open(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Logger.Warn($"Links: could not open {url}.", ex);
            return false;
        }
    }
}
