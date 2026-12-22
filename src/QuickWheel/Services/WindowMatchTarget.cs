using System;
using System.IO;
using QuickWheel.Core;
using QuickWheel.Models;
using QuickWheel.Native;

namespace QuickWheel.Services;

/// <summary>
/// Normalized description of an app that may already own a top-level window.
/// Taskbar entries already carry an executable/shortcut path. User-defined shortcuts only
/// carry a target string, so resolve executables, .lnk files and AppsFolder targets once
/// before matching windows. Title matching remains a fallback for URIs and unusual targets.
/// </summary>
internal sealed record WindowMatchTarget(
    string DisplayName,
    string? AppId,
    string? RawPath,
    string? ExecutablePath,
    string? ExecutableFileName,
    string Source)
{
    public static WindowMatchTarget FromTaskbar(TaskbarAppInfo app) => new(
        app.DisplayName,
        string.IsNullOrWhiteSpace(app.AppId) ? null : app.AppId,
        AppResolver.TryResolveAppIdPath(app.AppId),
        app.ExecutablePath,
        null,
        "taskbar");

    public static WindowMatchTarget FromShortcut(WheelShortcut shortcut)
    {
        var display = string.IsNullOrWhiteSpace(shortcut.Name) ? "快捷方式" : shortcut.Name.Trim();
        var raw = Environment.ExpandEnvironmentVariables((shortcut.Target ?? string.Empty).Trim());
        if (raw.Length >= 2 && raw[0] == '"' && raw[^1] == '"')
            raw = raw[1..^1].Trim();
        if (raw.Length == 0)
            return new WindowMatchTarget(display, null, null, null, null, "shortcut");

        string? appId = null;
        string? rawPath = null;
        string? executablePath = null;
        string? executableFileName = null;

        const string appsFolderPrefix = @"shell:AppsFolder\";
        if (raw.StartsWith(appsFolderPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var id = raw[appsFolderPrefix.Length..].Trim();
            if (id.Length > 0)
                appId = id;
        }
        else if (File.Exists(raw) && raw.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var link = ShellNative.ReadShortcut(raw);
            if (link is not null)
            {
                if (!string.IsNullOrWhiteSpace(link.AppUserModelId))
                    appId = link.AppUserModelId.Trim();
                var target = Environment.ExpandEnvironmentVariables((link.TargetPath ?? string.Empty).Trim());
                if (target.Length >= 2 && target[0] == '"' && target[^1] == '"')
                    target = target[1..^1].Trim();
                if (target.Length > 0)
                {
                    if (File.Exists(target))
                    {
                        executablePath = Path.GetFullPath(target);
                        rawPath = executablePath;
                    }
                    executableFileName = Path.GetFileName(target);
                }
            }
        }
        else if (File.Exists(raw))
        {
            if (raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                executablePath = Path.GetFullPath(raw);
                rawPath = executablePath;
                executableFileName = Path.GetFileName(executablePath);
            }
        }
        else if (raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            // Bare executable names (explorer.exe, notepad.exe, powershell.exe...) are resolved
            // by the shell at launch time; matching by the file name does not require a path.
            executableFileName = Path.GetFileName(raw);
        }

        return new WindowMatchTarget(
            display,
            appId,
            rawPath,
            executablePath,
            executableFileName,
            "shortcut");
    }
}
