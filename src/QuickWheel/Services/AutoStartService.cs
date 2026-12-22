using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using Microsoft.Win32;
using QuickWheel.Core;

namespace QuickWheel.Services;

/// <summary>
/// Per-user startup management. Normal mode uses the current user's HKCU Run entry (no
/// elevation). Admin mode uses the single "QuickWheel Autostart" task (ONLOGON + HIGHEST),
/// which requires elevation; a medium-integrity QuickWheel starts the same executable with
/// "--autostart-apply" through runas and waits for that helper. No HKLM or other tasks.
/// </summary>
internal static class AutoStartService
{
    public const string TaskName = "QuickWheel Autostart";
    public const string NormalRunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string NormalRunValueName = "QuickWheel";
    private static readonly TimeSpan HelperTimeout = TimeSpan.FromSeconds(45);

    public static bool IsTaskRegistered()
        => RunSchtasks("/Query", "/TN", TaskName).ExitCode == 0;

    public static bool IsTaskCurrent(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return false;
        var result = RunSchtasks("/Query", "/TN", TaskName, "/XML");
        if (result.ExitCode != 0)
            return false;
        var escapedPath = SecurityElement.Escape(exePath) ?? exePath;
        return result.StdOut.Contains($"<Command>{exePath}</Command>", StringComparison.OrdinalIgnoreCase) ||
               result.StdOut.Contains($"<Command>\"{exePath}\"</Command>", StringComparison.OrdinalIgnoreCase) ||
               result.StdOut.Contains($"<Command>{escapedPath}</Command>", StringComparison.OrdinalIgnoreCase) ||
               result.StdOut.Contains($"<Command>\"{escapedPath}\"</Command>", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsNormalStartupRegistered()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(NormalRunSubKey, writable: false);
            return key?.GetValue(NormalRunValueName) is string value && !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsNormalStartupCurrent(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(NormalRunSubKey, writable: false);
            if (key?.GetValue(NormalRunValueName) is not string value)
                return false;
            return string.Equals(Unquote(value), Unquote(exePath), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Create or remove only the QuickWheel value in HKCU Run. No administrator needed.</summary>
    public static bool SetNormalStartup(bool enabled, string exePath, out string? error)
    {
        error = null;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(NormalRunSubKey, writable: true);
            if (key is null)
            {
                error = "无法打开当前用户的启动项注册表键。";
                return false;
            }
            if (enabled)
            {
                if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                {
                    error = "找不到当前 QuickWheel.exe，无法设置开机自启动。";
                    return false;
                }
                key.SetValue(NormalRunValueName, $"\"{exePath}\"", RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(NormalRunValueName, throwOnMissingValue: false);
            }
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            error = ex.Message;
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool IsStartupCurrent(string mode, string exePath)
    {
        var canonical = StartupModes.Normalize(mode);
        if (canonical == StartupModes.Normal)
            return IsNormalStartupCurrent(exePath) && !IsTaskRegistered();
        if (canonical == StartupModes.None)
            return !IsNormalStartupRegistered() && !IsTaskRegistered();
        return !IsNormalStartupRegistered() && IsTaskCurrent(exePath);
    }

    /// <summary>
    /// Makes both per-user startup registrations match the requested mode. Normal uses only
    /// HKCU; Admin creates the elevated task and may start a runas helper; None removes both.
    /// Returns false with an error when the user cancels UAC, a registry write fails, or the
    /// helper times out.
    /// </summary>
    public static bool EnsureState(string mode, string exePath, bool elevated, out string? error)
    {
        error = null;
        var canonical = StartupModes.Normalize(mode);
        if (canonical == StartupModes.Normal)
        {
            if (!SetNormalStartup(true, exePath, out error))
                return false;
            return EnsureAdminTask(false, exePath, elevated, out error);
        }
        if (canonical == StartupModes.None)
        {
            if (!SetNormalStartup(false, exePath, out error))
                return false;
            return EnsureAdminTask(false, exePath, elevated, out error);
        }

        if (!SetNormalStartup(false, exePath, out error))
            return false;
        return EnsureAdminTask(true, exePath, elevated, out error);
    }

    private static bool EnsureAdminTask(bool enabled, string exePath, bool elevated, out string? error)
    {
        error = null;
        if (enabled)
        {
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            {
                error = "找不到当前 QuickWheel.exe，无法设置开机自启动。";
                return false;
            }
            if (IsTaskCurrent(exePath))
                return true;
            return elevated
                ? ApplyDirect(true, exePath, out error)
                : TryRunElevatedHelper(true, exePath, out error);
        }

        if (!IsTaskRegistered())
            return true;
        return elevated
            ? ApplyDirect(false, exePath, out error)
            : TryRunElevatedHelper(false, exePath, out error);
    }

    private static string Unquote(string value) => value.Trim().Trim('"');

    /// <summary>Runs the Task Scheduler operation in the current (already elevated) process.</summary>
    public static bool ApplyDirect(bool enabled, string exePath, out string? error)
    {
        error = null;
        if (enabled)
        {
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            {
                error = "找不到当前 QuickWheel.exe，无法设置开机自启动。";
                return false;
            }
            var result = RunSchtasks(
                "/Create", "/TN", TaskName, "/SC", "ONLOGON", "/RL", "HIGHEST",
                "/TR", $"\"{exePath}\"", "/F");
            if (result.ExitCode != 0)
            {
                error = Describe("创建开机自启动任务失败", result);
                return false;
            }
            return true;
        }

        if (!IsTaskRegistered())
            return true;
        var delete = RunSchtasks("/Delete", "/TN", TaskName, "/F");
        if (delete.ExitCode != 0)
        {
            error = Describe("移除开机自启动任务失败", delete);
            return false;
        }
        return true;
    }

    private static bool TryRunElevatedHelper(bool enabled, string exePath, out string? error)
    {
        error = null;
        var helperExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(helperExe) || !File.Exists(helperExe))
        {
            error = "找不到 QuickWheel.exe 的实际路径，无法请求管理员授权。";
            return false;
        }

        var arguments = enabled
            ? $"--autostart-apply enable \"{exePath}\""
            : "--autostart-apply disable";
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = helperExe,
                Arguments = arguments,
                WorkingDirectory = Environment.CurrentDirectory,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var helper = Process.Start(startInfo);
            if (helper is null)
            {
                error = "未能启动管理员授权的自启动设置进程。";
                return false;
            }
            if (!helper.WaitForExit((int)HelperTimeout.TotalMilliseconds))
            {
                try { helper.Kill(); } catch { }
                error = "管理员授权进程超时，开机自启动没有修改。";
                return false;
            }
            if (helper.ExitCode != 0)
            {
                error = $"管理员授权进程未能完成操作（返回码 {helper.ExitCode}）。";
                return false;
            }
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            error = "已取消管理员授权，开机自启动没有修改。";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static (int ExitCode, string StdOut, string StdErr) RunSchtasks(params string[] arguments)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "schtasks.exe"),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var argument in arguments)
                startInfo.ArgumentList.Add(argument);
            using var process = Process.Start(startInfo);
            if (process is null)
                return (-1, string.Empty, "无法启动任务计划程序命令行。");
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(20000))
            {
                try { process.Kill(); } catch { }
                return (-1, stdout, stderr + " 命令执行超时。");
            }
            return (process.ExitCode, stdout, stderr);
        }
        catch (Exception ex)
        {
            return (-1, string.Empty, ex.Message);
        }
    }

    private static string Describe(string prefix, (int ExitCode, string StdOut, string StdErr) result)
    {
        var detail = string.IsNullOrWhiteSpace(result.StdErr) ? result.StdOut.Trim() : result.StdErr.Trim();
        if (detail.Length > 300)
            detail = detail[..300];
        return string.IsNullOrEmpty(detail) ? $"{prefix}（返回码 {result.ExitCode}）。" : $"{prefix}：{detail}";
    }
}
