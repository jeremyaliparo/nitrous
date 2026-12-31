using System;
using System.Diagnostics;
using System.IO;
using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public sealed class NvidiaToolsTests
{
    [Fact]
    public void EnumerateShortcuts_SkipsInaccessibleSubfolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "Nitrous-NvidiaTools-" + Guid.NewGuid().ToString("N"));
        var blocked = Path.Combine(root, "Programas");
        Directory.CreateDirectory(blocked);
        var visible = Path.Combine(root, "NVIDIA App.lnk");
        var hidden = Path.Combine(blocked, "Hidden.lnk");
        File.WriteAllText(visible, string.Empty);
        File.WriteAllText(hidden, string.Empty);

        try
        {
            RunIcacls(blocked, "/deny", "*S-1-1-0:(OI)(CI)(RX)");

            var results = NvidiaTools.EnumerateShortcuts(root);

            Assert.Contains(visible, results);
            Assert.DoesNotContain(hidden, results);
        }
        finally
        {
            try { RunIcacls(blocked, "/remove:d", "*S-1-1-0"); } catch { }
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static void RunIcacls(string folder, string verb, string sidAce)
    {
        var start = new ProcessStartInfo("icacls.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add(folder);
        start.ArgumentList.Add(verb);
        start.ArgumentList.Add(sidAce);

        using var process = Process.Start(start);
        Assert.NotNull(process);
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(10000), "icacls timed out.");
        Assert.Equal(0, process.ExitCode);
    }
}
