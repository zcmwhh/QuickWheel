using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using QuickWheel.Core;

namespace QuickWheel.Native;

/// <summary>
/// Global low-level keyboard + mouse hook. All callbacks run on the WPF UI thread that
/// installed the hooks. Only the configured trigger is captured; short taps are replayed by
/// the controller so normal typing and CapsLock behavior are preserved.
/// </summary>
internal sealed class HotkeyHook : IDisposable
{
    private readonly NativeMethods.HookProc _keyboardProc;
    private readonly NativeMethods.HookProc _mouseProc;
    private IntPtr _keyboardHook;
    private IntPtr _mouseHook;
    private HotkeyOption _trigger = Hotkeys.Options[0];
    private bool _capturing;
    private bool _triggerHeld;
    private bool _suppressRightUp;
    private bool _suppressEscapeUp;
    private bool _escapeHeld;
    private bool _pointerCapture;
    private NativeMethods.NativePoint _pointerCaptureOrigin;
    private bool _disposed;

    public HotkeyHook()
    {
        _keyboardProc = KeyboardHookProc;
        _mouseProc = MouseHookProc;
    }

    public event Action? TriggerPressed;
    public event Action? TriggerReleased;
    public event Action? CancelRequested;
    public event Action? NextWheelRequested;
    public event Action<int, int>? PointerMoved;

    public bool Capturing => _capturing;
    public bool IsInstalled => _keyboardHook != IntPtr.Zero && _mouseHook != IntPtr.Zero;
    public HotkeyOption Trigger => _trigger;
    public bool PointerCaptured => _pointerCapture;
    public int SuppressedRightUpCount { get; private set; }

