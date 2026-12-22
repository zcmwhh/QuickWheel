using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuickWheel.Core;
using QuickWheel.Models;
using QuickWheel.Services;

namespace QuickWheel.UI;

/// <summary>One selectable sector. Either a taskbar app or a configured command is present.</summary>
internal sealed class WheelItem
{
    public required string DisplayName { get; init; }
    public required ImageSource Icon { get; init; }
    public TaskbarAppInfo? App { get; init; }
    public WheelShortcut? Shortcut { get; init; }
}

internal static class WheelItemFactory
{
    private static readonly ConcurrentDictionary<string, ImageSource> IconCache =
        new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<WheelItem> FromApps(IReadOnlyList<TaskbarAppInfo> apps)
    {
        if (apps.Count == 0)
            return [];
        var items = new List<WheelItem>(apps.Count);
        foreach (var app in apps)
        {
            var icon = IconCache.GetOrAdd("taskbar|" + app.AppId, _ => DecodeIcon(app.IconPng, app.DisplayName));
            items.Add(new WheelItem
            {
                DisplayName = app.DisplayName,
                Icon = icon,
                App = app,
            });
        }
        return items;
    }

    public static IReadOnlyList<WheelItem> FromShortcuts(IReadOnlyList<WheelShortcut> shortcuts)
    {
        if (shortcuts.Count == 0)
            return [];
        var items = new List<WheelItem>(shortcuts.Count);
        foreach (var shortcut in shortcuts)
        {
            var copy = shortcut.Clone();
            var name = string.IsNullOrWhiteSpace(copy.Name) ? "快捷方式" : copy.Name;
            var icon = IconCache.GetOrAdd(
                $"shortcut|{copy.Target}|{copy.Arguments}|{copy.IconPath}",
                _ => ResolveShortcutIcon(copy, name));
            items.Add(new WheelItem
            {
                DisplayName = name,
                Icon = icon,
                Shortcut = copy,
            });
        }
        return items;
    }

    private static ImageSource ResolveShortcutIcon(WheelShortcut shortcut, string displayName)
    {
        var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (TryIconCandidate(shortcut.IconPath, tried, out var bytes) ||
            TryIconCandidate(shortcut.Target, tried, out bytes))
            return DecodeBytes(bytes, displayName);
        return DecodeBytes(FallbackIcon.Create(displayName), displayName);
    }

    private static bool TryIconCandidate(string? raw, HashSet<string> tried, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(raw))
            return false;
        var candidate = Environment.ExpandEnvironmentVariables(raw.Trim());
        if (candidate.Length == 0 || !tried.Add(candidate))
            return false;

        var isShellName = candidate.StartsWith("shell:", StringComparison.OrdinalIgnoreCase);
        var isFileOrFolder = !isShellName && (File.Exists(candidate) || Directory.Exists(candidate));
        if (!isShellName && !isFileOrFolder)
        {
            if (!candidate.Contains('\\') && !candidate.Contains('/') && candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                var system = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), candidate);
                if (!File.Exists(system) || !tried.Add(system))
                    return false;
                candidate = system;
                isFileOrFolder = true;
            }
            else
            {
                return false;
            }
        }

        var loaded = IconLoader.TryLoadShellIcon(candidate);
        if (loaded is null || loaded.Png.Length == 0)
            return false;
        bytes = loaded.Png;
        return true;
    }

    private static ImageSource DecodeIcon(byte[]? png, string displayName)
    {
        if (png is null || png.Length == 0)
            png = FallbackIcon.Create(displayName);
        return DecodeBytes(png, displayName);
    }

    private static ImageSource DecodeBytes(byte[] png, string fallbackName)
    {
        if (png.Length == 0)
            png = FallbackIcon.Create(fallbackName);
        using var stream = new MemoryStream(png);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }
}
