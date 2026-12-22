using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using QuickWheel.Core;

namespace QuickWheel.Services;

/// <summary>
/// Best-effort cleanup of old ASCII relocation copies under ...\QuickWheel\app.
/// Keeps the currently running folder and the newest other valid copy; never touches the
/// installed folder, the user's config/logs, or anything outside the relocation roots.
/// </summary>
internal static class RelocationCleanup
{
    public static void CleanupOldCopies(string currentExePath)
    {
        var currentDirectory = TryGetDirectory(currentExePath);
        var removed = 0;
        var failed = 0;
        var seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidateRoot in UiaPathRelocator.CandidateRoots())
        {
            string rootFull;
            try
            {
                rootFull = Path.GetFullPath(candidateRoot);
            }
            catch
            {
                continue;
            }
            if (!seenRoots.Add(rootFull) || !Directory.Exists(rootFull))
                continue;

            try
            {
                var candidates = new List<RelocationDirectoryCandidate>();
                foreach (var directory in Directory.EnumerateDirectories(rootFull))
                {
                    var name = Path.GetFileName(directory);
                    var isCurrent = currentDirectory is not null &&
                                    string.Equals(Path.GetFullPath(directory), currentDirectory, StringComparison.OrdinalIgnoreCase);
                    candidates.Add(new RelocationDirectoryCandidate(
                        name,
                        Directory.GetLastWriteTimeUtc(directory).Ticks,
                        File.Exists(Path.Combine(directory, ".ready")),
                        File.Exists(Path.Combine(directory, "QuickWheel.exe")),
                        isCurrent));
                }

                foreach (var name in RelocationCleanupPolicy.SelectDeletable(candidates))
                {
                    var target = Path.Combine(rootFull, name);
                    try
                    {
                        Directory.Delete(target, recursive: true);
                        removed++;
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        Log.Warn($"WARN RELOCATION_CLEANUP_FAILED path={target} reason={ex.GetType().Name}: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                failed++;
                Log.Warn($"WARN RELOCATION_CLEANUP_SCAN_FAILED root={rootFull} reason={ex.GetType().Name}: {ex.Message}");
            }
        }
        Log.Info($"EVENT RELOCATION_CLEANUP removed={removed} failed={failed}");
    }

    private static string? TryGetDirectory(string path)
    {
        try
        {
            return string.IsNullOrWhiteSpace(path) ? null : Path.GetDirectoryName(Path.GetFullPath(path));
        }
        catch
        {
            return null;
        }
    }
}
