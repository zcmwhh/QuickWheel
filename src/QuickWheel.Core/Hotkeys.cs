namespace QuickWheel.Core;

public enum HotkeyDevice
{
    Keyboard,
    Mouse,
}

public sealed record HotkeyOption(
    string Id,
    string DisplayName,
    string ShortDescription,
    HotkeyDevice Device)
{
    public string ShortName
    {
        get
        {
            var name = DisplayName;
            if (name.StartsWith("长按", System.StringComparison.Ordinal))
                name = name[2..].Trim();
            return name;
        }
    }
}

/// <summary>
/// The deliberately small set of long-press triggers supported by the first release.
/// Keeping a curated list lets us suppress the trigger key cleanly and faithfully replay
/// short taps, without hijacking ordinary typing shortcuts.
/// </summary>
public static class Hotkeys
{
    public const string DefaultId = "CapsLock";

    public static IReadOnlyList<HotkeyOption> Options { get; } =
    [
        new("CapsLock", "长按 CapsLock", "按住 CapsLock 呼出，短按仍是大小写锁定", HotkeyDevice.Keyboard),
        new("RightAlt", "长按右 Alt", "按住右 Alt 呼出", HotkeyDevice.Keyboard),
        new("F8", "长按 F8", "按住 F8 呼出", HotkeyDevice.Keyboard),
        new("F9", "长按 F9", "按住 F9 呼出", HotkeyDevice.Keyboard),
        new("F10", "长按 F10", "按住 F10 呼出", HotkeyDevice.Keyboard),
        new("MiddleMouse", "长按鼠标中键", "按住鼠标中键呼出，短按仍是中键单击", HotkeyDevice.Mouse),
        new("XButton1", "长按鼠标侧键 1", "按住鼠标后退侧键呼出", HotkeyDevice.Mouse),
        new("XButton2", "长按鼠标侧键 2", "按住鼠标前进侧键呼出", HotkeyDevice.Mouse),
    ];

    public static bool TryGet(string? id, out HotkeyOption option)
    {
        option = Options.FirstOrDefault(o => string.Equals(o.Id, id, StringComparison.OrdinalIgnoreCase))
                 ?? Options[0];
        return id is not null && Options.Any(o => string.Equals(o.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsSupported(string? id) => TryGet(id, out _);

    public static string GetDisplayName(string? id) =>
        TryGet(id, out var option) ? option.DisplayName : Options[0].DisplayName;
}
