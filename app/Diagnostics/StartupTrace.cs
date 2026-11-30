using System;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Threading;

namespace Nitrous.Diagnostics;

/// <summary>Opt-in timestamps for measuring the Nitro-key-to-dashboard path.</summary>
internal static class StartupTrace
{
    private static bool _enabled;
    private static long _startTicks;
    private static long _lastTicks;
    private static long _dashboardMainTicks;

    public static bool Enabled => _enabled;

    public static void Initialize(string[] args, bool isDashboard)
    {
        _enabled = string.Equals(
            Environment.GetEnvironmentVariable("NITROUS_TRACE"), "1", StringComparison.Ordinal);
        if (!_enabled) return;

        if (isDashboard)
            _dashboardMainTicks = Stopwatch.GetTimestamp();

        foreach (var argument in args)
        {
            const string prefix = "--t0=";
            if (!argument.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (long.TryParse(argument.AsSpan(prefix.Length), NumberStyles.None,
                    CultureInfo.InvariantCulture, out var suppliedStart))
            {
                _startTicks = suppliedStart;
                break;
            }
        }

        if (_startTicks == 0 && isDashboard)
            _startTicks = _dashboardMainTicks;

        _lastTicks = _startTicks;
    }

    /// <summary>Begins a new correlated trace at physical Nitro-key detection.</summary>
    public static long KeyDetected()
    {
        if (!_enabled) return 0;

        var start = Stopwatch.GetTimestamp();
        Volatile.Write(ref _startTicks, start);
        Interlocked.Exchange(ref _lastTicks, start);
        Write("key detected", start, start);
        return start;
    }

    public static void Mark(string stage)
    {
        if (!_enabled) return;
        var startTicks = Volatile.Read(ref _startTicks);
        if (startTicks <= 0) return;
        Write(stage, startTicks, Stopwatch.GetTimestamp());
    }

    public static void MarkDashboardMain()
    {
        if (!_enabled) return;
        var startTicks = Volatile.Read(ref _startTicks);
        var mainTicks = Volatile.Read(ref _dashboardMainTicks);
        if (startTicks <= 0 || mainTicks <= 0) return;
        Write("dashboard Main", startTicks, mainTicks);
    }

    public static void Mark(string stage, long startTicks)
    {
        if (!_enabled || startTicks <= 0) return;
        Write(stage, startTicks, Stopwatch.GetTimestamp());
    }

    /// <summary>Captures the assemblies already loaded before WPF's first rendered frame.</summary>
    public static void LogAssembliesBeforeFirstRender()
    {
        if (!_enabled) return;

        Mark("assemblies before first render");
        var assemblies = AppDomain.CurrentDomain.GetAssemblies();
        var names = new StringBuilder();
        foreach (Assembly assembly in assemblies)
        {
            if (names.Length > 0) names.Append(',');
            names.Append(assembly.GetName().Name);
        }

        Logger.Info($"[startup] loaded assemblies before first render count={assemblies.Length} names={names}");
    }

    private static void Write(string stage, long startTicks, long currentTicks)
    {
        var previousTicks = Interlocked.Exchange(ref _lastTicks, currentTicks);
        var elapsedMilliseconds = ToMilliseconds(currentTicks - startTicks);
        var phaseMilliseconds = previousTicks <= 0
            ? elapsedMilliseconds
            : ToMilliseconds(currentTicks - previousTicks);

        Logger.Info($"[startup] {stage} t0_ticks={startTicks} ticks={currentTicks} " +
                    $"elapsed_ms={elapsedMilliseconds.ToString("0.000", CultureInfo.InvariantCulture)} " +
                    $"phase_ms={phaseMilliseconds.ToString("0.000", CultureInfo.InvariantCulture)}");
    }

    private static double ToMilliseconds(long ticks) =>
        ticks * 1000.0 / Stopwatch.Frequency;
}
