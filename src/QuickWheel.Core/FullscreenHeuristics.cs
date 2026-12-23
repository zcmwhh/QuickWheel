using System;

namespace QuickWheel.Core;

/// <summary>Pure geometry rule used to recognise a foreground window that covers a whole monitor.</summary>
public static class FullscreenHeuristics
{
    public const int DefaultTolerancePx = 2;

    public static bool CoversMonitor(
        int windowLeft, int windowTop, int windowRight, int windowBottom,
        int monitorLeft, int monitorTop, int monitorRight, int monitorBottom,
        int tolerancePx = DefaultTolerancePx)
    {
        if (windowRight <= windowLeft || windowBottom <= windowTop ||
            monitorRight <= monitorLeft || monitorBottom <= monitorTop)
            return false;
        var tolerance = Math.Max(0, tolerancePx);
        return windowLeft <= monitorLeft + tolerance &&
               windowTop <= monitorTop + tolerance &&
               windowRight >= monitorRight - tolerance &&
               windowBottom >= monitorBottom - tolerance;
    }
}
