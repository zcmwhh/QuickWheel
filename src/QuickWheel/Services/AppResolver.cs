using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text.RegularExpressions;
using QuickWheel.Core;
using QuickWheel.Models;
using QuickWheel.Native;

namespace QuickWheel.Services;

internal sealed class AppResolver
{
    private static readonly Regex KnownFolderId = new(@"^\{([0-9A-Fa-f-]+)\}\\(.+)$", RegexOptions.Compiled);
    private readonly ShortcutIndex _shortcuts;
    private readonly ConcurrentDictionary<string, IconLoadResult> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _reportedFallbacks = new(StringComparer.OrdinalIgnoreCase);

    public AppResolver(ShortcutIndex shortcuts)
    {
        _shortcuts = shortcuts;
    }

    public TaskbarAppInfo Resolve(string appId, ParsedTaskbarName parsed)
    {
        var pathStyle = IsPathStyle(appId);
        var directPath = TryResolveAppIdPath(appId);
        var shortcut = _shortcuts.Find(appId, parsed.DisplayName);
        var exePath = directPath;
        string? shortcutPath = null;

        if (!pathStyle)
        {
            // For AUMIDs, a matching shortcut gives us the real executable (for window
            // matching) and a reliable launch path when the app is not running.
            if (shortcut is not null)
                shortcutPath = shortcut.ShortcutPath;
            if (exePath is null && shortcut is not null && File.Exists(shortcut.TargetPath))
                exePath = shortcut.TargetPath;
        }
        else if (exePath is null && shortcut is not null && File.Exists(shortcut.TargetPath))
        {
            exePath = shortcut.TargetPath;
            shortcutPath = shortcut.ShortcutPath;
        }

        var icon = ResolveIcon(appId, parsed.DisplayName, pathStyle, directPath, shortcut);
        if (icon.Source == "fallback" && _reportedFallbacks.TryAdd(appId, 0))
            Log.Warn($"未找到图标，使用本地字母图标：{parsed.DisplayName} [{appId}]");

        return new TaskbarAppInfo
        {
            AppId = appId,
            RawName = parsed.RawName,
            DisplayName = parsed.DisplayName,
            IsPinned = parsed.IsPinned,
            IsRunning = parsed.IsRunning,
            WindowCount = parsed.WindowCount,
            ExecutablePath = exePath,
            ShortcutPath = shortcutPath,
            IconPng = icon.Png,
            IconSource = icon.Source,
            IsPathStyleAppId = pathStyle,
        };
    }

    public TaskbarAppInfo CreateFallback(string appId, ParsedTaskbarName parsed)
    {
        var icon = new IconLoadResult(FallbackIcon.Create(parsed.DisplayName), "fallback");
        return new TaskbarAppInfo
        {
            AppId = appId,
            RawName = parsed.RawName,
            DisplayName = parsed.DisplayName,
            IsPinned = parsed.IsPinned,
            IsRunning = parsed.IsRunning,
            WindowCount = parsed.WindowCount,
            IconPng = icon.Png,
            IconSource = icon.Source,
            IsPathStyleAppId = IsPathStyle(appId),
        };
    }

    private IconLoadResult ResolveIcon(
        string appId,
        string displayName,
        bool pathStyle,
        string? directPath,
        ShortcutInfo? shortcut)
    {
        if (_iconCache.TryGetValue(appId, out var cached))
            return cached;

        IconLoadResult? chosen = null;
        if (pathStyle)
        {
            if (directPath is not null)
                chosen = TryIcon(directPath, "exe");
            if (chosen is null && shortcut is not null && File.Exists(shortcut.TargetPath))
                chosen = TryIcon(shortcut.TargetPath, "shortcutTarget");
        }
        else
        {
            chosen = TryIcon("shell:AppsFolder\\" + appId, "AppsFolder");
            if (chosen is null && shortcut is not null && File.Exists(shortcut.TargetPath))
                chosen = TryIcon(shortcut.TargetPath, "shortcutTarget");
            if (chosen is null && shortcut is not null)
            {
                var iconPath = CleanIconPath(shortcut.IconLocation);
                if (iconPath is not null)
                    chosen = TryIcon(iconPath, "shortcutIcon");
            }
            if (chosen is null && shortcut is not null)
                chosen = TryIcon(shortcut.ShortcutPath, "shortcut");
        }

        if (chosen is null)
            chosen = new IconLoadResult(FallbackIcon.Create(displayName), "fallback");
        _iconCache[appId] = chosen;
        return chosen;
    }

    private static IconLoadResult? TryIcon(string parsingName, string source)
    {
        var result = IconLoader.TryLoadShellIcon(parsingName);
        return result is null ? null : result with { Source = source };
    }

    private static string? CleanIconPath(string? iconLocation)
    {
        if (string.IsNullOrWhiteSpace(iconLocation))
            return null;
        var value = Environment.ExpandEnvironmentVariables(iconLocation.Trim());
        var comma = value.LastIndexOf(',');
        if (comma > 0)
            value = value[..comma];
        value = value.Trim().Trim('"');
        return value.Length > 0 && File.Exists(value) ? value : null;
    }

    public static bool IsPathStyle(string appId)
    {
        if (string.IsNullOrWhiteSpace(appId))
            return false;
        if (appId.StartsWith(@"\\", StringComparison.Ordinal))
            return true;
        if (appId.Length >= 3 && char.IsLetter(appId[0]) && appId[1] == ':' &&
            (appId[2] == '\\' || appId[2] == '/'))
            return true;
        return KnownFolderId.IsMatch(appId);
    }

    public static string? TryResolveAppIdPath(string appId)
    {
        if (string.IsNullOrWhiteSpace(appId))
            return null;
        var expanded = Environment.ExpandEnvironmentVariables(appId.Trim());
        var match = KnownFolderId.Match(expanded);
        if (match.Success)
        {
            var folder = ResolveKnownFolder(match.Groups[1].Value);
            if (folder is null)
                return null;
            var candidate = Path.Combine(folder, match.Groups[2].Value);
            return File.Exists(candidate) ? candidate : null;
        }

        if (Path.IsPathFullyQualified(expanded))
            return File.Exists(expanded) ? expanded : null;
        return null;
    }

    private static string? ResolveKnownFolder(string guid)
    {
        return guid.ToUpperInvariant() switch
        {
            "6D809377-6AF0-444B-8957-A3773F02200E" => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "905E63B6-C1BF-494E-B29C-65B732D3D21A" => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E" => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "6365D5A7-0F0D-45E5-87F6-0DA56B6A4F7D" => Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
            "DE974D24-D9C6-4D3E-BF91-F4455120B917" => Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86),
            _ => null,
        };
    }
}
