using System.Text.RegularExpressions;

namespace QuickWheel.Core;

/// <summary>Pure threshold used by the WPF logger; kept in Core so it can be unit tested.</summary>
public static class LogRotationPolicy
{
    public const long DefaultMaxBytes = 768 * 1024;

    public static bool ShouldRotate(long fileLengthBytes, long maxBytes = DefaultMaxBytes)
        => fileLengthBytes >= Math.Max(1, maxBytes);
}

/// <summary>A candidate relocation folder under ...\QuickWheel\app.</summary>
public sealed record RelocationDirectoryCandidate(
    string Name,
    long LastWriteTicks,
    bool HasReadyMarker,
    bool HasExecutable,
    bool IsCurrent);

/// <summary>
/// Chooses old relocation copies that can be removed. Only folders shaped like a released
/// fingerprint (semantic version + two hex components) with both QuickWheel.exe and the .ready
/// marker are eligible. The current running folder is never selected; the newest other copy
/// is kept as a manual rollback copy by default.
/// </summary>
public static class RelocationCleanupPolicy
{
    private static readonly Regex FingerprintFolder = new(
        @"^\d+\.\d+\.\d+-[0-9a-f]+-[0-9a-f]+$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool IsFingerprintFolderName(string? name)
        => !string.IsNullOrEmpty(name) && FingerprintFolder.IsMatch(name);

    public static IReadOnlyList<string> SelectDeletable(
        IEnumerable<RelocationDirectoryCandidate> candidates,
        int keepNewestOthers = 1)
    {
        var eligible = (candidates ?? [])
            .Where(c => c is not null &&
                        !c.IsCurrent &&
                        c.HasExecutable &&
                        c.HasReadyMarker &&
                        IsFingerprintFolderName(c.Name))
            .OrderByDescending(c => c.LastWriteTicks)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var keep = Math.Max(0, keepNewestOthers);
        return eligible.Skip(keep).Select(c => c.Name).ToList();
    }
}
