namespace QuickWheel.Core;

public readonly record struct WheelSector(double CenterDegrees, double StartDegrees, double SweepDegrees);

/// <summary>
/// Shared geometry for both rendering and angle-based hit testing.
/// Angles use WPF/screen conventions: 0 degrees points right, 90 degrees points down.
/// The first item is always centered at the top and the remaining items run clockwise.
/// </summary>
public static class WheelMath
{
    public const double FirstCenterDegrees = -90.0;

    public static double NormalizeAngle(double degrees)
    {
        if (!double.IsFinite(degrees))
            return 0;
        var value = degrees % 360.0;
        return value < 0 ? value + 360.0 : value;
    }

    public static WheelSector GetSector(int index, int count)
    {
        if (count <= 0)
            throw new ArgumentOutOfRangeException(nameof(count));
        if (index < 0 || index >= count)
            throw new ArgumentOutOfRangeException(nameof(index));

        var sweep = 360.0 / count;
        var center = FirstCenterDegrees + index * sweep;
        return new WheelSector(
            NormalizeAngle(center),
            NormalizeAngle(center - sweep / 2.0),
            sweep);
    }

    public static double[] GetSeparatorAngles(int count)
    {
        if (count <= 1)
            return [];

        var sweep = 360.0 / count;
        var firstBoundary = FirstCenterDegrees - sweep / 2.0;
        var result = new double[count];
        for (var i = 0; i < count; i++)
            result[i] = NormalizeAngle(firstBoundary + i * sweep);
        return result;
    }

    /// <summary>
    /// Returns the sector index for a mouse displacement from the wheel center, or -1 when
    /// the pointer is still inside the center dead zone / there are no items.
    /// </summary>
    public static int GetSelectionIndex(double dx, double dy, int count, double deadZone)
    {
        if (count <= 0)
            return -1;
        if (!double.IsFinite(dx) || !double.IsFinite(dy) || !double.IsFinite(deadZone) || deadZone < 0)
            return -1;
        if (count == 1)
            return dx * dx + dy * dy < deadZone * deadZone ? -1 : 0;
        if (dx * dx + dy * dy < deadZone * deadZone)
            return -1;

        // Round away tiny atan2/cos/sin errors so exact cardinal boundaries map
        // deterministically (and belong to the next clockwise sector).
        var angle = NormalizeAngle(Math.Round(Math.Atan2(dy, dx) * 180.0 / Math.PI, 9));
        var sweep = 360.0 / count;
        var firstBoundary = NormalizeAngle(FirstCenterDegrees - sweep / 2.0);
        var offset = NormalizeAngle(angle - firstBoundary);
        var index = (int)Math.Floor(offset / sweep);
        return Math.Clamp(index, 0, count - 1);
    }

    public static double GetDistance(double dx, double dy) => Math.Sqrt(dx * dx + dy * dy);
}
