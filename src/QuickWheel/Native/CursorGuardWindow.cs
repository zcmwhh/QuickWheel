using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using QuickWheel.Services;

namespace QuickWheel.Native;

/// <summary>
/// A 1x1 non-layered, non-activating topmost window placed at the captured cursor position.
/// Layered WPF windows do not receive cursor ownership (SetCursor(NULL) there leaves the
/// visible cursor unchanged), while this plain popup does, so WM_SETCURSOR can hide the
/// cursor reliably. It is destroyed as soon as the wheel ends, which also restores visibility.
/// The low-level mouse hook keeps the physical pointer on this point and swallows input.
/// </summary>
internal sealed class CursorGuardWindow
{
    private const string ClassName = "QuickWheelCursorGuardWindow";
    private static readonly NativeMethods.WndProcDelegate GuardWndProc = WndProc;
    private static bool _classRegistered;
    private static IntPtr _classBrush;
    private IntPtr _hwnd;

    public bool IsShown => _hwnd != IntPtr.Zero;

    public void ShowAt(NativeMethods.NativePoint point)
    {
        EnsureClass();
        if (_hwnd != IntPtr.Zero)
            Hide();

        var exStyle = (uint)NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_TOPMOST | (uint)NativeMethods.WS_EX_NOACTIVATE;
        _hwnd = NativeMethods.CreateWindowExW(
            exStyle,
            ClassName,
            string.Empty,
            NativeMethods.WS_POPUP | NativeMethods.WS_VISIBLE,
            point.X,
            point.Y,
            1,
            1,
            IntPtr.Zero,
            IntPtr.Zero,
            NativeMethods.GetModuleHandleW(null),
            IntPtr.Zero);
        if (_hwnd == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法创建光标隐藏窗口。");

        NativeMethods.SetWindowPos(
            _hwnd,
            NativeMethods.HWND_TOPMOST,
            point.X,
            point.Y,
            1,
            1,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_NOOWNERZORDER);

        // Re-evaluate the cursor for the new topmost window and hide it immediately.
        NativeMethods.SetCursorPos(point.X, point.Y);
        Reassert();
        Log.Info($"EVENT CURSOR_GUARD_SHOWN point={point.X},{point.Y}");
    }

    public void Reassert()
    {
        if (_hwnd == IntPtr.Zero)
            return;
        NativeMethods.SendMessageW(_hwnd, NativeMethods.WM_SETCURSOR, _hwnd, new IntPtr(NativeMethods.HTCLIENT));
        NativeMethods.SetCursor(IntPtr.Zero);
    }

    public void Hide()
    {
        if (_hwnd == IntPtr.Zero)
            return;
        var arrow = NativeMethods.LoadCursorW(IntPtr.Zero, NativeMethods.IdcArrow);
        if (arrow != IntPtr.Zero)
            NativeMethods.SetCursor(arrow);
        NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_HIDE);
        NativeMethods.DestroyWindow(_hwnd);
        _hwnd = IntPtr.Zero;
        Log.Info("EVENT CURSOR_GUARD_HIDDEN");
    }

    private static void EnsureClass()
    {
        if (_classRegistered)
            return;

        _classBrush = NativeMethods.CreateSolidBrush(0x00202020);
        var wc = new NativeMethods.WndClassEx
        {
            CbSize = Marshal.SizeOf<NativeMethods.WndClassEx>(),
            Style = 0,
            LpfnWndProc = Marshal.GetFunctionPointerForDelegate(GuardWndProc),
            HInstance = NativeMethods.GetModuleHandleW(null),
            HIcon = IntPtr.Zero,
            HCursor = IntPtr.Zero,
            HbrBackground = _classBrush,
            LpszMenuName = null,
            LpszClassName = ClassName,
            HIconSm = IntPtr.Zero,
        };
        var atom = NativeMethods.RegisterClassExW(ref wc);
        if (atom == 0 && Marshal.GetLastWin32Error() != 1410)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法注册光标隐藏窗口类。");
        _classRegistered = true;
    }

    private static IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == NativeMethods.WM_SETCURSOR)
        {
            NativeMethods.SetCursor(IntPtr.Zero);
            return (IntPtr)1;
        }
        if (msg == NativeMethods.WM_MOUSEACTIVATE)
            return new IntPtr(NativeMethods.MA_NOACTIVATE);
        return NativeMethods.DefWindowProcW(hwnd, msg, wParam, lParam);
    }
}
