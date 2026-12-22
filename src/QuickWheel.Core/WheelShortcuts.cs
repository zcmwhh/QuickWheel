namespace QuickWheel.Core;

/// <summary>
/// One user-editable entry of the "system shortcuts" wheel. It is deliberately just a plain
/// command description so the same model can later be reused by other feature wheels.
/// </summary>
public sealed class WheelShortcut
{
    public string Name { get; set; } = string.Empty;
    public string Target { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
    public string IconPath { get; set; } = string.Empty;

    public WheelShortcut Clone() => new()
    {
        Name = Name,
        Target = Target,
        Arguments = Arguments,
        IconPath = IconPath,
    };
}

public static class WheelShortcuts
{
    public const int DefaultCount = 8;

    /// <summary>The default second wheel. Paths are expandable environment variables / shell names.</summary>
    public static List<WheelShortcut> CreateDefaults() =>
    [
        new()
        {
            Name = "此电脑",
            Target = "explorer.exe",
            Arguments = "shell:MyComputerFolder",
            IconPath = "shell:MyComputerFolder",
        },
        new()
        {
            Name = "回收站",
            Target = "explorer.exe",
            Arguments = "shell:RecycleBinFolder",
            IconPath = "shell:RecycleBinFolder",
        },
        new()
        {
            Name = "任务管理器",
            Target = "taskmgr.exe",
            IconPath = @"%SystemRoot%\System32\Taskmgr.exe",
        },
        new()
        {
            Name = "控制面板",
            Target = "control.exe",
            IconPath = @"%SystemRoot%\System32\control.exe",
        },
        new()
        {
            Name = "设置",
            Target = "ms-settings:",
            IconPath = @"%SystemRoot%\ImmersiveControlPanel\SystemSettings.exe",
        },
        new()
        {
            Name = "终端",
            Target = "cmd.exe",
            IconPath = @"%SystemRoot%\System32\cmd.exe",
        },
        new()
        {
            Name = "PowerShell",
            Target = "powershell.exe",
            IconPath = @"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe",
        },
        new()
        {
            Name = "设备管理器",
            Target = "mmc.exe",
            Arguments = @"%SystemRoot%\System32\devmgmt.msc",
            IconPath = @"%SystemRoot%\System32\devmgmt.msc",
        },
    ];

    public static WheelShortcut? SanitizeEntry(WheelShortcut? source)
    {
        if (source is null)
            return null;
        var target = Clip(source.Target, ConfigLimits.WheelShortcutTargetMaxLength);
        if (target.Length == 0)
            return null;
        var name = Clip(source.Name, ConfigLimits.WheelShortcutNameMaxLength);
        if (name.Length == 0)
            name = DeriveName(target);
        return new WheelShortcut
        {
            Name = name,
            Target = target,
            Arguments = Clip(source.Arguments, ConfigLimits.WheelShortcutArgumentsMaxLength),
            IconPath = Clip(source.IconPath, ConfigLimits.WheelShortcutIconPathMaxLength),
        };
    }

    public static List<string> ValidateList(IReadOnlyList<WheelShortcut>? items)
    {
        var errors = new List<string>();
        if (items is null)
        {
            errors.Add("系统快捷方式列表不能为空。");
            return errors;
        }
        if (items.Count > ConfigLimits.WheelShortcutMaxCount)
            errors.Add($"系统快捷方式最多 {ConfigLimits.WheelShortcutMaxCount} 个，当前 {items.Count} 个。");
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i] ?? new WheelShortcut();
            var number = i + 1;
            var name = (item.Name ?? string.Empty).Trim();
            var target = (item.Target ?? string.Empty).Trim();
            if (name.Length == 0)
                errors.Add($"第 {number} 个系统快捷方式缺少名称。");
            else if (name.Length > ConfigLimits.WheelShortcutNameMaxLength)
                errors.Add($"第 {number} 个系统快捷方式名称不能超过 {ConfigLimits.WheelShortcutNameMaxLength} 个字符。");
            if (target.Length == 0)
                errors.Add($"第 {number} 个系统快捷方式缺少启动目标。");
            else if (target.Length > ConfigLimits.WheelShortcutTargetMaxLength)
                errors.Add($"第 {number} 个系统快捷方式启动目标不能超过 {ConfigLimits.WheelShortcutTargetMaxLength} 个字符。");
            if ((item.Arguments ?? string.Empty).Length > ConfigLimits.WheelShortcutArgumentsMaxLength)
                errors.Add($"第 {number} 个系统快捷方式参数不能超过 {ConfigLimits.WheelShortcutArgumentsMaxLength} 个字符。");
            if ((item.IconPath ?? string.Empty).Length > ConfigLimits.WheelShortcutIconPathMaxLength)
                errors.Add($"第 {number} 个系统快捷方式图标路径不能超过 {ConfigLimits.WheelShortcutIconPathMaxLength} 个字符。");
        }
        return errors;
    }

    public static bool EntryEquals(WheelShortcut a, WheelShortcut b)
        => string.Equals(a.Name ?? string.Empty, b.Name ?? string.Empty, StringComparison.Ordinal) &&
           string.Equals(a.Target ?? string.Empty, b.Target ?? string.Empty, StringComparison.Ordinal) &&
           string.Equals(a.Arguments ?? string.Empty, b.Arguments ?? string.Empty, StringComparison.Ordinal) &&
           string.Equals(a.IconPath ?? string.Empty, b.IconPath ?? string.Empty, StringComparison.Ordinal);

    public static bool ListsEqual(IReadOnlyList<WheelShortcut>? a, IReadOnlyList<WheelShortcut>? b)
    {
        if (ReferenceEquals(a, b))
            return true;
        if (a is null || b is null || a.Count != b.Count)
            return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (!EntryEquals(a[i] ?? new WheelShortcut(), b[i] ?? new WheelShortcut()))
                return false;
        }
        return true;
    }

    public static List<WheelShortcut> CloneList(IEnumerable<WheelShortcut>? items)
        => items?.Where(s => s is not null).Select(s => s.Clone()).ToList() ?? [];

    private static string Clip(string? value, int maxLength)
    {
        var trimmed = (value ?? string.Empty).Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength].TrimEnd();
    }

    private static string DeriveName(string target)
    {
        if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && !uri.IsFile)
            return Clip(string.IsNullOrWhiteSpace(uri.Host) ? target : uri.Host, ConfigLimits.WheelShortcutNameMaxLength);
        var file = target.Contains('\\') || target.Contains('/') ? Path.GetFileName(target) : target;
        var derived = Path.GetFileNameWithoutExtension(file);
        return Clip(string.IsNullOrWhiteSpace(derived) ? "快捷方式" : derived, ConfigLimits.WheelShortcutNameMaxLength);
    }
}
