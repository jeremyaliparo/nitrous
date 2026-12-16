using System;
using System.Collections.Generic;

namespace Nitrous.Localization;

internal static class XamlKeys
{
    private static readonly Dictionary<string, string> Map = new(StringComparer.Ordinal);

    public static bool TryGet(string id, out string source) => Map.TryGetValue(id, out source!);
}