    public void Install()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(HotkeyHook));
        if (IsInstalled)
            return;

        var module = NativeMethods.GetModuleHandleW(null);
        _keyboardHook = NativeMethods.SetWindowsHookExW(NativeMethods.WH_KEYBOARD_LL, _keyboardProc, module, 0);
        if (_keyboardHook == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法安装全局键盘钩子。");
        _mouseHook = NativeMethods.SetWindowsHookExW(NativeMethods.WH_MOUSE_LL, _mouseProc, module, 0);
        if (_mouseHook == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            NativeMethods.UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = IntPtr.Zero;
            throw new Win32Exception(error, "无法安装全局鼠标钩子。");
        }
    }

    public void SetTrigger(HotkeyOption option)
    {
        _trigger = option;
    }

    /// <summary>Cancels the current capture while the physical trigger remains held.</summary>
    public void CancelCapture()
    {
        _capturing = false;
    }

    /// <summary>
    /// While active, mouse moves are swallowed and converted into relative deltas. The hidden
    /// cursor is put back at <paramref name="origin"/> on every event so it never travels
    /// over (or activates hover in) desktop windows.
    /// </summary>
    public void StartPointerCapture(NativeMethods.NativePoint origin)
    {
        _pointerCaptureOrigin = origin;
        _pointerCapture = true;
    }

    public void StopPointerCapture()
    {
        _pointerCapture = false;
    }

    private IntPtr KeyboardHookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var data = Marshal.PtrToStructure<NativeMethods.KbdLlHookStruct>(lParam);
            if (data.DwExtraInfo != NativeMethods.SyntheticTapMarker)
            {
                var message = wParam.ToInt32();
                var isDown = message is NativeMethods.WM_KEYDOWN or NativeMethods.WM_SYSKEYDOWN;
                var isUp = message is NativeMethods.WM_KEYUP or NativeMethods.WM_SYSKEYUP;

                // Update cancel-bookkeeping, but never swallow a key-up: an unmatched up is
                // harmless to the foreground app, while swallowing it can leave the system's
                // async key state stuck and interfere with later input or cursor handling.
                if (data.VkCode == NativeMethods.VK_ESCAPE && _suppressEscapeUp && isUp)
                {
                    _suppressEscapeUp = false;
                    _escapeHeld = false;
                }

                if (isUp)
                {
                    if (IsKeyboardTrigger(data))
                    {
                        if (_triggerHeld)
                        {
                            _triggerHeld = false;
                            var wasCapturing = _capturing;
                            _capturing = false;
                            if (wasCapturing)
                                TriggerReleased?.Invoke();
                            return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
                        }
                    }

                    // Always let ordinary key-ups through; suppressing a key-up whose key-down
                    // happened before capture could leave a modifier stuck in the foreground app.
                    return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
                }

                if (isDown)
                {
                    if (IsKeyboardTrigger(data))
                    {
                        if (!_triggerHeld)
                        {
                            _triggerHeld = true;
                            if (!_capturing)
                            {
                                _capturing = true;
                                TriggerPressed?.Invoke();
                            }
                        }
                        return (IntPtr)1;
                    }

                    if (_capturing)
                    {
                        if (data.VkCode == NativeMethods.VK_ESCAPE)
                        {
                            if (!_escapeHeld)
                            {
                                _escapeHeld = true;
                                _suppressEscapeUp = true;
                                CancelRequested?.Invoke();
                            }
                            return (IntPtr)1;
                        }

                        // Keep the focused app calm while the wheel owns input. Key-ups still pass.
                        return (IntPtr)1;
                    }
                }
            }
        }

        return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    private IntPtr MouseHookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var data = Marshal.PtrToStructure<NativeMethods.MsLlHookStruct>(lParam);
            if (data.DwExtraInfo != NativeMethods.SyntheticTapMarker)
            {
                var message = wParam.ToInt32();
                if (message == NativeMethods.WM_MOUSEMOVE && _pointerCapture)
                {
                    var dx = data.Point.X - _pointerCaptureOrigin.X;
                    var dy = data.Point.Y - _pointerCaptureOrigin.Y;
                    NativeMethods.SetCursorPos(_pointerCaptureOrigin.X, _pointerCaptureOrigin.Y);
                    if (dx != 0 || dy != 0)
                        PointerMoved?.Invoke(dx, dy);
                    return (IntPtr)1;
                }

                if (message != NativeMethods.WM_MOUSEMOVE)
                {
                    if (message == NativeMethods.WM_LBUTTONDOWN && _capturing)
                    {
                        NextWheelRequested?.Invoke();
                        return (IntPtr)1;
                    }

                    if (message == NativeMethods.WM_RBUTTONDOWN && _capturing)
                    {
                        _suppressRightUp = true;
                        CancelRequested?.Invoke();
                        return (IntPtr)1;
                    }

                    if (message == NativeMethods.WM_RBUTTONUP && _suppressRightUp)
                    {
                        _suppressRightUp = false;
                        SuppressedRightUpCount++;
                        // RightButtonDown was consumed to cancel the wheel. Consume its matching
                        // up as well: many windows (including the desktop) open their context
                        // menu on WM_RBUTTONUP even without having seen the down event.
                        return (IntPtr)1;
                    }

                    if (TryMatchMouseTrigger(message, data.MouseData, out var isDown, out var isUp))
                    {
                        if (isDown)
                        {
                            if (!_triggerHeld)
                            {
                                _triggerHeld = true;
                                if (!_capturing)
                                {
                                    _capturing = true;
                                    TriggerPressed?.Invoke();
                                }
                            }
                            return (IntPtr)1;
                        }

                        if (isUp && _triggerHeld)
                        {
                            _triggerHeld = false;
                            var wasCapturing = _capturing;
                            _capturing = false;
                            if (wasCapturing)
                                TriggerReleased?.Invoke();
                            return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
                        }
                    }

                    if (_capturing)
                    {
                        // Button-ups always pass through, matching the keyboard rule: the
                        // matching down was swallowed, so the unpaired up is harmless, and
                        // passing it keeps button state from sticking down after cancellation.
                        if (message is NativeMethods.WM_LBUTTONUP or NativeMethods.WM_RBUTTONUP or
                            NativeMethods.WM_MBUTTONUP or NativeMethods.WM_XBUTTONUP)
                            return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
                        return (IntPtr)1;
                    }
                }
            }
        }

        return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private bool IsKeyboardTrigger(NativeMethods.KbdLlHookStruct data)
    {
        if (_trigger.Device != HotkeyDevice.Keyboard)
            return false;
        return _trigger.Id switch
        {
            "CapsLock" => data.VkCode == NativeMethods.VK_CAPITAL,
            "RightAlt" => data.VkCode == NativeMethods.VK_MENU && (data.Flags & NativeMethods.LLKHF_EXTENDED) != 0,
            "F8" => data.VkCode == 0x77,
            "F9" => data.VkCode == 0x78,
            "F10" => data.VkCode == 0x79,
            _ => false,
        };
    }

    private bool TryMatchMouseTrigger(int message, uint mouseData, out bool isDown, out bool isUp)
    {
        isDown = false;
        isUp = false;
        if (_trigger.Device != HotkeyDevice.Mouse)
            return false;

        if (_trigger.Id == "MiddleMouse")
        {
            isDown = message == NativeMethods.WM_MBUTTONDOWN;
            isUp = message == NativeMethods.WM_MBUTTONUP;
            return isDown || isUp;
        }

        var button = (int)(mouseData >> 16);
        var expected = _trigger.Id == "XButton1" ? 1 : 2;
        if ((_trigger.Id == "XButton1" || _trigger.Id == "XButton2") && button == expected)
        {
            isDown = message == NativeMethods.WM_XBUTTONDOWN;
            isUp = message == NativeMethods.WM_XBUTTONUP;
            return isDown || isUp;
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _pointerCapture = false;
        if (_keyboardHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = IntPtr.Zero;
        }
        if (_mouseHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
    }
}
