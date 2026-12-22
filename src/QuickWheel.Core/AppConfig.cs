using System.Text.Json.Serialization;

namespace QuickWheel.Core;

public static class ConfigLimits
{
    public const int HoldThresholdMinMs = 80;
    public const int HoldThresholdMaxMs = 2000;
    public const double DeadZoneMinDip = 40;
    public const double DeadZoneMaxDip = 120;
    public const double WheelRadiusMinDip = 210;
    public const double WheelRadiusMaxDip = 320;
    public const int WheelShortcutMaxCount = 24;
    public const int WheelShortcutNameMaxLength = 30;
    public const int WheelShortcutTargetMaxLength = 1024;
    public const int WheelShortcutArgumentsMaxLength = 512;
    public const int WheelShortcutIconPathMaxLength = 1024;
}

public sealed class AppConfig
{
    public const int CurrentSchemaVersion = 2;
    public const int DefaultHoldThresholdMs = 280;
    public const double DefaultDeadZoneDip = 64;
    public const double DefaultWheelRadiusDip = 252;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string Hotkey { get; set; } = Hotkeys.DefaultId;
    public int HoldThresholdMs { get; set; } = DefaultHoldThresholdMs;
    public double DeadZoneDip { get; set; } = DefaultDeadZoneDip;
    public double WheelRadiusDip { get; set; } = DefaultWheelRadiusDip;
    public string WheelMode { get; set; } = WheelModes.Default;
    /// <summary>
    /// Legacy boolean kept for v1.5 config compatibility and for older tools that read it.
    /// New code uses StartupMode; Sanitize keeps AutoStart in sync (mode != None).
    /// </summary>
    public bool AutoStart { get; set; } = true;
    /// <summary>
    /// Startup mode: None / Normal (per-user HKCU Run, default for fresh installs) /
    /// Admin (legacy ONLOGON + HIGHEST Task Scheduler entry). Null means a legacy config
    /// predating this field; see StartupModes.Resolve.
    /// </summary>
    public string? StartupMode { get; set; }
    /// <summary>Editable entries of the second "system shortcuts" wheel. Missing in old JSON = defaults.</summary>
    public List<WheelShortcut> ShortcutWheelItems { get; set; } = WheelShortcuts.CreateDefaults();

    [JsonIgnore]
    public string HotkeyDisplayName => Hotkeys.GetDisplayName(Hotkey);

    [JsonIgnore]
    public string ResolvedStartupMode => StartupModes.Resolve(StartupMode, AutoStart);

    public static AppConfig CreateDefault()
    {
        var config = new AppConfig();
        config.StartupMode = StartupModes.Normal;
        config.AutoStart = true;
        return config;
    }

    public AppConfig Clone() => new()
    {
        SchemaVersion = SchemaVersion,
        Hotkey = Hotkey,
        HoldThresholdMs = HoldThresholdMs,
        DeadZoneDip = DeadZoneDip,
        WheelRadiusDip = WheelRadiusDip,
        WheelMode = WheelMode,
        AutoStart = AutoStart,
        StartupMode = StartupMode,
        ShortcutWheelItems = WheelShortcuts.CloneList(ShortcutWheelItems),
    };

    /// <summary>
    /// Clamp persisted values into supported ranges. Used when loading a hand-edited config.
    /// Settings UI still validates before saving so a user never silently gets a different value.
    /// </summary>
    public AppConfig Sanitize()
    {
        var copy = Clone();
        copy.SchemaVersion = CurrentSchemaVersion;
        if (!Hotkeys.IsSupported(copy.Hotkey))
            copy.Hotkey = Hotkeys.DefaultId;
        if (!Hotkeys.TryGet(copy.Hotkey, out var option) ||
            !string.Equals(option.Id, copy.Hotkey, StringComparison.Ordinal))
            copy.Hotkey = option.Id;
        copy.WheelMode = WheelModes.Normalize(copy.WheelMode);
        copy.StartupMode = copy.ResolvedStartupMode;
        copy.AutoStart = !string.Equals(copy.StartupMode, StartupModes.None, StringComparison.Ordinal);

        copy.HoldThresholdMs = Math.Clamp(copy.HoldThresholdMs, ConfigLimits.HoldThresholdMinMs, ConfigLimits.HoldThresholdMaxMs);
        copy.DeadZoneDip = double.IsFinite(copy.DeadZoneDip)
            ? Math.Round(Math.Clamp(copy.DeadZoneDip, ConfigLimits.DeadZoneMinDip, ConfigLimits.DeadZoneMaxDip), 1)
            : DefaultDeadZoneDip;
        copy.WheelRadiusDip = double.IsFinite(copy.WheelRadiusDip)
            ? Math.Round(Math.Clamp(copy.WheelRadiusDip, ConfigLimits.WheelRadiusMinDip, ConfigLimits.WheelRadiusMaxDip), 1)
            : DefaultWheelRadiusDip;
        var cleanShortcuts = new List<WheelShortcut>();
        foreach (var rawEntry in copy.ShortcutWheelItems ?? [])
        {
            var entry = WheelShortcuts.SanitizeEntry(rawEntry);
            if (entry is null)
                continue;
            cleanShortcuts.Add(entry);
            if (cleanShortcuts.Count >= ConfigLimits.WheelShortcutMaxCount)
                break;
        }
        copy.ShortcutWheelItems = cleanShortcuts;
        return copy;
    }

    public List<string> Validate()
    {
        var errors = new List<string>();
        if (!Hotkeys.IsSupported(Hotkey))
            errors.Add("请选择一种受支持的触发方式。");
        if (!WheelModes.IsSupported(WheelMode))
            errors.Add("请选择受支持的轮盘模式。");
        if (StartupMode is not null && !StartupModes.IsSupported(StartupMode))
            errors.Add("请选择有效的开机自启动方式。");
        if (HoldThresholdMs < ConfigLimits.HoldThresholdMinMs || HoldThresholdMs > ConfigLimits.HoldThresholdMaxMs)
            errors.Add($"长按阈值必须在 {ConfigLimits.HoldThresholdMinMs}–{ConfigLimits.HoldThresholdMaxMs} 毫秒之间。");
        if (!double.IsFinite(DeadZoneDip) || DeadZoneDip < ConfigLimits.DeadZoneMinDip || DeadZoneDip > ConfigLimits.DeadZoneMaxDip)
            errors.Add($"中心死区必须在 {ConfigLimits.DeadZoneMinDip:0}–{ConfigLimits.DeadZoneMaxDip:0} 之间。");
        if (!double.IsFinite(WheelRadiusDip) || WheelRadiusDip < ConfigLimits.WheelRadiusMinDip || WheelRadiusDip > ConfigLimits.WheelRadiusMaxDip)
            errors.Add($"轮盘大小必须在 {ConfigLimits.WheelRadiusMinDip:0}–{ConfigLimits.WheelRadiusMaxDip:0} 之间。");
        errors.AddRange(WheelShortcuts.ValidateList(ShortcutWheelItems));
        return errors;
    }
}
