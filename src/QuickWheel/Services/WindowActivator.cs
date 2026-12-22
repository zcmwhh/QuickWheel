using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using QuickWheel.Models;
using QuickWheel.Native;

namespace QuickWheel.Services;

internal enum ActivationOutcome
{
    Switched,
    Launched,
    Failed,
}

internal sealed record ActivationResult(ActivationOutcome Outcome, string Message, string Method);

internal sealed record WindowCandidate(
    IntPtr Handle,
    string Title,
    string ClassName,
    uint ProcessId,
    string? ProcessPath,
    string? AppUserModelId,
    bool IsForeground,
    bool IsMinimized,
    int ZOrder);

/// <summary>
/// Switches to an existing window when one belongs to the selected taskbar app;
/// otherwise launches the app through its shortcut, executable, or AppsFolder entry.
/// </summary>
internal sealed class WindowActivator
{
    private readonly uint _ownProcessId = (uint)Environment.ProcessId;
    private readonly ConcurrentDictionary<string, (string Product, string Description)> _versionInfoCache =
        new(StringComparer.OrdinalIgnoreCase);

    public async Task<ActivationResult> ActivateAsync(TaskbarAppInfo app)
    {
        WindowCandidate? best = null;
        var bestScore = 0;
        try
        {
            best = FindBestWindow(app, out bestScore);
        }
        catch (Exception ex)
        {
            Log.Warn($"匹配已运行窗口失败：{ex.Message}");
        }

        if (best is not null)
        {
            var foregrounded = ForceForegroundWindow(best.Handle);
            await Task.Delay(60);
            if (foregrounded && NativeMethods.GetForegroundWindow() == best.Handle)
            {
                var message = $"已切换到「{app.DisplayName}」的窗口：{best.Title}";
                Log.Info(message);
                return new ActivationResult(ActivationOutcome.Switched, message, $"window(score={bestScore})");
            }
            Log.Warn($"找到「{app.DisplayName}」窗口但未能切到前台，尝试启动/激活：{best.Title}");
        }

        try
        {
            var method = Launch(app);
            var message = $"已启动「{app.DisplayName}」（{method}）";
            Log.Info(message);
            return new ActivationResult(ActivationOutcome.Launched, message, method);
        }
        catch (Exception ex)
        {
            var message = $"启动「{app.DisplayName}」失败：{ex.Message}";
            Log.Error(message, ex);
            return new ActivationResult(ActivationOutcome.Failed, message, "none");
        }
    }

