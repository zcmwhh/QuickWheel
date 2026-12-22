namespace QuickWheel.Core;

/// <summary>
/// How the wheel is positioned and how mouse direction is interpreted.
/// </summary>
public static class WheelModes
{
    /// <summary>
    /// Default: the wheel stays at the primary screen center, the cursor is hidden while the
    /// wheel is open, and the direction is the recent relative mouse movement vector.
    /// </summary>
    public const string ScreenCenter = "ScreenCenter";

    /// <summary>
    /// Legacy behavior: the wheel opens at the trigger-time cursor position and the pointer
    /// angle relative to that center selects the sector (cursor stays visible and moves).
    /// </summary>
    public const string CursorFollow = "CursorFollow";

    public const string Default = ScreenCenter;

    public static IReadOnlyList<string> All { get; } = [ScreenCenter, CursorFollow];

    public static bool IsSupported(string? mode)
        => !string.IsNullOrWhiteSpace(mode) &&
           All.Any(m => string.Equals(m, mode, StringComparison.OrdinalIgnoreCase));

    public static string Normalize(string? mode)
    {
        if (!IsSupported(mode))
            return Default;
        return All.First(m => string.Equals(m, mode, StringComparison.OrdinalIgnoreCase));
    }
}
