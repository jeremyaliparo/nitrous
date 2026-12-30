using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Windows;
using Nitrous.Enums;
using Nitrous.Managers;

using Point = System.Windows.Point;

namespace Nitrous.Helpers;

public sealed record FanCurvePreset(
    string Id,
    string Name,
    IReadOnlyList<Point> CpuPoints,
    IReadOnlyList<Point> GpuPoints,
    bool IsBuiltIn);

public static class FanCurveHelper
{
    public const int MinPoints = 2;
    public const int MaxPoints = 8;
    public const int MinTemp = 30;
    public const int MaxTemp = 100;
    public const int HotZoneCheckTemp = 95;
    public const int HotZoneMinRecommendedSpeed = 60;
    public const string MonotonicSettingKey = "FanCurveMonotonic";
    public const string SnapToGridSettingKey = "FanCurveSnapToGrid";
    public const string ShowGhostSettingKey = "FanCurveShowGhost";
    public const string CustomPresetsSettingKey = "FanCurveCustomPresets";

    private sealed class StoredPresetDto
    {
        public string Name { get; set; } = "";
        public int[][] Cpu { get; set; } = Array.Empty<int[]>();
        public int[][] Gpu { get; set; } = Array.Empty<int[]>();
    }

    private sealed class ExportPayloadDto
    {
        public int NitrousCurve { get; set; } = 1;
        public int[][] Cpu { get; set; } = Array.Empty<int[]>();
        public int[][] Gpu { get; set; } = Array.Empty<int[]>();
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public static List<Point> GetDefaultCpuCurve(PowerProfile profile)
    {
        return profile switch
        {
            PowerProfile.Eco or PowerProfile.Quiet => new List<Point> { new(30, 20), new(50, 30), new(70, 45), new(85, 60), new(100, 70) },
            PowerProfile.Performance => new List<Point> { new(30, 40), new(45, 50), new(60, 70), new(80, 90), new(100, 100) },
            PowerProfile.Turbo => new List<Point> { new(30, 50), new(45, 65), new(60, 80), new(75, 100), new(100, 100) },
            _ => new List<Point> { new(30, 20), new(45, 35), new(60, 50), new(75, 70), new(100, 100) } // Balanced
        };
    }

    public static List<Point> GetDefaultGpuCurve(PowerProfile profile)
    {
        return profile switch
        {
            PowerProfile.Eco or PowerProfile.Quiet => new List<Point> { new(30, 20), new(50, 35), new(70, 50), new(85, 65), new(100, 75) },
            PowerProfile.Performance => new List<Point> { new(30, 40), new(45, 55), new(60, 75), new(80, 95), new(100, 100) },
            PowerProfile.Turbo => new List<Point> { new(30, 50), new(45, 70), new(60, 85), new(75, 100), new(100, 100) },
            _ => new List<Point> { new(30, 20), new(45, 40), new(60, 55), new(75, 75), new(100, 100) } // Balanced
        };
    }

    public static IReadOnlyList<FanCurvePreset> GetBuiltInPresets() =>
    [
        new FanCurvePreset(
            "builtin:silent",
            "Silent",
            [new(30, 1), new(50, 15), new(65, 30), new(80, 50), new(95, 75), new(100, 85)],
            [new(30, 1), new(50, 15), new(65, 35), new(80, 55), new(95, 80), new(100, 90)],
            true),
        new FanCurvePreset(
            "builtin:balanced",
            "Balanced",
            [new(30, 20), new(45, 35), new(60, 50), new(75, 70), new(100, 100)],
            [new(30, 20), new(45, 40), new(60, 55), new(75, 75), new(100, 100)],
            true),
        new FanCurvePreset(
            "builtin:cool",
            "Cool",
            [new(30, 35), new(45, 50), new(60, 70), new(75, 90), new(90, 100), new(100, 100)],
            [new(30, 35), new(45, 55), new(60, 75), new(75, 95), new(90, 100), new(100, 100)],
            true),
        new FanCurvePreset(
            "builtin:aggressive",
            "Aggressive",
            [new(30, 50), new(45, 65), new(60, 85), new(75, 100), new(100, 100)],
            [new(30, 50), new(45, 70), new(60, 85), new(75, 100), new(100, 100)],
            true),
        new FanCurvePreset(
            "builtin:flat50",
            "Flat 50%",
            [new(30, 50), new(100, 50)],
            [new(30, 50), new(100, 50)],
            true),
    ];

