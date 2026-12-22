using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using QuickWheel.Native;

namespace QuickWheel.UI;

/// <summary>Shared light iOS-like palette and light title-bar helpers for the WPF windows.</summary>
internal static class UiTheme
{
    public static readonly Color AccentBlue = Color.FromRgb(10, 132, 255);
    public static readonly SolidColorBrush AccentBrush = Frozen(new SolidColorBrush(AccentBlue));
    public static readonly SolidColorBrush TextPrimaryBrush = Frozen(new SolidColorBrush(Color.FromRgb(20, 32, 48)));
    public static readonly SolidColorBrush TextSecondaryBrush = Frozen(new SolidColorBrush(Color.FromRgb(76, 95, 116)));
    public static readonly SolidColorBrush TextMutedBrush = Frozen(new SolidColorBrush(Color.FromRgb(107, 124, 144)));

    public static Brush CreateWindowBackground()
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
            GradientStops =
            {
                new GradientStop(Color.FromRgb(247, 251, 255), 0.0),
                new GradientStop(Color.FromRgb(232, 242, 253), 0.55),
                new GradientStop(Color.FromRgb(238, 234, 255), 1.0),
            },
        };
        brush.Freeze();
        return brush;
    }

    public static Brush CreatePreviewBackdrop()
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
            GradientStops =
            {
                new GradientStop(Color.FromRgb(204, 228, 255), 0.0),
                new GradientStop(Color.FromRgb(229, 218, 255), 0.48),
                new GradientStop(Color.FromRgb(255, 226, 240), 1.0),
            },
        };
        brush.Freeze();
        return brush;
    }

    public static void ApplyLightWindow(Window window)
    {
        window.Background = CreateWindowBackground();
        window.SourceInitialized += (_, _) => ApplyLightWindowChrome(window);
    }

    public static void ApplyLightWindowChrome(Window window)
    {
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero)
                return;
            var light = 0;
            NativeMethods.DwmSetWindowAttribute(handle, 20, ref light, sizeof(int));
            // Explicit caption/text colors make the light chrome consistent even when the
            // system appearance is set to dark mode (DWMWA_CAPTION_COLOR = 35, TEXT_COLOR = 36).
            var captionColor = 0x00FFFAF7;
            NativeMethods.DwmSetWindowAttribute(handle, 35, ref captionColor, sizeof(int));
            var captionTextColor = 0x00302014;
            NativeMethods.DwmSetWindowAttribute(handle, 36, ref captionTextColor, sizeof(int));
            var rounded = 2;
            NativeMethods.DwmSetWindowAttribute(handle, 33, ref rounded, sizeof(int));
        }
        catch
        {
            // Light title bar / rounded corners are cosmetic and depend on the Windows version.
        }
    }

    private static SolidColorBrush Frozen(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }
}
