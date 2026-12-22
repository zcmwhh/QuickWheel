using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

namespace QuickWheel.Services;

internal enum ElevationRestartOutcome
{
    Started,
    Cancelled,
    Failed,
    AlreadyElevated,
}

/// <summary>
/// Optional, user-consented elevation used when a higher-integrity window (for example
/// Task Manager) is in the foreground. Windows input hooks owned by a Medium-integrity
/// process are not called for input destined to a High-integrity foreground window.
/// The default QuickWheel process stays unelevated; this helper only requests UAC when the
/// user explicitly chooses the tray menu command.
/// </summary>
internal static class ElevationService
{
    public static bool IsElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static ElevationRestartOutcome TryStartElevatedRestart(out string? error)
    {
        error = null;
        if (IsElevated())
            return ElevationRestartOutcome.AlreadyElevated;

        var executable = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
        {
            error = "找不到 QuickWheel.exe 的实际运行路径。";
            return ElevationRestartOutcome.Failed;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                Arguments = $"--elevated-replace {Environment.ProcessId}",
                WorkingDirectory = Environment.CurrentDirectory,
                UseShellExecute = true,
                Verb = "runas",
            };
            var child = Process.Start(startInfo);
            if (child is null)
            {
                error = "未能启动管理员实例。";
                return ElevationRestartOutcome.Failed;
            }
            return ElevationRestartOutcome.Started;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // The user declined the UAC prompt. Leave the current process untouched.
            return ElevationRestartOutcome.Cancelled;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return ElevationRestartOutcome.Failed;
        }
    }

    /// <summary>Waits for the old process to release the single-instance mutex.</summary>
    public static async Task<bool> WaitForProcessExitAsync(int processId, TimeSpan timeout)
    {
        if (processId <= 0)
            return true;
        try
        {
            using var process = Process.GetProcessById(processId);
            using var cancellation = new CancellationTokenSource(timeout);
            await process.WaitForExitAsync(cancellation.Token).ConfigureAwait(true);
            return true;
        }
        catch (ArgumentException)
        {
            return true; // Already exited.
        }
        catch (InvalidOperationException)
        {
            return true; // Exited while its handle was being opened.
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
