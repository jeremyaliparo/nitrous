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

    public const string Issues = Repository + "/issues";
    public const string Releases = Repository + "/releases";
    public const string Changelog = Repository + "/blob/master/CHANGELOG.md";
    public const string License = Repository + "/blob/master/LICENSE";
    public const string ThirdPartyNotices = Repository + "/blob/master/THIRD-PARTY-NOTICES.md";

    /// <summary>The community server linked from the site and the README.</summary>
    public const string Discord = "https://discord.gg/PGWzb3mHbG";

    public static bool OpenRepository() => Open(Repository);

    public static bool Open(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;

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
