namespace QuickWheel.Core;

/// <summary>
/// A bounded virtual analogue stick driven by relative mouse movement. The accumulated
/// position is clamped to <see cref="MaxRadiusPx"/>; it never grows without bound. The stick
/// only changes when movement is added: after the user stops it holds its position, and
/// pulling back toward the centre reduces the deflection.
/// </summary>
public sealed class JoystickVector
{
    private double _x;
    private double _y;

    public JoystickVector(double maxRadiusPx)
    {
        if (!double.IsFinite(maxRadiusPx) || maxRadiusPx <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxRadiusPx));
        MaxRadiusPx = maxRadiusPx;
    }

    public double MaxRadiusPx { get; }
    public double X => _x;
    public double Y => _y;
    public double Magnitude => Math.Sqrt(_x * _x + _y * _y);

    public void Reset()
    {
        _x = 0;
        _y = 0;
    }

    /// <summary>
    /// Adds one relative mouse delta and clamps the resulting position to the stick's rim.
    /// Returns true when the position changed.
    /// </summary>
    public bool Add(int dx, int dy)
    {
        if (dx == 0 && dy == 0)
            return false;
        var nextX = _x + dx;
        var nextY = _y + dy;
        var length = Math.Sqrt(nextX * nextX + nextY * nextY);
        if (length > MaxRadiusPx)
        {
            nextX = nextX / length * MaxRadiusPx;
            nextY = nextY / length * MaxRadiusPx;
        }
        _x = nextX;
        _y = nextY;
        return true;
    }
}
