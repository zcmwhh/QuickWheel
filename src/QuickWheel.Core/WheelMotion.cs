namespace QuickWheel.Core;

/// <summary>
/// Deterministic one-shot selection motion curves used by the wheel renderer. Keeping the
/// curves in Core makes the spring/overshoot and fade timings unit-testable without WPF.
/// </summary>
public static class WheelMotion
{
    public const double SelectionDurationSeconds = 0.34;
    public const double IconScaleGain = 0.085;
    public const double IconLiftDip = 3.0;
    public const double GlowOpacity = 0.55;
    public const double RippleExtraDip = 18.0;
    public const double RippleMaxOpacity = 0.38;

    public static double Clamp01(double progress)
        => double.IsFinite(progress) ? Math.Clamp(progress, 0.0, 1.0) : 0.0;

    public static double EaseOutCubic(double progress)
    {
        var p = Clamp01(progress);
        var inverse = 1.0 - p;
        return 1.0 - inverse * inverse * inverse;
    }

    /// <summary>Ease-out-back: starts at 0, overshoots slightly, settles at 1.</summary>
    public static double SpringBack(double progress)
    {
        var p = Clamp01(progress);
        const double c1 = 1.70158;
        const double c3 = c1 + 1.0;
        var x = p - 1.0;
        return 1.0 + c3 * x * x * x + c1 * x * x;
    }

    public static double IconScale(double progress)
        => 1.0 + IconScaleGain * SpringBack(progress);

    public static double IconLift(double progress)
        => IconLiftDip * EaseOutCubic(progress);

    public static double GlowAlpha(double progress)
        => GlowOpacity * EaseOutCubic(progress);

    public static double RippleRadius(double progress, double baseRadiusDip)
        => baseRadiusDip + RippleExtraDip * EaseOutCubic(progress);

    public static double RippleAlpha(double progress)
    {
        var p = Clamp01(progress);
        return p >= 1.0 ? 0.0 : RippleMaxOpacity * (1.0 - p);
    }
}