    private string Launch(TaskbarAppInfo app)
    {
        if (string.Equals(app.AppId, "Microsoft.Windows.Explorer", StringComparison.OrdinalIgnoreCase))
        {
            using var explorer = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                UseShellExecute = true,
            });
            return "explorer";
        }

        if (!string.IsNullOrWhiteSpace(app.ShortcutPath) && File.Exists(app.ShortcutPath))
        {
            using var shortcutProcess = Process.Start(new ProcessStartInfo
            {
                FileName = app.ShortcutPath,
                WorkingDirectory = Path.GetDirectoryName(app.ShortcutPath) ?? string.Empty,
                UseShellExecute = true,
            });
            return "shortcut:" + Path.GetFileName(app.ShortcutPath);
        }

        if (!string.IsNullOrWhiteSpace(app.ExecutablePath) && File.Exists(app.ExecutablePath))
        {
            using var exeProcess = Process.Start(new ProcessStartInfo
            {
                FileName = app.ExecutablePath,
                WorkingDirectory = Path.GetDirectoryName(app.ExecutablePath) ?? string.Empty,
                UseShellExecute = true,
            });
            return "exe";
        }

        if (!app.IsPathStyleAppId && !string.IsNullOrWhiteSpace(app.AppId))
        {
            var psi = new ProcessStartInfo
            {
                FileName = "explorer.exe",
                UseShellExecute = true,
            };
            psi.ArgumentList.Add(@"shell:AppsFolder\" + app.AppId);
            using var shellProcess = Process.Start(psi);
            return "AppsFolder";
        }

        throw new InvalidOperationException("没有可用的启动路径。");
    }

    private WindowCandidate? FindBestWindow(TaskbarAppInfo app, out int bestScore)
    {
        bestScore = 0;
        WindowCandidate? best = null;
        var rawPath = AppResolver.TryResolveAppIdPath(app.AppId);
        var candidates = EnumerateWindows();

        foreach (var candidate in candidates)
        {
            var score = ScoreCandidate(candidate, app, rawPath);
            if (score < 60)
                continue;

            if (best is null ||
                score > bestScore ||
                (score == bestScore && IsBetterTieBreak(candidate, best)))
            {
                best = candidate;
                bestScore = score;
            }
        }

        if (best is not null)
            Log.Info($"窗口匹配：'{app.DisplayName}' → '{best.Title}'（score={bestScore}, pid={best.ProcessId}）");
        return best;
    }

    private static bool IsBetterTieBreak(WindowCandidate candidate, WindowCandidate currentBest)
    {
        if (candidate.IsForeground != currentBest.IsForeground)
            return candidate.IsForeground;
        if (candidate.IsMinimized != currentBest.IsMinimized)
            return !candidate.IsMinimized;
        return candidate.ZOrder < currentBest.ZOrder;
    }

    private int ScoreCandidate(WindowCandidate window, TaskbarAppInfo app, string? rawPath)
    {
        var score = 0;
        if (!string.IsNullOrEmpty(window.AppUserModelId) &&
            string.Equals(window.AppUserModelId, app.AppId, StringComparison.OrdinalIgnoreCase))
            score += 140;

        if (!string.IsNullOrEmpty(window.ProcessPath))
        {
            if (PathsEqual(window.ProcessPath, rawPath))
                score += 130;
            if (PathsEqual(window.ProcessPath, app.ExecutablePath))
                score += 120;
        }

        if (TitleStrongMatch(window.Title, app.DisplayName))
            score += 80;

        if (!string.IsNullOrWhiteSpace(window.ProcessPath))
        {
            var processStem = Path.GetFileNameWithoutExtension(window.ProcessPath);
            if (processStem.Length >= 3 &&
                string.Equals(NormalizeToken(processStem), NormalizeToken(app.DisplayName), StringComparison.OrdinalIgnoreCase))
                score += 45;

            var (product, description) = ReadVersionInfo(window.ProcessPath);
            if (TextCloselyMatches(product, app.DisplayName) || TextCloselyMatches(description, app.DisplayName))
                score += 65;
            else if (app.DisplayName.Length >= 4 &&
                     (product.Contains(app.DisplayName, StringComparison.OrdinalIgnoreCase) ||
                      description.Contains(app.DisplayName, StringComparison.OrdinalIgnoreCase)))
                score += 30;
        }

        return score;
    }

    private (string Product, string Description) ReadVersionInfo(string path)
    {
        return _versionInfoCache.GetOrAdd(path, static p =>
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(p);
                return (info.ProductName ?? string.Empty, info.FileDescription ?? string.Empty);
            }
            catch
            {
                return (string.Empty, string.Empty);
            }
        });
    }

    private static bool TextCloselyMatches(string? metadata, string displayName)
    {
        if (string.IsNullOrWhiteSpace(metadata) || displayName.Length < 3)
            return false;
        var value = metadata.Trim();
        var wanted = displayName.Trim();
        return string.Equals(value, wanted, StringComparison.OrdinalIgnoreCase) ||
               value.StartsWith(wanted + " ", StringComparison.OrdinalIgnoreCase) ||
               value.StartsWith(wanted + "（", StringComparison.OrdinalIgnoreCase) ||
               value.StartsWith(wanted + "(", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TitleStrongMatch(string title, string displayName)
    {
        var t = title.Trim();
        var d = displayName.Trim();
        if (d.Length == 0)
            return false;
        if (string.Equals(t, d, StringComparison.OrdinalIgnoreCase))
            return true;

        var separators = new[] { " - ", " — ", " – ", " | ", " · " };
        foreach (var separator in separators)
        {
            if (t.EndsWith(separator + d, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool PathsEqual(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            return false;
        try
        {
            return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string NormalizeToken(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (char.IsLetterOrDigit(ch))
                builder.Append(char.ToLowerInvariant(ch));
        }
        return builder.ToString();
    }

    private List<WindowCandidate> EnumerateWindows()
    {
        var handles = new List<IntPtr>();
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            handles.Add(hwnd);
            return true;
        }, IntPtr.Zero);

        var foreground = NativeMethods.GetForegroundWindow();
        var results = new List<WindowCandidate>();
        var zOrder = 0;
        foreach (var hwnd in handles)
        {
            zOrder++;
            if (!NativeMethods.IsWindowVisible(hwnd))
                continue;

            var titleLength = NativeMethods.GetWindowTextLengthW(hwnd);
            if (titleLength <= 0)
                continue;

            var titleBuilder = new StringBuilder(Math.Max(titleLength + 2, 512));
            NativeMethods.GetWindowTextW(hwnd, titleBuilder, titleBuilder.Capacity);
            var title = titleBuilder.ToString().Trim();
            if (title.Length == 0)
                continue;

            var classBuilder = new StringBuilder(256);
            NativeMethods.GetClassNameW(hwnd, classBuilder, classBuilder.Capacity);
            var className = classBuilder.ToString();
            if (className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" ||
                className.Contains("MSCTFIME", StringComparison.OrdinalIgnoreCase))
                continue;

            if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 &&
                cloaked != 0)
                continue;

            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == _ownProcessId)
                continue;

            var processPath = GetProcessPath(pid);
            var aumid = ShellNative.ReadWindowAppUserModelId(hwnd);
            results.Add(new WindowCandidate(
                hwnd,
                title,
                className,
                pid,
                processPath,
                aumid,
                hwnd == foreground,
                NativeMethods.IsIconic(hwnd),
                zOrder));
        }

        return results;
    }

    private static string? GetProcessPath(uint processId)
    {
        var handle = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (handle == IntPtr.Zero)
            return null;
        try
        {
            var builder = new StringBuilder(2048);
            var size = builder.Capacity;
            return NativeMethods.QueryFullProcessImageNameW(handle, 0, builder, ref size)
                ? builder.ToString()
                : null;
        }
        finally
        {
            NativeMethods.CloseHandle(handle);
        }
    }

    public static bool ForceForegroundWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd))
            return false;
        if (NativeMethods.IsIconic(hwnd))
            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
        else if (NativeMethods.GetForegroundWindow() != hwnd)
            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOW);

        if (NativeMethods.GetForegroundWindow() == hwnd)
            return true;

        var currentThread = NativeMethods.GetCurrentThreadId();
        var foreground = NativeMethods.GetForegroundWindow();
        var foregroundThread = foreground == IntPtr.Zero
            ? 0
            : NativeMethods.GetWindowThreadProcessId(foreground, out _);
        var attached = false;
        if (foregroundThread != 0 && foregroundThread != currentThread)
            attached = NativeMethods.AttachThreadInput(currentThread, foregroundThread, true);
        try
        {
            NativeMethods.BringWindowToTop(hwnd);
            NativeMethods.SetForegroundWindow(hwnd);
            if (NativeMethods.GetForegroundWindow() == hwnd)
                return true;

            NativeMethods.SwitchToThisWindow(hwnd, true);
            if (NativeMethods.GetForegroundWindow() == hwnd)
                return true;

            NativeMethods.SetForegroundWindow(hwnd);
            return NativeMethods.GetForegroundWindow() == hwnd;
        }
        finally
        {
            if (attached)
                NativeMethods.AttachThreadInput(currentThread, foregroundThread, false);
        }
    }
}
