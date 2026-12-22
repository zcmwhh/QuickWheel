using QuickWheel.Native;

namespace QuickWheel.Services;

internal static class DpiHelper
{
    public static NativeMethods.NativePoint GetPrimaryScreenCenterPx()
    {
        var width = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN);
        var height = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN);
        if (width <= 0)
            width = 1920;
        if (height <= 0)
            height = 1080;
        return new NativeMethods.NativePoint { X = width / 2, Y = height / 2 };
    }

    public static double GetScaleForPoint(NativeMethods.NativePoint point)
    {
        try
        {
            var monitor = NativeMethods.MonitorFromPoint(point, NativeMethods.MONITOR_DEFAULTTONEAREST);
            if (monitor != System.IntPtr.Zero &&
                NativeMethods.GetDpiForMonitor(monitor, 0, out var dpiX, out _) == 0 &&
                dpiX > 0)
                return dpiX / 96.0;
        }
        catch
        {
            // Fall through to 100% scaling. The wheel still renders correctly at a slightly
            // different physical size on unusual display drivers.
        }
        return 1.0;
    }
}
