namespace QuickWheel.Core;

/// <summary>
/// How QuickWheel starts at Windows logon.
/// Normal is the default for fresh v1.6+ installs: a per-user HKCU Run entry, no elevation.
/// Admin preserves the legacy Task Scheduler (ONLOGON + HIGHEST) route and requires UAC to change.
/// None removes both per-user startup registrations.
/// </summary>
public static class StartupModes
{
    public const string None = "None";
    public const string Normal = "Normal";
    public const string Admin = "Admin";
    public const string Default = Normal;

    public static bool IsSupported(string? mode)
        => string.Equals(mode, None, StringComparison.OrdinalIgnoreCase) ||
           string.Equals(mode, Normal, StringComparison.OrdinalIgnoreCase) ||
           string.Equals(mode, Admin, StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string? mode)
    {
        if (string.Equals(mode, None, StringComparison.OrdinalIgnoreCase))
            return None;
        if (string.Equals(mode, Admin, StringComparison.OrdinalIgnoreCase))
            return Admin;
        // Missing/empty/unknown values for an explicitly stored mode fall back to the
        // public default. Legacy files missing the field are resolved by ResolveLegacy below.
        return Normal;
    }

    /// <summary>
    /// Resolve a stored config. A legacy v1 file has no StartupMode field:
    /// keep its old meaning so existing AutoStart=true users still get their administrator
    /// logon task, while old AutoStart=false users stay disabled.
    /// </summary>
    public static string Resolve(string? mode, bool legacyAutoStart)
    {
        if (!string.IsNullOrWhiteSpace(mode))
            return Normalize(mode);
        return legacyAutoStart ? Admin : None;
    }
}
