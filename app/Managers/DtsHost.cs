using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Nitrous.Diagnostics;

namespace Nitrous.Managers;

/// <summary>
/// Runs Acer TrueHarmony in a short-lived child of this executable.
///
/// Each DTS controller instantiation commits about 22 MB of native memory that DTS never returns;
/// measured on the AN16S-61 with a persistent STA thread, alternating presets grew a process by
/// ~24 MB per change and a full GC recovered 4 MB. The preset also cannot be cached across calls:
/// the controller's endpoint objects are detached once their enumerator is released.
///
/// The dashboard could afford a few of those, but the tray runs for days and switches a preset for
/// every app rule, so it must never load the controller. The child applies one operation and exits,
/// which returns the memory to the OS.
/// </summary>
internal static class DtsHost
{
    public const string Argument = "--probe-dts";

    private const string ReadOperation = "read";
    private const string DiagnosticsOperation = "diag";
    private const string SetPrefix = "set:";

    /// <summary>The child gets 5 s for the COM call itself, plus room for the host to start.</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private sealed record Reply(bool Ok, DtsTrueHarmony.State? State, string? Message, object? Diagnostics);

    public static DtsTrueHarmony.State? Read()
    {
        var reply = Invoke(ReadOperation);
        if (reply is null) return null;

        if (!reply.Ok && !string.IsNullOrWhiteSpace(reply.Message))
            Logger.Info($"TrueHarmony: {reply.Message}");

        return reply.State;
    }

    public static (DtsTrueHarmony.State? Applied, string Message) Set(string baseName)
    {
        var reply = Invoke(SetPrefix + baseName);
        if (reply is null) return (null, "The DTS helper did not answer.");

        return (reply.Ok ? reply.State : null, reply.Message ?? "");
    }

    public static Dictionary<string, object?>? Diagnostics()
    {
        var reply = Invoke(DiagnosticsOperation);
        if (reply?.Diagnostics is not JsonElement snapshot || snapshot.ValueKind != JsonValueKind.Object)
            return null;

        return snapshot.Deserialize<Dictionary<string, object?>>(Json);
    }

    /// <summary>The child entry point: one operation, one JSON line on stdout, then exit.</summary>
    public static int Run(string[] args)
    {
        var index = Array.FindIndex(args, arg => string.Equals(arg, Argument, StringComparison.OrdinalIgnoreCase));
        var operation = index >= 0 && index + 1 < args.Length ? args[index + 1] : "";

        try
        {
            if (operation.StartsWith(SetPrefix, StringComparison.OrdinalIgnoreCase))
            {
                var (state, message) = DtsTrueHarmony.SetInProcess(operation[SetPrefix.Length..]);
                Emit(new Reply(state is not null, state, message, null));
                return state is not null ? 0 : 1;
            }

            if (string.Equals(operation, ReadOperation, StringComparison.OrdinalIgnoreCase))
            {
                var state = DtsTrueHarmony.ReadInProcess();
                Emit(new Reply(state is not null, state, null, null));
                return state is not null ? 0 : 1;
            }

            if (string.Equals(operation, DiagnosticsOperation, StringComparison.OrdinalIgnoreCase))
            {
                Emit(new Reply(true, null, null, DtsTrueHarmony.GetDiagnosticsSnapshotInProcess()));
                return 0;
            }

            Emit(new Reply(false, null, $"Unknown DTS operation '{operation}'.", null));
            return 2;
        }
        catch (Exception ex)
        {
            Emit(new Reply(false, null, ex.Message, null));
            return 1;
        }
    }

    private static Reply? Invoke(string operation)
    {
        var host = HostCommand();
        if (host is null)
        {
            Logger.Warn("TrueHarmony: could not locate this executable for the DTS helper.");
            return null;
        }

        var start = new ProcessStartInfo(host.Value.Exe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        foreach (var prefix in host.Value.Prefix) start.ArgumentList.Add(prefix);
        start.ArgumentList.Add(Argument);
        start.ArgumentList.Add(operation);

        Process? process = null;
        try
        {
            process = Process.Start(start);
            if (process is null) return null;

            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit((int)Timeout.TotalMilliseconds))
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception) { }
                Logger.Warn($"TrueHarmony: the DTS helper did not finish '{operation}' within {Timeout.TotalSeconds:0} s.");
                return null;
            }

            var text = stdout.GetAwaiter().GetResult();

            // The child answers with one JSON object; anything else is a startup failure.
            var start2 = text.IndexOf('{');
            if (start2 < 0)
            {
                Logger.Warn($"TrueHarmony: the DTS helper returned nothing for '{operation}' " +
                            $"(exit {process.ExitCode}): {stderr.GetAwaiter().GetResult().Trim()}");
                return null;
            }

            return JsonSerializer.Deserialize<Reply>(text[start2..].Trim(), Json);
        }
        catch (Exception ex)
        {
            Logger.Warn($"TrueHarmony: the DTS helper failed for '{operation}'.", ex);
            return null;
        }
        finally
        {
            process?.Dispose();
        }
    }

    /// <summary>The exe to re-launch, plus any argument that precedes ours when a host runs the app.</summary>
    private static (string Exe, string[] Prefix)? HostCommand()
    {
        var path = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;

        // `dotnet Nitrous.dll` - the runtime host is the process, so name the assembly instead.
        if (string.Equals(Path.GetFileNameWithoutExtension(path), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            var assembly = Assembly.GetEntryAssembly()?.Location;
            if (string.IsNullOrWhiteSpace(assembly) || !File.Exists(assembly)) return null;
            return (path, [assembly]);
        }

        return (path, []);
    }

    private static void Emit(Reply reply)
    {
        try
        {
            Console.Out.Write(JsonSerializer.Serialize(reply, Json));
            Console.Out.Flush();
        }
        catch (Exception)
        {
            // The parent reads stdout; a closed pipe is not worth failing the process over.
        }
    }
}
