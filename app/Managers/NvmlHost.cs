using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Nitrous.Diagnostics;

namespace Nitrous.Managers;

/// <summary>
/// Runs one-shot NVML clock-limit operations in a short-lived child of this executable.
///
/// Calling <c>nvmlInit_v2</c> commits ~20 MB of native memory that <c>nvmlShutdown</c> never
/// returns until process exit. Isolating NVML clock-limit queries and writes here keeps the
/// resident tray process free of <c>nvml.dll</c> unless live NVML telemetry is explicitly needed.
/// </summary>
internal static class NvmlHost
{
    public const string Argument = "--nvml-helper";

    private const string MaxClockOperation = "max-clock";
    private const string ApplyPrefix = "apply:";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    internal sealed record ApplyReply(bool Ok, int Status, int Target, int StockMax, string? Error);

    private sealed record Reply(bool Ok, int StockMax, int Status, int Target, string? Error);

    public static int? ReadMaxClockMhz()
    {
        var reply = Invoke(MaxClockOperation);
        return reply is { Ok: true, StockMax: > 0 } ? reply.StockMax : null;
    }

    public static ApplyReply? ApplyClockLimit(int? mhz, int coreOffset)
    {
        var targetArg = mhz is { } value && value > 0
            ? value.ToString(CultureInfo.InvariantCulture)
            : "reset";
        var reply = Invoke($"{ApplyPrefix}{targetArg}:{coreOffset.ToString(CultureInfo.InvariantCulture)}");
        return reply is null
            ? null
            : new ApplyReply(reply.Ok, reply.Status, reply.Target, reply.StockMax, reply.Error);
    }

    /// <summary>Child entry point: one NVML operation, one JSON line on stdout, then exit.</summary>
    public static int Run(string[] args)
    {
        var index = Array.FindIndex(args, arg => string.Equals(arg, Argument, StringComparison.OrdinalIgnoreCase));
        var operation = index >= 0 && index + 1 < args.Length ? args[index + 1] : string.Empty;

        try
        {
            if (string.Equals(operation, MaxClockOperation, StringComparison.OrdinalIgnoreCase))
            {
                var maxClock = GpuClockLimit.ReadMaxClockInProcess();
                var ok = maxClock is > 0;
                Emit(new Reply(ok, maxClock ?? 0, 0, 0, ok ? null : "Could not read GPU max clock."));
                return ok ? 0 : 1;
            }

            if (operation.StartsWith(ApplyPrefix, StringComparison.OrdinalIgnoreCase))
            {
                var parts = operation[ApplyPrefix.Length..].Split(':');
                int? mhz = parts.Length > 0 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedMhz) && parsedMhz > 0
                    ? parsedMhz
                    : null;
                var coreOffset = parts.Length > 1 && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedOffset)
                    ? parsedOffset
                    : 0;

                var result = GpuClockLimit.ApplyNvmlInProcess(mhz, coreOffset);
                Emit(new Reply(result.Ok, result.StockMax, result.Status, result.Target, result.Error));
                return result.Ok ? 0 : 1;
            }

            Emit(new Reply(false, 0, 0, 0, $"Unknown NVML operation '{operation}'."));
            return 2;
        }
        catch (Exception ex)
        {
            Emit(new Reply(false, 0, 0, 0, ex.Message));
            return 1;
        }
    }

    private static Reply? Invoke(string operation)
    {
        var host = HostCommand();
        if (host is null)
        {
            Logger.Warn("GPU clock limit: could not locate this executable for the NVML helper.");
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
                Logger.Warn($"GPU clock limit: the NVML helper did not finish '{operation}' within {Timeout.TotalSeconds:0} s.");
                return null;
            }

            var text = stdout.GetAwaiter().GetResult();
            var jsonStart = text.IndexOf('{');
            if (jsonStart < 0)
            {
                Logger.Warn($"GPU clock limit: the NVML helper returned nothing for '{operation}' " +
                            $"(exit {process.ExitCode}): {stderr.GetAwaiter().GetResult().Trim()}");
                return null;
            }

            return JsonSerializer.Deserialize<Reply>(text[jsonStart..].Trim(), Json);
        }
        catch (Exception ex)
        {
            Logger.Warn($"GPU clock limit: the NVML helper failed for '{operation}'.", ex);
            return null;
        }
        finally
        {
            process?.Dispose();
        }
    }

    private static (string Exe, string[] Prefix)? HostCommand()
    {
        var path = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;

        if (string.Equals(Path.GetFileNameWithoutExtension(path), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            var assembly = Path.Combine(AppContext.BaseDirectory, "Nitrous.dll");
            if (!File.Exists(assembly)) return null;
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
            // Parent reads stdout; a closed pipe is not worth failing the process over.
        }
    }
}
