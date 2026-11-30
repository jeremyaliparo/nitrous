using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text;
using Nitrous.Diagnostics;

namespace Nitrous.Managers;

public static class StartupManager
{
    private const string TaskName = "Nitrous";

    public readonly record struct StartupTaskReadResult(
        bool Succeeded,
        bool IsRegistered,
        string? ExecutablePath);

    public static bool CheckStartupTask()
    {
        var result = RunSchtasks($"/query /tn \"{TaskName}\"");
        return result.ExitCode == 0;
    }

    public static StartupTaskReadResult ReadStartupTask()
    {
        var result = RunSchtasks($"/query /tn \"{TaskName}\" /xml");
        if (result.ExitCode != 0)
        {
            if (IsMissingTaskMessage(result.Output))
                return new StartupTaskReadResult(true, false, null);

            Logger.Warn($"[startup-task] Task query failed (exit {result.ExitCode}): {result.Output.Trim()}");
            return new StartupTaskReadResult(false, false, null);
        }

        var command = ReadTaskCommand(result.Output);
        if (string.IsNullOrWhiteSpace(command))
        {
            Logger.Warn("[startup-task] Task XML did not contain a readable Command element.");
            return new StartupTaskReadResult(false, false, null);
        }

        return new StartupTaskReadResult(true, true, command);
    }

    public static Dictionary<string, object?> GetDiagnosticsSnapshot()
    {
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var query = RunSchtasks($"/query /tn \"{TaskName}\" /v /fo LIST");
            result["taskExists"] = query.ExitCode == 0;
            result["exitCode"] = query.ExitCode;
            result["query"] = query.Output.Trim();
        }
        catch (Exception ex)
        {
            Logger.Warn("Startup: diagnostics query failed.", ex);
            result["error"] = ex.Message;
        }

        return result;
    }

    public static bool ToggleStartupTask(bool enable, string exePath)
    {
        try
        {
            if (enable)
            {
                if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                {
                    Logger.Warn($"[startup-task] Executable not found at '{exePath}'.");
                    return false;
                }

                // Replace the registered action from scratch so a moved executable cannot leave
                // the old path behind. A missing task is normal on first enable.
                var delete = RunSchtasks($"/delete /tn \"{TaskName}\" /f");
                if (delete.ExitCode != 0)
                {
                    var afterDelete = ReadStartupTask();
                    if (!afterDelete.Succeeded || afterDelete.IsRegistered)
                    {
                        Logger.Warn($"[startup-task] Could not remove the old task before replacement " +
                                    $"(exit {delete.ExitCode}): {delete.Output.Trim()}");
                        return false;
                    }
                }

                var escapedPath = SecurityElement.Escape(exePath);
                var xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <Delay>PT5S</Delay>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <RestartOnFailure>
      <Interval>PT1M</Interval>
      <Count>3</Count>
    </RestartOnFailure>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>{escapedPath}</Command>
    </Exec>
  </Actions>
</Task>";

                var tempFile = Path.Combine(Path.GetTempPath(), $"nitrous-task-{Guid.NewGuid():N}.xml");
                try
                {
                    // The task XML declaration says UTF-16; schtasks rejects a mismatched file.
                    File.WriteAllText(tempFile, xml, Encoding.Unicode);
                    var result = RunSchtasks($"/create /tn \"{TaskName}\" /xml \"{tempFile}\" /f");
                    if (result.ExitCode != 0)
                        Logger.Warn($"[startup-task] Task creation failed (exit {result.ExitCode}): {result.Output.Trim()}");
                    else
                        Logger.Info($"[startup-task] Enabled task for '{exePath}' after deleting any previous registration.");
                    return result.ExitCode == 0;
                }
                finally
                {
                    try { File.Delete(tempFile); } catch { }
                }
            }
            else
            {
                var result = RunSchtasks($"/delete /tn \"{TaskName}\" /f");
                if (result.ExitCode == 0)
                {
                    Logger.Info("[startup-task] Disabled and removed the registered task.");
                    return true;
                }

                // Deleting a task that does not exist is not a failure.
                var afterDelete = ReadStartupTask();
                if (afterDelete.Succeeded && !afterDelete.IsRegistered)
                {
                    Logger.Info("[startup-task] Disabled; no registered task remained.");
                    return true;
                }

                Logger.Warn($"[startup-task] Task deletion failed (exit {result.ExitCode}): {result.Output.Trim()}");
                return false;
            }
        }
        catch (Exception ex)
        {
            Logger.Error("[startup-task] Failed to update the startup task.", ex);
            return false;
        }
    }

    private static string? ReadTaskCommand(string output)
    {
        const string openTag = "<Command>";
        const string closeTag = "</Command>";
        var start = output.IndexOf(openTag, StringComparison.OrdinalIgnoreCase);
        if (start < 0) return null;
        start += openTag.Length;
        var end = output.IndexOf(closeTag, start, StringComparison.OrdinalIgnoreCase);
        if (end < start) return null;

        var command = output[start..end].Trim();
        command = command.Replace("&quot;", "\"", StringComparison.Ordinal)
                         .Replace("&apos;", "'", StringComparison.Ordinal)
                         .Replace("&lt;", "<", StringComparison.Ordinal)
                         .Replace("&gt;", ">", StringComparison.Ordinal)
                         .Replace("&amp;", "&", StringComparison.Ordinal)
                         .Trim();
        return command.Trim('"');
    }

    private static bool IsMissingTaskMessage(string output) =>
        output.Contains("cannot find the file specified", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("cannot find the task specified", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("task does not exist", StringComparison.OrdinalIgnoreCase);

    private static (int ExitCode, string Output) RunSchtasks(string arguments)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo("schtasks.exe", arguments)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };

            process.Start();

            // Read both pipes concurrently; reading one to completion while the other fills
            // its buffer can deadlock.
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit(15_000))
            {
                try { process.Kill(); } catch { }
                return (-1, "schtasks timed out");
            }

            var output = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();
            return (process.ExitCode, output);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Startup: could not run schtasks {arguments}.", ex);
            return (-1, ex.Message);
        }
    }
}
