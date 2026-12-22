using System;
using System.Runtime.InteropServices;

namespace QuickWheel.Native;

/// <summary>
/// Input used only by the built-in acceptance self-test. Unlike the short-tap replay in
/// NativeInput, these events carry no private marker, so the real low-level hook sees them
/// exactly like input coming from a physical keyboard or mouse.
/// </summary>
internal static class NativeTestInput
{
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;

    public static void KeyDown(ushort vk, bool extended = false) => SendKey(vk, extended, isUp: false);
    public static void KeyUp(ushort vk, bool extended = false) => SendKey(vk, extended, isUp: true);

    public static void RightButtonDown() => SendMouse(MOUSEEVENTF_RIGHTDOWN);
    public static void RightButtonUp() => SendMouse(MOUSEEVENTF_RIGHTUP);
    public static void LeftButtonDown() => SendMouse(MOUSEEVENTF_LEFTDOWN);
    public static void LeftButtonUp() => SendMouse(MOUSEEVENTF_LEFTUP);

    public static void MoveRelative(int dx, int dy)
    {
        var input = new NativeMethods.Input
        {
            Type = NativeMethods.INPUT_MOUSE,
            U = new NativeMethods.InputUnion
            {
                Mouse = new NativeMethods.MouseInput
                {
                    Dx = dx,
                    Dy = dy,
                    DwFlags = NativeMethods.MOUSEEVENTF_MOVE,
                    DwExtraInfo = 0,
                },
            },
        };
        Send([input], "relative mouse movement");
    }

    private static void SendKey(ushort vk, bool extended, bool isUp)
    {
        var flags = isUp ? NativeMethods.KEYEVENTF_KEYUP : 0u;
        if (extended)
            flags |= NativeMethods.KEYEVENTF_EXTENDEDKEY;
        var input = new NativeMethods.Input
        {
            Type = NativeMethods.INPUT_KEYBOARD,
            U = new NativeMethods.InputUnion
            {
                Keyboard = new NativeMethods.KeyboardInput
                {
                    Vk = vk,
                    Scan = (ushort)NativeMethods.MapVirtualKeyW(vk, 0),
                    DwFlags = flags,
                    DwExtraInfo = 0,
                },
            },
        };
        Send([input], "keyboard");
    }

    private static void SendMouse(uint flags)
    {
        var input = new NativeMethods.Input
        {
            Type = NativeMethods.INPUT_MOUSE,
            U = new NativeMethods.InputUnion
            {
                Mouse = new NativeMethods.MouseInput
                {
                    DwFlags = flags,
                    DwExtraInfo = 0,
                },
            },
        };
        Send([input], "mouse");
    }

    private static void Send(NativeMethods.Input[] inputs, string kind)
    {
        var size = Marshal.SizeOf<NativeMethods.Input>();
        var sent = NativeMethods.SendInput((uint)inputs.Length, inputs, size);
        if (sent != inputs.Length)
            throw new InvalidOperationException($"测试输入发送失败（{kind}）：{sent}/{inputs.Length}，Win32={Marshal.GetLastWin32Error()}");
    }
}
