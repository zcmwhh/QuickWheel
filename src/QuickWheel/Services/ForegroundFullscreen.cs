using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using QuickWheel.Core;
using QuickWheel.Native;

namespace QuickWheel.Services;

/// <summary>
/// Conservative foreground-fullscreen check used to skip the expensive desktop capture for
/// full-screen games/videos. A normal maximized window leaves the taskbar strip uncovered and
/// therefore does not count. Shell/desktop windows and our own process never count.
/// </summary>
internal static class ForegroundFullscreen
{
    private static readonly HashSet<string> ShellClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
    };

    public static bool IsForegroundLikelyFullscreen()
    {
        try
        {
            // D3D exclusive fullscreen can be reported directly by the shell. Other full-screen
            // windows (borderless games, F11 browsers, videos) are recognized by their rect.
            if (NativeMethods.SHQueryUserNotificationState(out var notificationState) == 0 &&
                notificationState == 3) // QUNS_RUNNING_D3D_FULL_SCREEN
                return true;

            var foreground = NativeMethods.GetForegroundWindow();
            if (foreground == IntPtr.Zero || !NativeMethods.IsWindow(foreground) ||
                NativeMethods.IsIconic(foreground))
                return false;

            NativeMethods.GetWindowThreadProcessId(foreground, out var foregroundPid);
            if (foregroundPid == (uint)Environment.ProcessId)
                return false;

            var className = new StringBuilder(256);
            NativeMethods.GetClassNameW(foreground, className, className.Capacity);
            if (ShellClasses.Contains(className.ToString()))
                return false;

            var monitor = NativeMethods.MonitorFromWindow(foreground, NativeMethods.MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero)
                return false;
            var monitorInfo = new NativeMethods.MonitorInfo
            {
                CbSize = Marshal.SizeOf<NativeMethods.MonitorInfo>(),
            };
            if (!NativeMethods.GetMonitorInfoW(monitor, ref monitorInfo) ||
                !NativeMethods.GetWindowRect(foreground, out var windowRect))
                return false;

            var m = monitorInfo.RcMonitor;
            return FullscreenHeuristics.CoversMonitor(
                windowRect.Left, windowRect.Top, windowRect.Right, windowRect.Bottom,
                m.Left, m.Top, m.Right, m.Bottom);
        }
        catch
        {
            // Never let a cosmetic heuristic prevent the wheel from showing.
            return false;
        }
    }
}
