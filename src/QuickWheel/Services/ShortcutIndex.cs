using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using QuickWheel.Models;
using QuickWheel.Native;

namespace QuickWheel.Services;

/// <summary>
/// Maps a taskbar app's display name to a Start Menu / taskbar shortcut. We only open
/// candidate shortcuts on demand, so startup does not pay for parsing hundreds of links.
/// </summary>
internal sealed class ShortcutIndex
{
    private static readonly Regex ParentheticalSuffix = new(@"\s*[\(（]\d+[\)）]\s*$", RegexOptions.Compiled);
    private readonly Dictionary<string, List<string>> _pathsByKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ShortcutInfo?> _infoCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public static ShortcutIndex Build()
    {
        var index = new ShortcutIndex();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folders = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Windows\Start Menu\Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                @"Microsoft\Windows\Start Menu\Programs"),
        };

        foreach (var folder in folders)
            index.ScanFolder(folder, seen, 0);
        return index;
    }

    private void ScanFolder(string folder, HashSet<string> seen, int depth)
    {
        if (depth > 8 || !Directory.Exists(folder))
            return;
        try
        {
            foreach (var path in Directory.EnumerateFiles(folder, "*.lnk", SearchOption.TopDirectoryOnly))
            {
                if (!seen.Add(path))
                    continue;
                var stem = Path.GetFileNameWithoutExtension(path);
                AddKey(stem, path);
                var withoutParenthetical = ParentheticalSuffix.Replace(stem, string.Empty);
                if (!string.Equals(withoutParenthetical, stem, StringComparison.Ordinal))
                    AddKey(withoutParenthetical, path);
            }

            foreach (var child in Directory.EnumerateDirectories(folder))
                ScanFolder(child, seen, depth + 1);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"扫描快捷方式目录失败 '{folder}'：{ex.Message}");
        }
    }

    private void AddKey(string name, string path)
    {
        var key = Normalize(name);
        if (key.Length == 0)
            return;
        if (!_pathsByKey.TryGetValue(key, out var list))
        {
            list = [];
            _pathsByKey[key] = list;
        }
        if (!list.Contains(path, StringComparer.OrdinalIgnoreCase))
            list.Add(path);
    }

    public ShortcutInfo? Find(string appId, string displayName)
    {
        foreach (var key in CandidateKeys(displayName))
        {
            if (!_pathsByKey.TryGetValue(key, out var paths))
                continue;
            foreach (var path in paths)
            {
                var info = GetInfo(path);
                if (info is not null)
                    return info;
            }
        }
        return null;
    }

    private ShortcutInfo? GetInfo(string path)
    {
        lock (_gate)
        {
            if (_infoCache.TryGetValue(path, out var cached))
                return cached;
            var info = ShellNative.ReadShortcut(path);
            _infoCache[path] = info;
            return info;
        }
    }

    private static IEnumerable<string> CandidateKeys(string displayName)
    {
        var names = new List<string> { displayName };
        var stripped = ParentheticalSuffix.Replace(displayName, string.Empty);
        if (!string.Equals(stripped, displayName, StringComparison.Ordinal))
            names.Add(stripped);

        var separatorIndex = displayName.LastIndexOf(" - ", StringComparison.Ordinal);
        if (separatorIndex < 0)
            separatorIndex = displayName.LastIndexOf(" — ", StringComparison.Ordinal);
        if (separatorIndex < 0)
            separatorIndex = displayName.LastIndexOf(" – ", StringComparison.Ordinal);
        if (separatorIndex > 0)
            names.Add(displayName[(separatorIndex + 3)..]);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            var key = Normalize(name);
            if (key.Length > 0 && seen.Add(key))
                yield return key;
        }
    }

    private static string Normalize(string value)
    {
        var chars = new List<char>(value.Length);
        foreach (var ch in value)
        {
            if (char.IsLetterOrDigit(ch))
                chars.Add(char.ToLowerInvariant(ch));
        }
        return new string(chars.ToArray());
    }
}
