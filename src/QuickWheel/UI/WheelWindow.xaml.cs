using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using QuickWheel.Core;
using QuickWheel.Native;
using QuickWheel.Services;

namespace QuickWheel.UI;

internal sealed record WheelBackdropCapture(
    ImageSource? Image,
    double ExtentDip,
    bool SkippedForFullscreen,
    long CaptureMs,
    string? Error);

/// <summary>
/// The transparent, never-activated overlay that hosts the radial control. Both modes use a
/// click-through layered window. ScreenCenter fills the primary screen so the wheel's own
/// center is the screen center; a tiny non-layered <see cref="CursorGuardWindow"/> at the
/// captured cursor point owns the hidden cursor while the wheel is open.
/// </summary>
public partial class WheelWindow : Window
{
    private const double PaddingDip = 54.0;
    private readonly WindowInteropHelper _interopHelper;
    private readonly CursorGuardWindow _cursorGuard = new();
    private bool _cursorHiddenByOverlay;

    public WheelWindow()
    {
        InitializeComponent();
        _interopHelper = new WindowInteropHelper(this);
        Closed += (_, _) => EndCursorCapture();
    }

    public IntPtr Handle => _interopHelper.Handle;
    internal int WheelSelectedIndex => Wheel.SelectedIndex;
    internal bool IsWheelActive => IsActive;
    internal bool CursorHiddenByOverlay => _cursorHiddenByOverlay && _cursorGuard.IsShown;
    internal bool IsSelectionAnimating => Wheel.IsSelectionAnimating;

    private void ApplyOverlayStyle()
    {
        var handle = Handle;
        if (handle == IntPtr.Zero)
            return;
        var style = NativeMethods.GetWindowLongPtrW(handle, NativeMethods.GWL_EXSTYLE).ToInt64();
        style |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TRANSPARENT;
        style &= ~NativeMethods.WS_EX_APPWINDOW;
        NativeMethods.SetWindowLongPtrW(handle, NativeMethods.GWL_EXSTYLE, new IntPtr(style));
    }

    internal async Task<WheelBackdropCapture> PrepareBackdropAsync(
        NativeMethods.NativePoint wheelCenterPx,
        double dpiScale,
        double radiusDip)
    {
        var extentDip = radiusDip + BackdropBlur.CaptureMarginDip;
        if (ForegroundFullscreen.IsForegroundLikelyFullscreen())
        {
            // Capturing the screen while a game is in accelerated fullscreen can force a GPU
            // readback and stall both the game and our UI thread. Use the already-supported
            // pastel glass fallback instead; normal windows keep the real frosted backdrop.
            Log.Info($"EVENT BACKDROP_SKIPPED reason=foreground-fullscreen extentDip={extentDip:0}");
            return new WheelBackdropCapture(null, extentDip, true, 0, null);
        }

        var stopwatch = Stopwatch.StartNew();
        string? error = null;
        ImageSource? backdrop = null;
        try
        {
            // GDI screen capture + box blur are CPU/GPU-readback heavy. Run them on a worker
            // so the WPF UI thread (and the low-level input hooks it services) stay responsive.
            backdrop = await Task.Run(() =>
            {
                var captured = BackdropBlur.TryCapture(wheelCenterPx.X, wheelCenterPx.Y, extentDip, dpiScale,
                    out var captureError);
                error = captureError;
                return captured;
            }).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        stopwatch.Stop();
        if (backdrop is null)
            Log.Warn($"WARN BACKDROP_CAPTURE_UNAVAILABLE extentDip={extentDip:0} captureMs={stopwatch.ElapsedMilliseconds} reason={error ?? "unknown"}");
        else
            Log.Info($"EVENT BACKDROP_BLURRED extentDip={extentDip:0} captureMs={stopwatch.ElapsedMilliseconds} async=true");
        return new WheelBackdropCapture(backdrop, extentDip, false, stopwatch.ElapsedMilliseconds, error);
    }

    internal void ShowWheel(
        WheelPage page,
        int pageIndex,
        int pageCount,
        NativeMethods.NativePoint wheelCenterPx,
        double dpiScale,
        double radiusDip,
        double deadZoneDip,
        string wheelMode,
        WheelBackdropCapture backdrop)
    {
        EndCursorCapture();
        var screenCenterMode = string.Equals(wheelMode, WheelModes.ScreenCenter, StringComparison.OrdinalIgnoreCase);
        // The capture was already prepared asynchronously before this overlay is shown.
        Wheel.SetBackdrop(backdrop.Image, backdrop.ExtentDip);
        Wheel.SetAnimationPreviewProgress(null);
        Wheel.Radius = radiusDip;
        Wheel.DeadZone = deadZoneDip;
        Wheel.IsPreview = false;
        ApplyPage(page, pageIndex, pageCount);
        Root.IsHitTestVisible = false;
        Root.Background = Brushes.Transparent;
        ApplyOverlayStyle();

        if (screenCenterMode)
        {
            var screenWidthPx = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN);
            var screenHeightPx = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN);
            if (screenWidthPx <= 0 || screenHeightPx <= 0)
                throw new InvalidOperationException("无法读取主屏幕尺寸，不能显示居中轮盘。");

            Width = screenWidthPx / dpiScale;
            Height = screenHeightPx / dpiScale;
            Left = 0;
            Top = 0;

            if (!IsVisible)
                Show();

            NativeMethods.SetWindowPos(
                Handle,
                NativeMethods.HWND_TOPMOST,
                0,
                0,
                screenWidthPx,
                screenHeightPx,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW |
                NativeMethods.SWP_NOOWNERZORDER | NativeMethods.SWP_FRAMECHANGED);

            Log.Info($"EVENT WHEEL_WINDOW_SHOWN mode=ScreenCenter center={wheelCenterPx.X},{wheelCenterPx.Y} window=0,0,{screenWidthPx},{screenHeightPx} dpi={dpiScale:0.##}");
        }
        else
        {
            var sizeDip = 2.0 * (radiusDip + PaddingDip);
            var sizePx = (int)Math.Round(sizeDip * dpiScale);
            Width = sizeDip;
            Height = sizeDip;
            Left = wheelCenterPx.X / dpiScale - sizeDip / 2.0;
            Top = wheelCenterPx.Y / dpiScale - sizeDip / 2.0;

            if (!IsVisible)
                Show();

            var x = wheelCenterPx.X - sizePx / 2;
            var y = wheelCenterPx.Y - sizePx / 2;
            NativeMethods.SetWindowPos(
                Handle,
                NativeMethods.HWND_TOPMOST,
                x,
                y,
                sizePx,
                sizePx,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW |
                NativeMethods.SWP_NOOWNERZORDER | NativeMethods.SWP_FRAMECHANGED);
            Log.Info($"EVENT WHEEL_WINDOW_SHOWN mode=CursorFollow center={wheelCenterPx.X},{wheelCenterPx.Y} window={x},{y},{sizePx},{sizePx} dpi={dpiScale:0.##}");
        }