    public static int InterpolateSpeed(List<Point> curve, int currentTemp)
    {
        if (curve == null || curve.Count == 0) return FanSafety.Clamp(50);

        var sorted = curve.OrderBy(p => p.X).ToList();
        if (currentTemp <= sorted[0].X) return FanSafety.Clamp((int)sorted[0].Y);
        if (currentTemp >= sorted[^1].X) return FanSafety.Clamp((int)sorted[^1].Y);

        for (int i = 0; i < sorted.Count - 1; i++)
        {
            if (currentTemp >= sorted[i].X && currentTemp <= sorted[i + 1].X)
            {
                double span = sorted[i + 1].X - sorted[i].X;
                if (span == 0) return FanSafety.Clamp((int)sorted[i].Y);

                double t = (currentTemp - sorted[i].X) / span;
                return FanSafety.Clamp((int)Math.Round(sorted[i].Y + t * (sorted[i + 1].Y - sorted[i].Y)));
            }
        }
        return FanSafety.Clamp((int)sorted[^1].Y);
    }

    public static void SaveCurveToRegistry(string keyName, List<Point> points)
    {
        // Convert points to a semicolon-separated string: "X,Y;X,Y;X,Y"
        var sorted = points.OrderBy(p => p.X).ToList();
        string data = string.Join(";", sorted.Select(p => $"{Math.Clamp((int)Math.Round(p.X), MinTemp, MaxTemp)},{FanSafety.Clamp((int)Math.Round(p.Y))}"));
        SettingsManager.Save(keyName, data);
    }

    public static List<Point> LoadCurveFromRegistry(string keyName, List<Point> defaultCurve)
    {
        string data = SettingsManager.Get(keyName, "");
        if (string.IsNullOrEmpty(data)) return new List<Point>(defaultCurve);

        try
        {
            var pts = ParseLegacyPoints(data);
            return pts.Count >= MinPoints ? pts : new List<Point>(defaultCurve);
        }
        catch
        {
            return new List<Point>(defaultCurve);
        }
    }

    public static List<FanCurvePreset> LoadCustomPresets()
    {
        var raw = SettingsManager.Get(CustomPresetsSettingKey, "");
        if (string.IsNullOrWhiteSpace(raw)) return new List<FanCurvePreset>();

        try
        {
            var dtos = JsonSerializer.Deserialize<List<StoredPresetDto>>(raw, JsonOptions);
            if (dtos == null || dtos.Count == 0) return new List<FanCurvePreset>();

            var result = new List<FanCurvePreset>();
            foreach (var dto in dtos)
            {
                var name = (dto.Name ?? "").Trim();
                if (name.Length == 0) continue;

                var cpu = SanitizePoints(dto.Cpu);
                var gpu = SanitizePoints(dto.Gpu);
                if (cpu.Count < MinPoints || gpu.Count < MinPoints) continue;

                result.Add(new FanCurvePreset($"custom:{name}", name, cpu, gpu, false));
            }

            return result;
        }
        catch
        {
            return new List<FanCurvePreset>();
        }
    }

    public static bool SaveCustomPreset(string name, IReadOnlyList<Point> cpu, IReadOnlyList<Point> gpu)
    {
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0) return false;

        var cleanCpu = SanitizePoints(cpu);
        var cleanGpu = SanitizePoints(gpu);
        if (cleanCpu.Count < MinPoints || cleanGpu.Count < MinPoints) return false;

        var presets = LoadCustomPresets()
            .Where(p => !string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase))
            .Select(p => new StoredPresetDto
            {
                Name = p.Name,
                Cpu = ToIntPairs(p.CpuPoints),
                Gpu = ToIntPairs(p.GpuPoints)
            })
            .ToList();

        presets.Add(new StoredPresetDto
        {
            Name = trimmed,
            Cpu = ToIntPairs(cleanCpu),
            Gpu = ToIntPairs(cleanGpu)
        });

