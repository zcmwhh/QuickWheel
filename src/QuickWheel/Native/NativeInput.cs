using System;
using System.Runtime.InteropServices;
using QuickWheel.Core;
using QuickWheel.Services;

namespace QuickWheel.Native;

/// <summary>
/// Replays the trigger as an ordinary short tap when it is released before the long-press
/// threshold. Every synthetic event carries a private marker so the low-level hook passes
/// it through without re-triggering itself.
/// </summary>
internal static class NativeInput
{
    public static void ReplayShortTap(HotkeyOption option)
    {
        switch (option.Id)
        {
            case "CapsLock":
                SendKeyboardTap(NativeMethods.VK_CAPITAL, extended: false);
                break;
            case "RightAlt":
                SendKeyboardTap(NativeMethods.VK_MENU, extended: true);
                break;
            case "F8":
                SendKeyboardTap(0x77, extended: false);
                break;
            case "F9":
                SendKeyboardTap(0x78, extended: false);
                break;
            case "F10":
                SendKeyboardTap(0x79, extended: false);
                break;
            case "MiddleMouse":
                SendMouseClick(isMiddle: true, xButton: 0);
                break;
            case "XButton1":
                SendMouseClick(isMiddle: false, xButton: 1);
                break;
            case "XButton2":
                SendMouseClick(isMiddle: false, xButton: 2);
                break;
        }
    }

    private static void SendKeyboardTap(ushort vk, bool extended)
    {
        var scan = (ushort)NativeMethods.MapVirtualKeyW(vk, 0);
        var flags = extended ? NativeMethods.KEYEVENTF_EXTENDEDKEY : 0u;
        var inputs = new[]
        {
            new NativeMethods.Input
            {
                Type = NativeMethods.INPUT_KEYBOARD,
                U = new NativeMethods.InputUnion
                {
                    Keyboard = new NativeMethods.KeyboardInput
                    {
                        Vk = vk,
                        Scan = scan,
                        DwFlags = flags,
                        DwExtraInfo = NativeMethods.SyntheticTapMarker,
                    },
                },
            },
            new NativeMethods.Input
            {
                Type = NativeMethods.INPUT_KEYBOARD,
                U = new NativeMethods.InputUnion
                {
                    Keyboard = new NativeMethods.KeyboardInput
                    {
                        Vk = vk,
                        Scan = scan,
                        DwFlags = flags | NativeMethods.KEYEVENTF_KEYUP,
                        DwExtraInfo = NativeMethods.SyntheticTapMarker,
                    },
                },
            },
        };
        Send(inputs);
    }

    private static void SendMouseClick(bool isMiddle, int xButton)
    {
        uint downFlags, upFlags, mouseData;
        if (isMiddle)
        {
            downFlags = NativeMethods.MOUSEEVENTF_MIDDLEDOWN;
            upFlags = NativeMethods.MOUSEEVENTF_MIDDLEUP;
            mouseData = 0;
        }
        else
        {
            downFlags = NativeMethods.MOUSEEVENTF_XDOWN;
            upFlags = NativeMethods.MOUSEEVENTF_XUP;
            mouseData = (uint)(xButton & 0xFFFF) << 16;
        }

        var inputs = new[]
        {
            MouseInput(downFlags, mouseData),
            MouseInput(upFlags, mouseData),
        };
        Send(inputs);
    }

    private static NativeMethods.Input MouseInput(uint flags, uint mouseData) => new()
    {
        Type = NativeMethods.INPUT_MOUSE,
        U = new NativeMethods.InputUnion
        {
            Mouse = new NativeMethods.MouseInput
            {
                DwFlags = flags,
                MouseData = mouseData,
                DwExtraInfo = NativeMethods.SyntheticTapMarker,
            },
        },
    };

    private static void Send(NativeMethods.Input[] inputs)
    {
        var size = Marshal.SizeOf<NativeMethods.Input>();
        var sent = NativeMethods.SendInput((uint)inputs.Length, inputs, size);
        if (sent != inputs.Length)
            Log.Warn($"重放短按输入失败：SendInput 返回 {sent}/{inputs.Length}，Win32={Marshal.GetLastWin32Error()}");
    }
}
