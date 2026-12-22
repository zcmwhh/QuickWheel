namespace QuickWheel.Core;

/// <summary>Deterministic cycling shared by any number of feature wheels.</summary>
public static class WheelPageCycle
{
    public static int Next(int currentIndex, int pageCount)
    {
        if (pageCount <= 0)
            return -1;
        var safeCurrent = Math.Clamp(currentIndex, 0, pageCount - 1);
        return (safeCurrent + 1) % pageCount;
    }
}
