using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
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
        var existing = await TryActivateExistingWindowAsync(WindowMatchTarget.FromTaskbar(app)).ConfigureAwait(true);
        if (existing is not null)
            return existing;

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

    /// <summary>
    /// Tries to bring an already-open window to the foreground. Returns null when no
    /// window matches (caller may launch), or a Switched/Failed result when a match exists.
    /// Once a matching window is found, the caller must not launch a second instance.
    /// </summary>
    public async Task<ActivationResult?> TryActivateExistingWindowAsync(WindowMatchTarget target)
    {
        WindowCandidate? best = null;
        var bestScore = 0;
        var enumWatch = Stopwatch.StartNew();
        try
        {
            // Enumeration, process-path queries and version-info reads can take tens of
            // milliseconds (more under load). Keep them off the WPF UI thread so the global
            // low-level input hooks never wait for window discovery.
            var found = await Task.Run(() =>
            {
                WindowCandidate? candidate = null;
                var score = 0;
                try
                {
                    candidate = FindBestWindow(target, out score);
                }
                catch (Exception ex)
                {
                    Log.Warn($"匹配已运行窗口失败：{ex.Message}");
                }
                return (candidate, score);
            }).ConfigureAwait(true);
            best = found.candidate;
            bestScore = found.score;
        }
        catch (Exception ex)
        {
            Log.Warn($"匹配已运行窗口失败：{ex.Message}");
        }
        enumWatch.Stop();

        if (best is null)
            return null;
        Log.Info($"窗口匹配：'{target.DisplayName}' → '{best.Title}'（score={bestScore}, pid={best.ProcessId}, " +
                 $"iconic={best.IsMinimized}, source={target.Source}, enumMs={enumWatch.ElapsedMilliseconds}）");

        var iconicBefore = NativeMethods.IsIconic(best.Handle);
        var foregroundBefore = NativeMethods.GetForegroundWindow();
        var foregrounded = false;
        var focusWatch = Stopwatch.StartNew();
        try
        {
            foregrounded = await ForceForegroundWindowAsync(best.Handle).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Log.Warn($"尝试恢复「{target.DisplayName}」窗口失败：{ex.Message}");
        }
        focusWatch.Stop();
        await Task.Delay(80).ConfigureAwait(true);
        var foregroundAfter = NativeMethods.GetForegroundWindow();
        var success = foregrounded && foregroundAfter == best.Handle;
        Log.Info($"窗口激活：'{target.DisplayName}' → '{best.Title}' success={success} source={target.Source} " +
                 $"iconicBefore={iconicBefore} foregroundBefore=0x{foregroundBefore.ToInt64():X} " +
                 $"foregroundAfter=0x{foregroundAfter.ToInt64():X} target=0x{best.Handle.ToInt64():X} " +
                 $"focusWaitMs={focusWatch.ElapsedMilliseconds} uiAsync=true");

        if (success)
        {
            var message = $"已切换到「{target.DisplayName}」的窗口：{best.Title}";
            Log.Info(message);
            return new ActivationResult(ActivationOutcome.Switched, message, $"window(score={bestScore})");
        }

        var failure = $"找到「{target.DisplayName}」已打开的窗口，但未能切到前台：{best.Title}";
        Log.Warn(failure + "（不会启动第二份）");
        return new ActivationResult(ActivationOutcome.Failed,
            failure + "。请再试一次，或从任务栏手动切到该窗口。", "window-failed");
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

    private WindowCandidate? FindBestWindow(WindowMatchTarget target, out int bestScore)
    {
        bestScore = 0;
        WindowCandidate? best = null;
        var candidates = EnumerateWindows();

        foreach (var candidate in candidates)
        {
            var score = ScoreCandidate(candidate, target);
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

    private int ScoreCandidate(WindowCandidate window, WindowMatchTarget target)
    {
        var score = 0;
        if (!string.IsNullOrEmpty(window.AppUserModelId) &&
            string.Equals(window.AppUserModelId, target.AppId, StringComparison.OrdinalIgnoreCase))
            score += 140;

        if (!string.IsNullOrEmpty(window.ProcessPath))
        {
            if (PathsEqual(window.ProcessPath, target.RawPath))
                score += 130;
            if (PathsEqual(window.ProcessPath, target.ExecutablePath))
                score += 120;
            if (!string.IsNullOrEmpty(target.ExecutableFileName) &&
                string.Equals(Path.GetFileName(window.ProcessPath), target.ExecutableFileName, StringComparison.OrdinalIgnoreCase))
                score += 125;
        }

        if (TitleStrongMatch(window.Title, target.DisplayName))
            score += 80;

        if (!string.IsNullOrWhiteSpace(window.ProcessPath))
        {
            var processStem = Path.GetFileNameWithoutExtension(window.ProcessPath);
            if (processStem.Length >= 3 &&
                string.Equals(NormalizeToken(processStem), NormalizeToken(target.DisplayName), StringComparison.OrdinalIgnoreCase))
                score += 45;

            var (product, description) = ReadVersionInfo(window.ProcessPath);
            if (TextCloselyMatches(product, target.DisplayName) || TextCloselyMatches(description, target.DisplayName))
                score += 65;
            else if (target.DisplayName.Length >= 4 &&
                     (product.Contains(target.DisplayName, StringComparison.OrdinalIgnoreCase) ||
                      description.Contains(target.DisplayName, StringComparison.OrdinalIgnoreCase)))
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

    /// <summary>
    /// Asynchronous version of the v1.6.1 activation algorithm. All waits yield to the UI
    /// message pump (Task.Delay) instead of Thread.Sleep, so the low-level input hooks keep
    /// being serviced during foreground transitions.
    /// </summary>
    public static async Task<bool> ForceForegroundWindowAsync(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd))
            return false;
        if (NativeMethods.GetForegroundWindow() == hwnd && !NativeMethods.IsIconic(hwnd))
            return true;

        // Restoring a minimized window is asynchronous for many apps (WeChat/Qt is a known
        // example). ShowWindowAsync + asynchronous waiting lets Windows itself activate the
        // restored window without blocking the UI thread or input hooks.
        var wasIconic = NativeMethods.IsIconic(hwnd);
        if (wasIconic)
        {
            NativeMethods.ShowWindowAsync(hwnd, NativeMethods.SW_RESTORE);
            await WaitForAsync(() => !NativeMethods.IsIconic(hwnd), 700).ConfigureAwait(true);
            if (NativeMethods.IsIconic(hwnd))
            {
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
                await WaitForAsync(() => !NativeMethods.IsIconic(hwnd), 220).ConfigureAwait(true);
            }
            // Restoring the window often activates it, but the foreground transition can
            // arrive a few milliseconds after the iconic bit clears. Wait for it explicitly.
            if (await WaitForAsync(() => NativeMethods.GetForegroundWindow() == hwnd, 220).ConfigureAwait(true))
                return true;
        }

        if (!NativeMethods.IsWindowVisible(hwnd))
        {
            NativeMethods.ShowWindowAsync(hwnd, NativeMethods.SW_SHOW);
            await WaitForAsync(() => NativeMethods.IsWindowVisible(hwnd), 260).ConfigureAwait(true);
        }

        if (NativeMethods.GetForegroundWindow() == hwnd)
            return true;

        // First try the normal path. A non-minimized window usually succeeds here.
        NativeMethods.SetForegroundWindow(hwnd);
        if (await WaitForAsync(() => NativeMethods.GetForegroundWindow() == hwnd, 160).ConfigureAwait(true))
            return true;

        var currentThread = NativeMethods.GetCurrentThreadId();
        var foreground = NativeMethods.GetForegroundWindow();
        var foregroundThread = foreground == IntPtr.Zero
            ? 0
            : NativeMethods.GetWindowThreadProcessId(foreground, out _);
        var targetThread = NativeMethods.GetWindowThreadProcessId(hwnd, out _);
        var attachedForeground = false;
        var attachedTarget = false;
        if (foregroundThread != 0 && foregroundThread != currentThread)
            attachedForeground = NativeMethods.AttachThreadInput(currentThread, foregroundThread, true);
        if (targetThread != 0 && targetThread != currentThread && targetThread != foregroundThread)
            attachedTarget = NativeMethods.AttachThreadInput(currentThread, targetThread, true);
        try
        {
            if (wasIconic || NativeMethods.IsIconic(hwnd))
                NativeMethods.ShowWindowAsync(hwnd, NativeMethods.SW_RESTORE);
            if (!NativeMethods.IsWindowVisible(hwnd))
                NativeMethods.ShowWindowAsync(hwnd, NativeMethods.SW_SHOW);

            NativeMethods.BringWindowToTop(hwnd);
            NativeMethods.SetForegroundWindow(hwnd);
            NativeMethods.SetActiveWindow(hwnd);
            NativeMethods.SetFocus(hwnd);
            NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_SHOWWINDOW);
            if (await WaitForAsync(() => NativeMethods.GetForegroundWindow() == hwnd, 240).ConfigureAwait(true))
                return true;

            NativeMethods.SwitchToThisWindow(hwnd, true);
            if (await WaitForAsync(() => NativeMethods.GetForegroundWindow() == hwnd, 190).ConfigureAwait(true))
                return true;

            NativeMethods.SetForegroundWindow(hwnd);
            return await WaitForAsync(() => NativeMethods.GetForegroundWindow() == hwnd, 160).ConfigureAwait(true);
        }
        finally
        {
            if (attachedTarget)
                NativeMethods.AttachThreadInput(currentThread, targetThread, false);
            if (attachedForeground)
                NativeMethods.AttachThreadInput(currentThread, foregroundThread, false);
        }
    }

    private static async Task<bool> WaitForAsync(Func<bool> condition, int timeoutMs)
    {
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            if (condition())
                return true;
            if (stopwatch.ElapsedMilliseconds >= timeoutMs)
                return false;
            await Task.Delay(20).ConfigureAwait(true);
        }
    }
}
