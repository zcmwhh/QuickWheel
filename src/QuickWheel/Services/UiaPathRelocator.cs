using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace QuickWheel.Services;

/// <summary>
/// Works around a Windows 11 UI Automation quirk observed on build 26200: when the executable
/// itself lives under a path containing non-ASCII characters, the native taskbar UIA provider
/// can return no children. If launched from such a path, copy the portable runtime to a short
/// ASCII-only location and start that copy. The working directory and all arguments are kept.
/// </summary>
internal static class UiaPathRelocator
{
    public static async Task<int?> TryRelaunchAsync(string[] args, Action<string> log)
    {
        var processPath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(processPath) || IsAscii(processPath))
            return null;

        // These modes never use the taskbar UIA tree and should not trigger a copy.
        if (args.Any(a => string.Equals(a, "--exit", StringComparison.OrdinalIgnoreCase)) ||
            (args.Length > 0 && string.Equals(args[0], "--test-target", StringComparison.OrdinalIgnoreCase)))
            return null;

        var sourceDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var sourceExe = Path.Combine(sourceDir, Path.GetFileName(processPath));
        if (!File.Exists(sourceExe))
            sourceExe = Path.Combine(sourceDir, "QuickWheel.exe");
        if (!File.Exists(sourceExe))
            return null;

        var version = typeof(UiaPathRelocator).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
        var sourceInfo = new FileInfo(sourceExe);
        var fingerprint = $"{sourceInfo.Length:x}-{sourceInfo.LastWriteTimeUtc.Ticks:x}";
        var destinationLeaf = $"{version}-{fingerprint}";
        var isCliMode = args.Length > 0 &&
                        (string.Equals(args[0], "--dump-taskbar", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(args[0], "--self-test", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(args[0], "--activate-existing", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(args[0], "--foreground-state", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(args[0], "--render-preview", StringComparison.OrdinalIgnoreCase));

        foreach (var candidateRoot in CandidateRoots())
        {
            if (!IsAscii(candidateRoot))
                continue;
            var destinationRoot = Path.Combine(candidateRoot, destinationLeaf);
            try
            {
                var destinationExe = Path.Combine(destinationRoot, Path.GetFileName(sourceExe));
                var readyMarker = Path.Combine(destinationRoot, ".ready");
                if (!IsCopyReady(destinationExe, readyMarker, fingerprint))
                    CopyRuntime(sourceDir, destinationRoot, fingerprint);
                if (!File.Exists(destinationExe))
                    continue;

                log($"EVENT UIA_RELOCATED target={destinationExe} source={processPath}");
                var startInfo = new ProcessStartInfo
                {
                    FileName = destinationExe,
                    WorkingDirectory = Environment.CurrentDirectory,
                    UseShellExecute = false,
                };
                foreach (var argument in args)
                    startInfo.ArgumentList.Add(argument);
                var child = Process.Start(startInfo);
                if (child is null)
                    continue;

                if (isCliMode)
                {
                    await child.WaitForExitAsync().ConfigureAwait(true);
                    return child.ExitCode;
                }
                return 0;
            }
            catch (Exception ex)
            {
                log($"WARN UIA_RELOCATION_FAILED targetRoot={candidateRoot} reason={ex.GetType().Name}: {ex.Message}");
            }
        }

        log("WARN UIA_RELOCATION_UNAVAILABLE：没有可写的 ASCII 路径可用于副本，任务栏读取可能为空。");
        return null;
    }

    internal static IEnumerable<string> CandidateRoots()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(local))
            yield return Path.Combine(local, "Programs", "QuickWheel", "app");
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (!string.IsNullOrWhiteSpace(common))
            yield return Path.Combine(common, "QuickWheel", "app");
        var publicRoot = Environment.GetEnvironmentVariable("PUBLIC");
        if (string.IsNullOrWhiteSpace(publicRoot))
            publicRoot = @"C:\Users\Public";
        yield return Path.Combine(publicRoot, "QuickWheel", "app");
    }

    private static bool IsCopyReady(string destinationExe, string readyMarker, string fingerprint)
    {
        try
        {
            return File.Exists(destinationExe) &&
                   File.Exists(readyMarker) &&
                   string.Equals(File.ReadAllText(readyMarker).Trim(), fingerprint, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static void CopyRuntime(string sourceDir, string destinationRoot, string fingerprint)
    {
        Directory.CreateDirectory(destinationRoot);
        var sourceFull = Path.GetFullPath(sourceDir);
        foreach (var sourceFile in Directory.EnumerateFiles(sourceFull, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(sourceFull, sourceFile);
            var destinationFile = Path.Combine(destinationRoot, relative);
            var destinationDirectory = Path.GetDirectoryName(destinationFile);
            if (!string.IsNullOrEmpty(destinationDirectory))
                Directory.CreateDirectory(destinationDirectory);
            File.Copy(sourceFile, destinationFile, overwrite: true);
        }
        File.WriteAllText(Path.Combine(destinationRoot, ".ready"), fingerprint);
    }

    private static bool IsAscii(string value)
    {
        foreach (var ch in value)
        {
            if (ch > 0x7F)
                return false;
        }
        return true;
    }
}