        // Reset the base value, then animate the rendered copy from nearly invisible to full.
        Wheel.BeginAnimation(WheelControl.OpenProgressProperty, null);
        Wheel.OpenProgress = 1.0;
        if (!backdrop.SkippedForFullscreen)
        {
            var animation = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(135))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop,
            };
            Wheel.BeginAnimation(WheelControl.OpenProgressProperty, animation);
        }
    }

    /// <summary>
    /// Starts hiding the visible cursor now that the wheel is on screen and the low-level hook
    /// is capturing movements. The guard is a plain, non-layered 1x1 window at the original
    /// cursor point; it is the only reliable way to own the hidden cursor over a layered WPF UI.
    /// </summary>
    internal void ShowCursorGuard(NativeMethods.NativePoint cursorPointPx)
    {
        if (!IsVisible)
            throw new InvalidOperationException("轮盘窗口尚未显示，不能开始隐藏光标。");
        _cursorGuard.ShowAt(cursorPointPx);
        _cursorHiddenByOverlay = true;
    }

    internal void SetSelectedIndex(int index)
    {
        Wheel.SelectedIndex = index;
    }

    /// <summary>Replaces the sectors in-place when the user cycles to the next wheel page.</summary>
    internal void UpdatePage(WheelPage page, int pageIndex, int pageCount)
    {
        ApplyPage(page, pageIndex, pageCount);
        Wheel.BeginAnimation(WheelControl.OpenProgressProperty, null);
        Wheel.OpenProgress = 1.0;
        var animation = new DoubleAnimation(0.94, 1.0, TimeSpan.FromMilliseconds(95))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop,
        };
        Wheel.BeginAnimation(WheelControl.OpenProgressProperty, animation);
    }

    private void ApplyPage(WheelPage page, int pageIndex, int pageCount)
    {
        Wheel.SelectedIndex = -1;
        Wheel.Items = page.Items;
        Wheel.SetPageInfo(page.Title, pageIndex, pageCount);
        if (page.Kind == WheelPageKind.Shortcuts)
        {
            Wheel.EmptyTitle = "还没有系统快捷方式";
            Wheel.EmptyHint = "在设置里编辑第二个圆盘";
        }
        else
        {
            Wheel.EmptyTitle = "未找到任务栏应用";
            Wheel.EmptyHint = "请固定或打开应用后再试";
        }
    }

    /// <summary>Immediately makes the cursor visible again and destroys the guard window.</summary>
    internal void EndCursorCapture()
    {
        _cursorHiddenByOverlay = false;
        if (_cursorGuard.IsShown)
            _cursorGuard.Hide();
    }

    internal void HideWheel()
    {
        EndCursorCapture();
        if (!IsVisible)
            return;
        Wheel.BeginAnimation(WheelControl.OpenProgressProperty, null);
        Wheel.OpenProgress = 1.0;
        Wheel.CancelSelectionAnimation();
        Wheel.SetBackdrop(null, 0);
        Hide();
        Log.Info("EVENT WHEEL_WINDOW_HIDDEN");
    }
}
