namespace Nitrous.Enums;

/// <summary>Refresh behavior retained for settings migration; new profiles use fixed rates or leave current unchanged.</summary>
public enum RefreshMode
{
    /// <summary>Legacy mode that is converted to Fixed during settings migration.</summary>
    Auto = 0,

    /// <summary>The chosen rate, on AC and on battery.</summary>
    Fixed = 1
}