        SettingsManager.Save(CustomPresetsSettingKey, JsonSerializer.Serialize(presets, JsonOptions));
        return true;
    }

    public static bool DeleteCustomPreset(string name)
    {
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0) return false;

        var existing = LoadCustomPresets();
        var filtered = existing
            .Where(p => !string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (filtered.Count == existing.Count) return false;

        var dtos = filtered.Select(p => new StoredPresetDto
        {
            Name = p.Name,
            Cpu = ToIntPairs(p.CpuPoints),
            Gpu = ToIntPairs(p.GpuPoints)
        }).ToList();

        SettingsManager.Save(CustomPresetsSettingKey, JsonSerializer.Serialize(dtos, JsonOptions));
        return true;
    }

    public static List<Point> ApplyPointEdit(
        IReadOnlyList<Point> points,
        int index,
        double newTemp,
        double newSpeed,
        bool snapToGrid,
        bool enforceMonotonic)
    {
        var list = points.OrderBy(p => p.X).ToList();
        if (list.Count == 0 || index < 0 || index >= list.Count)
            return list;

        newSpeed = Math.Clamp(newSpeed, FanSafety.MinPercent, 100.0);
        newTemp = Math.Clamp(newTemp, MinTemp, MaxTemp);

        if (snapToGrid)
        {
            newTemp = Math.Round(newTemp / 5.0) * 5.0;
            newSpeed = Math.Max(FanSafety.MinPercent, Math.Round(newSpeed / 5.0) * 5.0);
        }
        else
        {
            newTemp = Math.Round(newTemp);
            newSpeed = Math.Round(newSpeed);
        }

        double minGap = snapToGrid ? 5.0 : 2.0;
        double prevTemp = index > 0 ? list[index - 1].X + minGap : MinTemp;
        double nextTemp = index < list.Count - 1 ? list[index + 1].X - minGap : MaxTemp;

        if (prevTemp <= nextTemp)
            newTemp = Math.Clamp(newTemp, prevTemp, nextTemp);
        else
            newTemp = list[index].X;

        newSpeed = FanSafety.Clamp((int)Math.Round(newSpeed));
        list[index] = new Point(Math.Clamp(newTemp, MinTemp, MaxTemp), newSpeed);

        if (enforceMonotonic)
        {
            for (int j = index + 1; j < list.Count; j++)
            {
                if (list[j].Y < newSpeed)
                    list[j] = new Point(list[j].X, newSpeed);
            }

            for (int j = index - 1; j >= 0; j--)
            {
                if (list[j].Y > newSpeed)
                    list[j] = new Point(list[j].X, newSpeed);
            }
        }

        return list;
    }

    public static List<Point> NormalizeMonotonic(IReadOnlyList<Point> points)
    {
        var list = points.OrderBy(p => p.X).ToList();
        double maxSoFar = FanSafety.MinPercent;
        for (int i = 0; i < list.Count; i++)
        {
            double speed = Math.Max(maxSoFar, FanSafety.Clamp((int)Math.Round(list[i].Y)));
            maxSoFar = speed;
            list[i] = new Point(Math.Clamp(Math.Round(list[i].X), MinTemp, MaxTemp), speed);
        }

        return list;
    }

    public static bool TryInsertPoint(
        IReadOnlyList<Point> points,
        double temp,
        double speed,
        bool snapToGrid,
        bool enforceMonotonic,
        out List<Point> updated,
        out int insertedIndex)
    {
        var list = points.OrderBy(p => p.X).ToList();
        updated = list;
        insertedIndex = -1;

        if (list.Count >= MaxPoints)
            return false;

        double targetTemp = Math.Clamp(temp, MinTemp, MaxTemp);
        double targetSpeed = Math.Clamp(speed, FanSafety.MinPercent, 100.0);

        if (snapToGrid)
        {
            targetTemp = Math.Clamp(Math.Round(targetTemp / 5.0) * 5.0, MinTemp, MaxTemp);
            targetSpeed = Math.Max(FanSafety.MinPercent, Math.Round(targetSpeed / 5.0) * 5.0);
        }
        else
        {
            targetTemp = Math.Round(targetTemp);
            targetSpeed = Math.Round(targetSpeed);
        }

        double minGap = snapToGrid ? 5.0 : 2.0;

        // If the snapped temperature collides with a neighbor, fall back to integer degrees so
        // users can still insert inside tight spans.
        if (list.Any(p => Math.Abs(p.X - targetTemp) < minGap))
        {
            if (snapToGrid)
            {
                double rawTemp = Math.Clamp(Math.Round(temp), MinTemp, MaxTemp);
                if (!list.Any(p => Math.Abs(p.X - rawTemp) < 2.0))
                {
                    targetTemp = rawTemp;
                    minGap = 2.0;
                }
                else
                {
                    return false;
                }
            }
            else
            {
                return false;
            }
        }

        targetSpeed = FanSafety.Clamp((int)Math.Round(targetSpeed));

        int insertAt = list.FindIndex(p => p.X > targetTemp);
        if (insertAt < 0) insertAt = list.Count;

        list.Insert(insertAt, new Point(targetTemp, targetSpeed));

        if (enforceMonotonic)
        {
            for (int j = insertAt + 1; j < list.Count; j++)
            {
                if (list[j].Y < targetSpeed)
                    list[j] = new Point(list[j].X, targetSpeed);
            }

            for (int j = insertAt - 1; j >= 0; j--)
            {
                if (list[j].Y > targetSpeed)
                    list[j] = new Point(list[j].X, targetSpeed);
            }
        }

        updated = list;
        insertedIndex = insertAt;
        return true;
    }

    public static bool TryRemovePoint(IReadOnlyList<Point> points, int index, out List<Point> updated)
    {
        var list = points.OrderBy(p => p.X).ToList();
        updated = list;

        if (list.Count <= MinPoints || index < 0 || index >= list.Count)
            return false;

        list.RemoveAt(index);
        updated = list;
        return true;
    }

    public static bool HasHotZoneWarning(IReadOnlyList<Point> points)
    {
        if (points == null || points.Count == 0) return false;
        var list = points.OrderBy(p => p.X).ToList();
        return InterpolateSpeed(list, HotZoneCheckTemp) < HotZoneMinRecommendedSpeed ||
               InterpolateSpeed(list, MaxTemp) < HotZoneMinRecommendedSpeed;
    }

    public static bool CurvesEqual(IReadOnlyList<Point> a, IReadOnlyList<Point> b)
    {
        if (a.Count != b.Count) return false;
        var sa = a.OrderBy(p => p.X).ToList();
        var sb = b.OrderBy(p => p.X).ToList();
        for (int i = 0; i < sa.Count; i++)
        {
            if ((int)Math.Round(sa[i].X) != (int)Math.Round(sb[i].X) ||
                FanSafety.Clamp((int)Math.Round(sa[i].Y)) != FanSafety.Clamp((int)Math.Round(sb[i].Y)))
                return false;
        }
        return true;
    }

    public static string ExportCurveText(IReadOnlyList<Point> cpu, IReadOnlyList<Point> gpu)
    {
        var payload = new ExportPayloadDto
        {
            NitrousCurve = 1,
            Cpu = ToIntPairs(SanitizePoints(cpu)),
            Gpu = ToIntPairs(SanitizePoints(gpu))
        };
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    public static bool TryImportCurveText(string? text, out List<Point> cpu, out List<Point> gpu)
    {
        cpu = new List<Point>();
        gpu = new List<Point>();

        if (string.IsNullOrWhiteSpace(text))
            return false;

        var trimmed = text.Trim();
        if (trimmed.StartsWith('{'))
        {
            try
            {
                var payload = JsonSerializer.Deserialize<ExportPayloadDto>(trimmed, JsonOptions);
                if (payload == null) return false;

                var parsedCpu = SanitizePoints(payload.Cpu);
                var parsedGpu = SanitizePoints(payload.Gpu);
                if (parsedCpu.Count < MinPoints && parsedGpu.Count < MinPoints) return false;

                if (parsedCpu.Count < MinPoints) parsedCpu = new List<Point>(parsedGpu);
                if (parsedGpu.Count < MinPoints) parsedGpu = new List<Point>(parsedCpu);

                cpu = parsedCpu;
                gpu = parsedGpu;
                return true;
            }
            catch
            {
                return false;
            }
        }

        // Legacy semicolon format: "30,20;45,35;..." applied to both CPU and GPU.
        var legacy = SanitizePoints(ParseLegacyPoints(trimmed));
        if (legacy.Count < MinPoints) return false;

        cpu = legacy;
        gpu = new List<Point>(legacy);
        return true;
    }

    private static List<Point> ParseLegacyPoints(string data)
    {
        var pts = new List<Point>();
        foreach (var pair in data.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = pair.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length == 2 &&
                double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y))
            {
                pts.Add(new Point(Math.Clamp(Math.Round(x), MinTemp, MaxTemp), FanSafety.Clamp((int)Math.Round(y))));
            }
        }
        return pts;
    }

    private static int[][] ToIntPairs(IReadOnlyList<Point> points) =>
        points.OrderBy(p => p.X)
              .Select(p => new[]
              {
                  Math.Clamp((int)Math.Round(p.X), MinTemp, MaxTemp),
                  FanSafety.Clamp((int)Math.Round(p.Y))
              })
              .ToArray();

    private static List<Point> SanitizePoints(int[][]? pairs)
    {
        if (pairs == null || pairs.Length == 0) return new List<Point>();

        var raw = new List<Point>(pairs.Length);
        foreach (var pair in pairs)
        {
            if (pair == null || pair.Length != 2) continue;
            raw.Add(new Point(pair[0], pair[1]));
        }

        return SanitizePoints(raw);
    }

    private static List<Point> SanitizePoints(IReadOnlyList<Point> points)
    {
        if (points == null || points.Count == 0) return new List<Point>();

        var sorted = points
            .Select(p => new Point(
                Math.Clamp(Math.Round(p.X), MinTemp, MaxTemp),
                FanSafety.Clamp((int)Math.Round(p.Y))))
            .OrderBy(p => p.X)
            .ToList();

        var result = new List<Point>(Math.Min(MaxPoints, sorted.Count));
        foreach (var pt in sorted)
        {
            if (result.Count > 0 && Math.Abs(pt.X - result[^1].X) < 1.0)
            {
                // Keep the higher speed on duplicate temperature points.
                if (pt.Y > result[^1].Y)
                    result[^1] = new Point(result[^1].X, pt.Y);
                continue;
            }

            result.Add(pt);
            if (result.Count >= MaxPoints)
                break;
        }

        return result;
    }
}
