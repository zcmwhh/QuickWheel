using System.Globalization;
using System.Text;
using QuickWheel.Core;

Console.OutputEncoding = Encoding.UTF8;
var failures = 0;
var passed = 0;

void Assert(bool condition, string message)
{
    if (!condition)
        throw new Exception(message);
}

void AssertClose(double actual, double expected, double tolerance, string message)
{
    if (Math.Abs(actual - expected) > tolerance)
        throw new Exception($"{message}: expected {expected:0.######}, got {actual:0.######}");
}

void Test(string name, Action body)
{
    try
    {
        body();
        passed++;
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception ex)
    {
        failures++;
        var firstFrame = ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim();
        Console.WriteLine($"FAIL {name}: {ex.Message} [{ex.GetType().Name} @ {firstFrame}]");
    }
}

Test("wheel_sectors_are_evenly_distributed", () =>
{
    for (var count = 1; count <= 24; count++)
    {
        var expectedSweep = 360.0 / count;
        var centers = new HashSet<long>();
        for (var index = 0; index < count; index++)
        {
            var sector = WheelMath.GetSector(index, count);
            AssertClose(sector.SweepDegrees, expectedSweep, 1e-9, $"sweep n={count} i={index}");
            var expectedCenter = WheelMath.NormalizeAngle(-90 + index * expectedSweep);
            AssertClose(sector.CenterDegrees, expectedCenter, 1e-9, $"center n={count} i={index}");
            AssertClose(
                WheelMath.NormalizeAngle(sector.StartDegrees + sector.SweepDegrees / 2.0),
                sector.CenterDegrees,
                1e-9,
                $"half-step n={count} i={index}");
            centers.Add((long)Math.Round(sector.CenterDegrees * 1_000_000));
        }
        Assert(centers.Count == count, $"duplicate sector centers for n={count}");
        AssertClose(WheelMath.GetSector(0, count).CenterDegrees, 270.0, 1e-9, "first item at top");
    }
});

Test("wheel_separators_match_sector_boundaries", () =>
{
    for (var count = 2; count <= 24; count++)
    {
        var boundaries = WheelMath.GetSeparatorAngles(count);
        Assert(boundaries.Length == count, $"separator count n={count}");
        var step = 360.0 / count;
        for (var index = 0; index < count; index++)
        {
            var sector = WheelMath.GetSector(index, count);
            var end = WheelMath.NormalizeAngle(sector.StartDegrees + sector.SweepDegrees);
            var nextStart = WheelMath.GetSector((index + 1) % count, count).StartDegrees;
            AssertClose(end, nextStart, 1e-9, $"adjacent sector boundary n={count} i={index}");
            Assert(boundaries.Any(b => AngularDifference(b, sector.StartDegrees) < 1e-7),
                $"missing divider at sector start n={count} i={index}");
        }
        for (var index = 1; index < count; index++)
            AssertClose(WheelMath.NormalizeAngle(boundaries[index] - boundaries[index - 1]), step, 1e-9, $"divider spacing n={count}");
    }
    Assert(WheelMath.GetSeparatorAngles(1).Length == 0, "one app has no divider");
    Assert(WheelMath.GetSeparatorAngles(0).Length == 0, "zero apps has no divider");
});

Test("dead_zone_has_no_selection", () =>
{
    for (var count = 1; count <= 12; count++)
    {
        var deadZone = 64.0;
        for (var angle = 0; angle < 360; angle += 23)
        {
            var radians = angle * Math.PI / 180.0;
            var inside = deadZone - 0.5;
            Assert(
                WheelMath.GetSelectionIndex(Math.Cos(radians) * inside, Math.Sin(radians) * inside, count, deadZone) == -1,
                $"inside dead zone selected for n={count}, angle={angle}");
        }
        var justOutside = deadZone + 0.01;
        var top = WheelMath.GetSelectionIndex(0, -justOutside, count, deadZone);
        Assert(top == 0, $"just outside top dead zone should select index 0, got {top}, n={count}");
    }
    Assert(WheelMath.GetSelectionIndex(10, 10, 0, 10) == -1, "no apps => no selection");
    Assert(WheelMath.GetSelectionIndex(double.NaN, 0, 4, 10) == -1, "NaN => no selection");
    Assert(WheelMath.GetSelectionIndex(100, 0, 4, -1) == -1, "negative dead zone => no selection");
});

Test("cardinal_and_clockwise_angle_mapping", () =>
{
    Assert(WheelMath.GetSelectionIndex(0, -100, 4, 20) == 0, "top is first item");
    Assert(WheelMath.GetSelectionIndex(100, 0, 4, 20) == 1, "right is second item");
    Assert(WheelMath.GetSelectionIndex(0, 100, 4, 20) == 2, "bottom is third item");
    Assert(WheelMath.GetSelectionIndex(-100, 0, 4, 20) == 3, "left is fourth item");
    Assert(WheelMath.GetSelectionIndex(100, 0, 10, 20) == 3, "10 items: east is a divider and belongs to the next clockwise sector");
    Assert(WheelMath.GetSelectionIndex(0, -100, 10, 20) == 0, "10 items: north points to top item");

    // The angular boundaries belong to the next clockwise sector.
    // N=4: top(-90), right(0), bottom(90), left(180); boundaries run at -45, 45, 135, 225.
    foreach (var (boundaryDegrees, expected) in new[] { (-45.0, 1), (45.0, 2), (135.0, 3), (225.0, 0), (315.0, 1) })
    {
        var radians = boundaryDegrees * Math.PI / 180.0;
        var actual = WheelMath.GetSelectionIndex(Math.Cos(radians) * 100, Math.Sin(radians) * 100, 4, 20);
        Assert(actual == expected, $"boundary {boundaryDegrees} should belong to next clockwise sector {expected}, got {actual}");
    }
});

Test("every_degree_maps_to_one_sector", () =>
{
    for (var count = 2; count <= 18; count++)
    {
        var sweep = 360.0 / count;
        var firstBoundary = WheelMath.NormalizeAngle(-90 - sweep / 2.0);
        var seen = new bool[count];
        for (var tenth = 0; tenth < 3600; tenth++)
        {
            var angle = tenth / 10.0;
            var radians = angle * Math.PI / 180.0;
            var index = WheelMath.GetSelectionIndex(Math.Cos(radians) * 100, Math.Sin(radians) * 100, count, 30);
            var offset = WheelMath.NormalizeAngle(angle - firstBoundary);
            var expected = Math.Clamp((int)Math.Floor(offset / sweep), 0, count - 1);
            Assert(index == expected, $"angle {angle} n={count}: expected {expected}, got {index}");
            Assert(index >= 0 && index < count, "index out of range");
            seen[index] = true;
        }
        Assert(seen.All(v => v), $"not every sector reachable for n={count}");
    }
});

Test("taskbar_name_parser_chinese_variants", () =>
{
    var pinned = TaskbarNameParser.Parse("File Explorer (2) 已固定");
    Assert(pinned.DisplayName == "File Explorer (2)" && pinned.IsPinned && !pinned.IsRunning && pinned.WindowCount == 0,
        "pinned-only zh-CN");

    var running = TaskbarNameParser.Parse("leigod - 1 个运行窗口");
    Assert(running.DisplayName == "leigod" && !running.IsPinned && running.IsRunning && running.WindowCount == 1,
        "running-only zh-CN");

    var both = TaskbarNameParser.Parse("微信 - 1 个运行窗口 已固定");
    Assert(both.DisplayName == "微信" && both.IsPinned && both.IsRunning && both.WindowCount == 1,
        "pinned + running zh-CN");

    var title = TaskbarNameParser.Parse("月度报告 - 记事本 - 2 个运行窗口");
    Assert(title.DisplayName == "月度报告 - 记事本" && title.IsRunning && title.WindowCount == 2,
        "window title containing a dash");

    var trimmed = TaskbarNameParser.Parse("  网易云音乐 - 3 个运行窗口 已固定  ");
    Assert(trimmed.DisplayName == "网易云音乐" && trimmed.WindowCount == 3,
        "leading/trailing whitespace");
});

Test("taskbar_name_parser_english_and_fallbacks", () =>
{
    var pinned = TaskbarNameParser.Parse("Microsoft Edge Pinned");
    Assert(pinned.DisplayName == "Microsoft Edge" && pinned.IsPinned && !pinned.IsRunning, "Pinned suffix");

    var running = TaskbarNameParser.Parse("Steam - 1 running window Pinned");
    Assert(running.DisplayName == "Steam" && running.IsPinned && running.IsRunning && running.WindowCount == 1,
        "English pinned + running suffix order");

    var plural = TaskbarNameParser.Parse("Notepad - 2 running windows");
    Assert(plural.DisplayName == "Notepad" && plural.IsRunning && plural.WindowCount == 2,
        "English plural running windows");

    var plain = TaskbarNameParser.Parse("  My App  ");
    Assert(plain.DisplayName == "My App" && !plain.IsPinned && !plain.IsRunning && plain.RawName == "My App",
        "plain name");

    var empty = TaskbarNameParser.Parse("   ");
    Assert(empty.DisplayName == "任务栏应用", "empty accessible name fallback");

    var nullName = TaskbarNameParser.Parse(null);
    Assert(nullName.DisplayName == "任务栏应用", "null accessible name fallback");
});

Test("hotkey_catalog_is_consistent", () =>
{
    Assert(Hotkeys.Options.Count >= 6, "expected a useful set of trigger choices");
    Assert(Hotkeys.Options.Select(o => o.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() == Hotkeys.Options.Count,
        "hotkey ids must be unique");
    Assert(Hotkeys.IsSupported("CapsLock") && Hotkeys.IsSupported("MiddleMouse") && Hotkeys.IsSupported("RightAlt"),
        "expected trigger ids");
    Assert(!Hotkeys.IsSupported("Alt+Q") && !Hotkeys.IsSupported(""), "unsupported trigger rejected");
    Assert(Hotkeys.GetDisplayName("CapsLock") == "长按 CapsLock", "display name");
    Assert(Hotkeys.Options.First(o => o.Id == "CapsLock").ShortName == "CapsLock", "short name strips 长按");
    Assert(Hotkeys.Options.First(o => o.Id == "MiddleMouse").Device == HotkeyDevice.Mouse, "mouse device kind");
    Assert(Hotkeys.Options.First(o => o.Id == "F8").Device == HotkeyDevice.Keyboard, "keyboard device kind");
    Assert(Hotkeys.TryGet("capslock", out var option) && option.Id == "CapsLock", "case-insensitive lookup canonicalizes");
});

Test("default_config_is_valid", () =>
{
    var config = AppConfig.CreateDefault();
    Assert(config.Validate().Count == 0, "default config must validate");
    Assert(config.Hotkey == "CapsLock" && config.HoldThresholdMs == 280 && config.DeadZoneDip == 64 &&
           config.WheelRadiusDip == 252 && config.WheelMode == WheelModes.ScreenCenter,
        "default values");
    Assert(config.AutoStart && config.ResolvedStartupMode == StartupModes.Normal,
        "fresh v1.6 installs default to ordinary (non-elevated) logon auto-start");
    Assert(config.Clone() is not null && !ReferenceEquals(config, config.Clone()), "clone returns a new object");
});

Test("wheel_modes_default_is_screen_center_and_cursor_follow_is_kept", () =>
{
    Assert(WheelModes.Default == WheelModes.ScreenCenter, "default mode constant");
    Assert(WheelModes.All.Count == 2 && WheelModes.IsSupported("ScreenCenter") && WheelModes.IsSupported("CursorFollow"),
        "both modes supported");
    Assert(WheelModes.IsSupported("cursorfollow"), "mode lookup is case-insensitive");
    Assert(WheelModes.Normalize("CursorFollow") == WheelModes.CursorFollow, "legacy mode preserved");
    Assert(WheelModes.Normalize("screencenter") == WheelModes.ScreenCenter, "screen-center case canonicalized");
    Assert(WheelModes.Normalize("SomethingElse") == WheelModes.ScreenCenter, "unsupported mode falls back to default");
    Assert(WheelModes.Normalize(null) == WheelModes.ScreenCenter && WheelModes.Normalize("") == WheelModes.ScreenCenter, "empty/null mode falls back");

    var raw = new AppConfig { WheelMode = WheelModes.CursorFollow };
    var changed = raw.Sanitize();
    Assert(changed.WheelMode == WheelModes.CursorFollow, "valid legacy mode survives sanitize");
    Assert(changed.Validate().Count == 0, "legacy mode config validates");
});

Test("config_sanitize_clamps_and_repairs", () =>
{
    var raw = new AppConfig
    {
        Hotkey = "Alt+Q",
        HoldThresholdMs = 5,
        DeadZoneDip = 1_000,
        WheelRadiusDip = -20,
        WheelMode = "NotAMode",
        SchemaVersion = 99,
    };
    var clean = raw.Sanitize();
    Assert(clean.Hotkey == "CapsLock", "unsupported hotkey falls back to default");
    Assert(clean.HoldThresholdMs == ConfigLimits.HoldThresholdMinMs, "hold threshold clamped to minimum");
    Assert(clean.DeadZoneDip == ConfigLimits.DeadZoneMaxDip, "dead zone clamped to maximum");
    Assert(clean.WheelRadiusDip == ConfigLimits.WheelRadiusMinDip, "radius clamped to minimum");
    Assert(clean.WheelMode == WheelModes.ScreenCenter, "unsupported wheel mode falls back to ScreenCenter");
    Assert(clean.SchemaVersion == AppConfig.CurrentSchemaVersion, "schema version updated");
    Assert(raw.Hotkey == "Alt+Q" && raw.HoldThresholdMs == 5, "sanitize does not mutate source");

    var nan = new AppConfig { DeadZoneDip = double.NaN, WheelRadiusDip = double.PositiveInfinity };
    var fixedNan = nan.Sanitize();
    Assert(fixedNan.DeadZoneDip == AppConfig.DefaultDeadZoneDip && fixedNan.WheelRadiusDip == AppConfig.DefaultWheelRadiusDip,
        "non-finite numbers fall back to defaults");

    raw = new AppConfig { Hotkey = "F9", HoldThresholdMs = 500, DeadZoneDip = 72, WheelRadiusDip = 280, WheelMode = WheelModes.CursorFollow };
    var same = raw.Sanitize();
    Assert(same.Hotkey == "F9" && same.HoldThresholdMs == 500 && same.DeadZoneDip == 72 && same.WheelRadiusDip == 280 &&
           same.WheelMode == WheelModes.CursorFollow,
        "valid custom values are preserved");
});

Test("config_validate_reports_all_invalid_fields", () =>
{
    var invalid = new AppConfig { Hotkey = "Bogus", HoldThresholdMs = 0, DeadZoneDip = 10, WheelRadiusDip = 999, WheelMode = "BogusMode" };
    var errors = invalid.Validate();
    Assert(errors.Count == 5, $"expected 5 errors, got {errors.Count}: {string.Join(" | ", errors)}");
    Assert(errors.Any(e => e.Contains("触发")), "hotkey error");
    Assert(errors.Any(e => e.Contains("轮盘模式")), "wheel mode error");
    Assert(errors.Any(e => e.Contains("长按阈值")), "threshold error");
    Assert(errors.Any(e => e.Contains("中心死区")), "dead zone error");
    Assert(errors.Any(e => e.Contains("轮盘大小")), "radius error");
});

Test("config_store_roundtrip_and_default_creation", () =>
{
    var directory = Path.Combine(TestScratchRoot(), "roundtrip-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    var path = Path.Combine(directory, "config.json");
    try
    {
        var missing = ConfigStore.Load(path);
        Assert(missing.CreatedDefault && missing.Warning is null, "missing file creates default config");
        Assert(File.Exists(path), "default config file written");
        Assert(missing.Config.Hotkey == "CapsLock" && missing.Config.HoldThresholdMs == 280 &&
               missing.Config.WheelMode == WheelModes.ScreenCenter, "default content includes ScreenCenter mode");

        var custom = new AppConfig { Hotkey = "F9", HoldThresholdMs = 500, DeadZoneDip = 72, WheelRadiusDip = 280, WheelMode = WheelModes.CursorFollow };
        ConfigStore.Save(path, custom);
        var loaded = ConfigStore.Load(path);
        Assert(!loaded.CreatedDefault && !loaded.WasSanitized && loaded.Warning is null, "clean load metadata");
        Assert(loaded.Config.Hotkey == "F9" && loaded.Config.HoldThresholdMs == 500 &&
               Math.Abs(loaded.Config.DeadZoneDip - 72) < 0.001 &&
               Math.Abs(loaded.Config.WheelRadiusDip - 280) < 0.001 &&
               loaded.Config.WheelMode == WheelModes.CursorFollow,
            "custom roundtrip");
        var text = File.ReadAllText(path);
        Assert(text.Contains("\"Hotkey\": \"F9\"") && text.Contains("\"HoldThresholdMs\": 500") &&
               text.Contains("\"WheelMode\": \"CursorFollow\""), "readable JSON field names including WheelMode");
        Assert(!Directory.EnumerateFiles(directory, "*.tmp-*").Any(), "no temp file left behind");
        Assert(Directory.EnumerateFiles(directory).Count() == 1, "only config file remains");
    }
    finally
    {
        DeleteDirectoryEventually(directory);
    }
});

Test("config_store_recovers_from_corrupt_out_of_range_values", () =>
{
    var directory = Path.Combine(TestScratchRoot(), "recovery-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    var path = Path.Combine(directory, "config.json");
    try
    {
        // A config written by v1.0.0 has no WheelMode field: it must migrate to ScreenCenter
        // without warnings and keep every existing setting untouched.
        File.WriteAllText(path,
            "{\"SchemaVersion\":1,\"Hotkey\":\"F9\",\"HoldThresholdMs\":500,\"DeadZoneDip\":72,\"WheelRadiusDip\":280}");
        var legacy = ConfigStore.Load(path);
        Assert(legacy.Warning is null && !legacy.WasSanitized && !legacy.CreatedDefault, "legacy config loads cleanly");
        Assert(legacy.Config.WheelMode == WheelModes.ScreenCenter, "legacy config without WheelMode defaults to ScreenCenter");
        Assert(legacy.Config.Hotkey == "F9" && legacy.Config.HoldThresholdMs == 500 &&
               Math.Abs(legacy.Config.DeadZoneDip - 72) < 0.001 &&
               Math.Abs(legacy.Config.WheelRadiusDip - 280) < 0.001,
            "legacy settings preserved");

        File.WriteAllText(path, "{ not valid json !!");
        var corrupt = ConfigStore.Load(path);
        Assert(corrupt.Warning is not null, "corrupt JSON produces warning");
        Assert(corrupt.Config.Hotkey == "CapsLock" && corrupt.Config.HoldThresholdMs == 280, "corrupt JSON uses defaults");
        Assert(!corrupt.CreatedDefault, "existing corrupt file was not reported as newly created");
        Assert(File.ReadAllText(path) == "{ not valid json !!", "load does not destructively overwrite corrupt file");

        File.WriteAllText(path,
            "{\"SchemaVersion\":1,\"Hotkey\":\"Unknown\",\"HoldThresholdMs\":9000,\"DeadZoneDip\":-5,\"WheelRadiusDip\":999,\"WheelMode\":\"NoSuchMode\"}");
        var clamped = ConfigStore.Load(path);
        Assert(clamped.WasSanitized && clamped.Warning is not null, "out-of-range config is sanitized with warning");
        Assert(clamped.Config.Hotkey == "CapsLock" &&
               clamped.Config.HoldThresholdMs == ConfigLimits.HoldThresholdMaxMs &&
               clamped.Config.DeadZoneDip == ConfigLimits.DeadZoneMinDip &&
               clamped.Config.WheelRadiusDip == ConfigLimits.WheelRadiusMaxDip &&
               clamped.Config.WheelMode == WheelModes.ScreenCenter,
            "clamped values");

        var threw = false;
        try
        {
            ConfigStore.Save(path, new AppConfig { HoldThresholdMs = 1 });
        }
        catch (ArgumentException)
        {
            threw = true;
        }
        Assert(threw, "Save must reject invalid config");
    }
    finally
    {
        DeleteDirectoryEventually(directory);
    }
});

Test("wheel_shortcuts_defaults_contain_user_confirmed_entries", () =>
{
    var items = WheelShortcuts.CreateDefaults();
    Assert(items.Count == 8 && items.Count == WheelShortcuts.DefaultCount, $"expected 8 default shortcuts, got {items.Count}");
    var names = items.Select(i => i.Name).ToArray();
    var expectedNames = new[] { "此电脑", "回收站", "任务管理器", "控制面板", "设置", "终端", "PowerShell", "设备管理器" };
    foreach (var expected in expectedNames)
        Assert(names.Contains(expected, StringComparer.Ordinal), $"missing default shortcut '{expected}'");
    Assert(names.Distinct(StringComparer.Ordinal).Count() == names.Length, "default shortcut names are unique");
    Assert(items.All(i => !string.IsNullOrWhiteSpace(i.Target)), "every default shortcut has a non-empty target");
});

Test("wheel_shortcuts_sanitize_entry_trims_and_repairs", () =>
{
    var trimmed = WheelShortcuts.SanitizeEntry(new WheelShortcut
    {
        Name = "  记事本  ",
        Target = "  notepad.exe  ",
        Arguments = "  -a  ",
        IconPath = "  icon  ",
    });
    Assert(trimmed is not null, "valid entry sanitizes to a new entry");
    Assert(trimmed!.Name == "记事本" && trimmed.Target == "notepad.exe" && trimmed.Arguments == "-a" && trimmed.IconPath == "icon",
        "all fields are trimmed");

    Assert(WheelShortcuts.SanitizeEntry(null) is null, "null entry is dropped");
    Assert(WheelShortcuts.SanitizeEntry(new WheelShortcut { Name = "空目标", Target = "   " }) is null, "empty target dropped");

    var derived = WheelShortcuts.SanitizeEntry(new WheelShortcut { Name = "   ", Target = @"C:\Windows\System32\notepad.exe" });
    Assert(derived is not null && derived!.Name == "notepad", $"empty name derived from target, got '{derived?.Name}'");

    var longName = new string('n', ConfigLimits.WheelShortcutNameMaxLength + 5);
    var longTarget = new string('t', ConfigLimits.WheelShortcutTargetMaxLength + 100);
    var longArguments = new string('a', ConfigLimits.WheelShortcutArgumentsMaxLength + 10);
    var longIcon = new string('i', ConfigLimits.WheelShortcutIconPathMaxLength + 10);
    var clipped = WheelShortcuts.SanitizeEntry(new WheelShortcut
    {
        Name = longName,
        Target = longTarget,
        Arguments = longArguments,
        IconPath = longIcon,
    });
    Assert(clipped is not null, "over-long entry still sanitizes");
    Assert(clipped!.Name.Length == ConfigLimits.WheelShortcutNameMaxLength, $"name clipped, got {clipped.Name.Length}");
    Assert(clipped.Target.Length == ConfigLimits.WheelShortcutTargetMaxLength, $"target clipped, got {clipped.Target.Length}");
    Assert(clipped.Arguments.Length == ConfigLimits.WheelShortcutArgumentsMaxLength, $"arguments clipped, got {clipped.Arguments.Length}");
    Assert(clipped.IconPath.Length == ConfigLimits.WheelShortcutIconPathMaxLength, $"icon path clipped, got {clipped.IconPath.Length}");
});

Test("wheel_shortcuts_validate_list_reports_clear_errors", () =>
{
    Assert(WheelShortcuts.ValidateList(new List<WheelShortcut>()).Count == 0, "empty shortcut list is valid");
    Assert(AppConfig.CreateDefault().Validate().Count == 0, "default config with default shortcuts validates");

    var emptyName = WheelShortcuts.ValidateList(new List<WheelShortcut>
    {
        new WheelShortcut { Name = "   ", Target = "notepad.exe" },
    });
    Assert(emptyName.Any(e => e.Contains("第 1 个")), $"empty name error names the entry, got: {string.Join(" | ", emptyName)}");

    var emptyTarget = WheelShortcuts.ValidateList(new List<WheelShortcut>
    {
        new WheelShortcut { Name = "记事本", Target = "" },
    });
    Assert(emptyTarget.Any(e => e.Contains("第 1 个")), $"empty target error names the entry, got: {string.Join(" | ", emptyTarget)}");

    var tooManyItems = Enumerable.Range(0, ConfigLimits.WheelShortcutMaxCount + 1)
        .Select(i => new WheelShortcut { Name = $"项{i}", Target = "cmd.exe" })
        .ToList();
    var tooMany = WheelShortcuts.ValidateList(tooManyItems);
    Assert(tooMany.Any(e => e.Contains("最多")), $"too many shortcuts error mentions the limit, got: {string.Join(" | ", tooMany)}");

    var configTooMany = new AppConfig { ShortcutWheelItems = tooManyItems };
    Assert(configTooMany.Validate().Any(e => e.Contains("最多")), "AppConfig.Validate surfaces the too-many error");
});

Test("config_store_legacy_without_shortcut_items_keeps_defaults", () =>
{
    var directory = Path.Combine(TestScratchRoot(), "legacy-shortcuts-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    var path = Path.Combine(directory, "config.json");
    try
    {
        // A v1.1.0 file: no ShortcutWheelItems field, but a valid legacy WheelMode.
        File.WriteAllText(path,
            "{\"SchemaVersion\":1,\"Hotkey\":\"F9\",\"HoldThresholdMs\":500,\"DeadZoneDip\":72,\"WheelRadiusDip\":280,\"WheelMode\":\"CursorFollow\"}");
        var legacy = ConfigStore.Load(path);
        Assert(legacy.Warning is null && !legacy.WasSanitized && !legacy.CreatedDefault,
            $"legacy v1.1 config loads cleanly, warning={legacy.Warning}");
        Assert(legacy.Config.WheelMode == WheelModes.CursorFollow, "legacy WheelMode is preserved");
        Assert(legacy.Config.AutoStart && legacy.Config.ResolvedStartupMode == StartupModes.Admin,
            "legacy config lacking StartupMode keeps its old administrator auto-start meaning");
        Assert(legacy.Config.ShortcutWheelItems.Count == 8, $"legacy config gets 8 default shortcuts, got {legacy.Config.ShortcutWheelItems.Count}");
        Assert(WheelShortcuts.ListsEqual(legacy.Config.ShortcutWheelItems, WheelShortcuts.CreateDefaults()),
            "missing field fills in exactly the default list");
    }
    finally
    {
        DeleteDirectoryEventually(directory);
    }
});

Test("config_store_empty_shortcut_list_roundtrips_as_empty", () =>
{
    var directory = Path.Combine(TestScratchRoot(), "empty-shortcuts-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    var path = Path.Combine(directory, "config.json");
    try
    {
        var config = AppConfig.CreateDefault();
        config.ShortcutWheelItems = new List<WheelShortcut>();
        ConfigStore.Save(path, config);
        var text = File.ReadAllText(path);
        Assert(text.Contains("\"ShortcutWheelItems\": []"), "an explicitly empty list is written out");

        var loaded = ConfigStore.Load(path);
        Assert(loaded.Warning is null && !loaded.WasSanitized, "empty list loads cleanly");
        Assert(loaded.Config.ShortcutWheelItems is not null && loaded.Config.ShortcutWheelItems.Count == 0,
            $"empty list is preserved rather than reset to defaults, got {loaded.Config.ShortcutWheelItems?.Count}");
        Assert(loaded.Config.Validate().Count == 0, "empty shortcut list is a valid configuration");
    }
    finally
    {
        DeleteDirectoryEventually(directory);
    }
});

Test("config_store_custom_shortcut_roundtrip_preserves_order_and_fields", () =>
{
    var directory = Path.Combine(TestScratchRoot(), "custom-shortcuts-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    var path = Path.Combine(directory, "config.json");
    try
    {
        var config = AppConfig.CreateDefault();
        config.WheelMode = WheelModes.CursorFollow;
        config.ShortcutWheelItems = new List<WheelShortcut>
        {
            new WheelShortcut { Name = "浏览器", Target = "msedge.exe", Arguments = "--new-window", IconPath = @"C:\edge.ico" },
            new WheelShortcut { Name = "计算器", Target = "calc.exe", Arguments = "", IconPath = "" },
            new WheelShortcut { Name = "画图", Target = "mspaint.exe", Arguments = "/x", IconPath = @"C:\paint.ico" },
        };
        ConfigStore.Save(path, config);
        var loaded = ConfigStore.Load(path);
        Assert(loaded.Warning is null && !loaded.WasSanitized, "custom shortcuts load cleanly");
        Assert(loaded.Config.WheelMode == WheelModes.CursorFollow, "wheel mode roundtrips");
        var actual = loaded.Config.ShortcutWheelItems;
        Assert(actual.Count == 3, $"expected 3 shortcuts, got {actual.Count}");
        Assert(actual[0].Name == "浏览器" && actual[0].Target == "msedge.exe" && actual[0].Arguments == "--new-window" &&
               actual[0].IconPath == @"C:\edge.ico",
            "first entry keeps every field");
        Assert(actual[2].Name == "画图" && actual[2].Target == "mspaint.exe" && actual[2].Arguments == "/x",
            "order preserved (third entry stays third)");
    }
    finally
    {
        DeleteDirectoryEventually(directory);
    }
});

Test("config_store_sanitizes_invalid_shortcuts_without_crashing", () =>
{
    var directory = Path.Combine(TestScratchRoot(), "invalid-shortcuts-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    var path = Path.Combine(directory, "config.json");
    try
    {
        // First entry has an empty target (dropped); second has an empty name (derived from target).
        File.WriteAllText(path,
            "{\"SchemaVersion\":1,\"Hotkey\":\"CapsLock\",\"HoldThresholdMs\":280,\"DeadZoneDip\":64,\"WheelRadiusDip\":252,\"WheelMode\":\"ScreenCenter\"," +
            "\"ShortcutWheelItems\":[{\"Name\":\"坏目标\",\"Target\":\"   \"},{\"Name\":\"\",\"Target\":\"notepad.exe\"}]}");
        var loaded = ConfigStore.Load(path);
        Assert(loaded.WasSanitized && loaded.Warning is not null, "invalid shortcut file is sanitized with a warning");
        var items = loaded.Config.ShortcutWheelItems;
        Assert(items.Count == 1, $"empty-target entry dropped, got {items.Count}");
        Assert(items[0].Target == "notepad.exe" && items[0].Name == "notepad", "empty-name entry derived its name");

        // Second file: over-long name must be clipped and reported as sanitized.
        File.WriteAllText(path,
            "{\"SchemaVersion\":1,\"Hotkey\":\"CapsLock\",\"HoldThresholdMs\":280,\"DeadZoneDip\":64,\"WheelRadiusDip\":252,\"WheelMode\":\"ScreenCenter\"," +
            "\"ShortcutWheelItems\":[{\"Name\":\"" + new string('长', ConfigLimits.WheelShortcutNameMaxLength + 5) + "\",\"Target\":\"cmd.exe\"}]}");
        var clipped = ConfigStore.Load(path);
        Assert(clipped.WasSanitized && clipped.Warning is not null, "over-long name is sanitized");
        Assert(clipped.Config.ShortcutWheelItems.Count == 1 &&
               clipped.Config.ShortcutWheelItems[0].Name.Length == ConfigLimits.WheelShortcutNameMaxLength,
            $"over-long name clipped to {ConfigLimits.WheelShortcutNameMaxLength}");
    }
    finally
    {
        DeleteDirectoryEventually(directory);
    }
});

Test("app_config_clone_deep_copies_shortcut_list", () =>
{
    var original = AppConfig.CreateDefault();
    var clone = original.Clone();
    Assert(!ReferenceEquals(original.ShortcutWheelItems, clone.ShortcutWheelItems), "lists are distinct instances");
    Assert(!ReferenceEquals(original.ShortcutWheelItems[0], clone.ShortcutWheelItems[0]), "entries are distinct instances");

    clone.ShortcutWheelItems[0].Name = "被改了";
    clone.ShortcutWheelItems.RemoveAt(1);
    clone.ShortcutWheelItems.Add(new WheelShortcut { Name = "新增", Target = "x.exe" });

    Assert(original.ShortcutWheelItems.Count == 8, $"original count unchanged, got {original.ShortcutWheelItems.Count}");
    Assert(original.ShortcutWheelItems[0].Name == "此电脑", $"original entry unchanged, got {original.ShortcutWheelItems[0].Name}");
    Assert(clone.ShortcutWheelItems.Count == 8 && clone.ShortcutWheelItems[0].Name == "被改了", "clone mutates independently");
});

Test("startup_mode_defaults_migration_roundtrip_and_clone", () =>
{
    var directory = Path.Combine(TestScratchRoot(), "autostart-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    var path = Path.Combine(directory, "config.json");
    try
    {
        var fresh = AppConfig.CreateDefault();
        Assert(fresh.StartupMode == StartupModes.Normal && fresh.AutoStart, "fresh default is normal auto-start");
        Assert(fresh.Validate().Count == 0, "fresh default validates");

        var legacyOn = new AppConfig().Sanitize();
        Assert(legacyOn.StartupMode == StartupModes.Admin && legacyOn.AutoStart,
            "raw legacy AutoStart=true maps to admin mode");
        var legacyOff = new AppConfig { AutoStart = false }.Sanitize();
        Assert(legacyOff.StartupMode == StartupModes.None && !legacyOff.AutoStart,
            "legacy AutoStart=false maps to disabled");
        var invalid = new AppConfig { StartupMode = "NotAMode", AutoStart = true }.Sanitize();
        Assert(invalid.StartupMode == StartupModes.Normal && invalid.AutoStart,
            "unsupported explicit startup mode falls back to the public normal default");

        foreach (var mode in new[] { StartupModes.None, StartupModes.Normal, StartupModes.Admin })
        {
            var config = AppConfig.CreateDefault();
            config.StartupMode = mode;
            config.AutoStart = mode != StartupModes.None;
            ConfigStore.Save(path, config);
            var loaded = ConfigStore.Load(path);
            Assert(loaded.Warning is null && !loaded.WasSanitized, $"startup mode {mode} loads cleanly; warning={loaded.Warning}");
            Assert(loaded.Config.StartupMode == mode && loaded.Config.AutoStart == (mode != StartupModes.None),
                $"startup mode {mode} roundtrips");

            var clone = loaded.Config.Clone();
            clone.StartupMode = StartupModes.Admin;
            clone.AutoStart = true;
            Assert(loaded.Config.StartupMode == mode && loaded.Config.AutoStart == (mode != StartupModes.None),
                "clone changes StartupMode/AutoStart independently");
        }
    }
    finally
    {
        DeleteDirectoryEventually(directory);
    }
});

Test("config_store_legacy_schema1_startup_mode_migration", () =>
{
    var directory = Path.Combine(TestScratchRoot(), "legacy-startup-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    var path = Path.Combine(directory, "config.json");
    try
    {
        File.WriteAllText(path, "{\"SchemaVersion\":1,\"AutoStart\":true}");
        var loaded = ConfigStore.Load(path);
        Assert(loaded.Warning is null && !loaded.WasSanitized, "v1 AutoStart=true migrates silently");
        Assert(loaded.Config.ResolvedStartupMode == StartupModes.Admin && loaded.Config.AutoStart,
            "v1 AutoStart=true stays administrator auto-start");
        Assert(loaded.Config.SchemaVersion == AppConfig.CurrentSchemaVersion, "schema version upgraded in memory");

        File.WriteAllText(path, "{\"SchemaVersion\":1,\"AutoStart\":false}");
        var disabled = ConfigStore.Load(path);
        Assert(disabled.Warning is null && !disabled.WasSanitized, "v1 AutoStart=false migrates silently");
        Assert(disabled.Config.ResolvedStartupMode == StartupModes.None && !disabled.Config.AutoStart,
            "v1 AutoStart=false stays disabled");
    }
    finally
    {
        DeleteDirectoryEventually(directory);
    }
});

Test("log_rotation_threshold_and_relocation_cleanup_policy", () =>
{
    Assert(!LogRotationPolicy.ShouldRotate(0), "empty log does not rotate");
    Assert(!LogRotationPolicy.ShouldRotate(LogRotationPolicy.DefaultMaxBytes - 1), "below threshold does not rotate");
    Assert(LogRotationPolicy.ShouldRotate(LogRotationPolicy.DefaultMaxBytes), "at threshold rotates");
    Assert(LogRotationPolicy.ShouldRotate(1, 1), "custom threshold respected");
    Assert(!LogRotationPolicy.ShouldRotate(0, 0), "non-positive custom limit is clamped safely");

    Assert(RelocationCleanupPolicy.IsFingerprintFolderName("1.6.0-3f400-8df5eb7eefd1ad7"), "real relocation folder name accepted");
    Assert(!RelocationCleanupPolicy.IsFingerprintFolderName("notes"), "unrelated folder rejected");
    Assert(!RelocationCleanupPolicy.IsFingerprintFolderName("1.6.0"), "version-only name rejected");

    var candidates = new[]
    {
        new RelocationDirectoryCandidate("1.6.0-3f400-aaaa", 300, true, true, true),
        new RelocationDirectoryCandidate("1.5.0-3f400-bbbb", 200, true, true, false),
        new RelocationDirectoryCandidate("1.4.0-3f400-cccc", 100, true, true, false),
        new RelocationDirectoryCandidate("1.3.0-3f400-dddd", 400, true, true, false),
        new RelocationDirectoryCandidate("unrelated-dir", 500, true, true, false),
        new RelocationDirectoryCandidate("1.2.0-3f400-eeee", 600, false, true, false),
        new RelocationDirectoryCandidate("1.1.0-3f400-ffff", 700, true, false, false),
    };
    var selected = RelocationCleanupPolicy.SelectDeletable(candidates);
    Assert(selected.Count == 2 && selected.Contains("1.4.0-3f400-cccc") && selected.Contains("1.5.0-3f400-bbbb"),
        $"current and newest previous copy are kept; expected 2 older deletions, got: {string.Join(",", selected)}");
    Assert(!selected.Contains("1.6.0-3f400-aaaa"), "current running folder is never deleted");
    Assert(!selected.Contains("unrelated-dir") && !selected.Contains("1.2.0-3f400-eeee") && !selected.Contains("1.1.0-3f400-ffff"),
        "invalid/unrelated/incomplete folders are not selected");

    var selectAll = RelocationCleanupPolicy.SelectDeletable(candidates, keepNewestOthers: 0);
    Assert(selectAll.Count == 3 && !selectAll.Contains("1.6.0-3f400-aaaa"),
        "keepNewestOthers=0 selects all eligible non-current copies");
});

Test("fullscreen_heuristic_distinguishes_full_monitor_from_work_area", () =>
{
    Assert(FullscreenHeuristics.CoversMonitor(0, 0, 2560, 1440, 0, 0, 2560, 1440),
        "a window covering the whole monitor is treated as fullscreen");
    Assert(!FullscreenHeuristics.CoversMonitor(0, 0, 2560, 1392, 0, 0, 2560, 1440),
        "a normal maximized window leaving the taskbar strip is not fullscreen");
    Assert(FullscreenHeuristics.CoversMonitor(-1, -1, 2561, 1441, 0, 0, 2560, 1440),
        "window borders extending past the monitor still count");
    Assert(FullscreenHeuristics.CoversMonitor(2, 2, 2558, 1438, 0, 0, 2560, 1440),
        "two-pixel tolerance bridges DPI/border rounding");
    Assert(!FullscreenHeuristics.CoversMonitor(50, 50, 2500, 1400, 0, 0, 2560, 1440),
        "a large windowed app is not fullscreen");
    Assert(!FullscreenHeuristics.CoversMonitor(0, 0, 0, 1440, 0, 0, 2560, 1440),
        "empty window rect is rejected");
});

Test("selection_motion_spring_scale_lift_glow_and_ripple", () =>
{
    AssertClose(WheelMotion.IconScale(0), 1.0, 1e-12, "icon scale starts at base size");
    AssertClose(WheelMotion.IconScale(1), 1.0 + WheelMotion.IconScaleGain, 1e-12, "icon scale settles at the selected size");
    Assert(WheelMotion.IconScale(0.55) > WheelMotion.IconScale(1) + 0.001, "spring overshoots before settling");
    AssertClose(WheelMotion.IconLift(0), 0.0, 1e-12, "lift starts at zero");
    AssertClose(WheelMotion.IconLift(1), WheelMotion.IconLiftDip, 1e-12, "lift settles at the configured dip");
    AssertClose(WheelMotion.GlowAlpha(0), 0.0, 1e-12, "glow starts hidden");
    AssertClose(WheelMotion.GlowAlpha(1), WheelMotion.GlowOpacity, 1e-12, "glow settles at the configured opacity");
    AssertClose(WheelMotion.RippleAlpha(0), WheelMotion.RippleMaxOpacity, 1e-12, "ripple starts visible");
    AssertClose(WheelMotion.RippleAlpha(1), 0.0, 1e-12, "ripple ends completely faded");
    AssertClose(WheelMotion.RippleRadius(0, 20), 20.0, 1e-12, "ripple begins at its base radius");
    AssertClose(WheelMotion.RippleRadius(1, 20), 20.0 + WheelMotion.RippleExtraDip, 1e-12, "ripple expands by the configured distance");
    AssertClose(WheelMotion.Clamp01(double.NaN), 0.0, 1e-12, "non-finite progress clamps to zero");
});

Test("joystick_initial_state_validation_and_reset", () =>
{
    var joystick = new JoystickVector(240);
    AssertClose(joystick.X, 0, 1e-12, "initial x");
    AssertClose(joystick.Y, 0, 1e-12, "initial y");
    AssertClose(joystick.Magnitude, 0, 1e-12, "initial magnitude");
    AssertClose(joystick.MaxRadiusPx, 240, 1e-12, "max radius stored");
    Assert(!joystick.Add(0, 0), "zero delta reports no change");
    AssertClose(joystick.Magnitude, 0, 1e-12, "zero delta keeps the position at the origin");

    Assert(joystick.Add(80, 0), "non-zero delta reports a change");
    AssertClose(joystick.X, 80, 1e-9, "x after add");
    joystick.Reset();
    AssertClose(joystick.X, 0, 1e-12, "x reset to zero");
    AssertClose(joystick.Y, 0, 1e-12, "y reset to zero");
    AssertClose(joystick.Magnitude, 0, 1e-12, "magnitude reset to zero");

    foreach (var invalid in new[] { 0.0, -1.0, -240.0, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
    {
        var threw = false;
        try
        {
            _ = new JoystickVector(invalid);
        }
        catch (ArgumentOutOfRangeException)
        {
            threw = true;
        }
        Assert(threw, $"max radius {invalid} must throw ArgumentOutOfRangeException");
    }
});

Test("joystick_dead_zone_and_direction_selection", () =>
{
    const double deadZone = 64;
    const int count = 8;

    var inside = new JoystickVector(240);
    inside.Add(40, 0);
    Assert(WheelMath.GetSelectionIndex(inside.X, inside.Y, count, deadZone) == -1, "40px right stays inside the dead zone");
    inside.Reset();
    inside.Add(0, -40);
    Assert(WheelMath.GetSelectionIndex(inside.X, inside.Y, count, deadZone) == -1, "40px up stays inside the dead zone");

    var justOutside = new JoystickVector(240);
    justOutside.Add(0, -65);
    Assert(WheelMath.GetSelectionIndex(justOutside.X, justOutside.Y, count, deadZone) == 0, "just past the dead zone upwards selects the top sector");

    var expected = new[] { 0, 1, 2, 3, 4, 5, 6, 7 };
    for (var i = 0; i < count; i++)
    {
        var radians = (-90 + i * 360.0 / count) * Math.PI / 180.0;
        var joystick = new JoystickVector(240);
        joystick.Add((int)Math.Round(Math.Cos(radians) * 100), (int)Math.Round(Math.Sin(radians) * 100));
        var index = WheelMath.GetSelectionIndex(joystick.X, joystick.Y, count, deadZone);
        Assert(index == expected[i], $"direction {i} should select sector {expected[i]}, got {index}");
    }
});

Test("joystick_accumulates_and_holds_without_decay", () =>
{
    var joystick = new JoystickVector(300);
    Assert(joystick.Add(30, 0), "first add");
    Assert(joystick.Add(30, 0), "second add");
    Assert(joystick.Add(30, 0), "third add");
    AssertClose(joystick.X, 90, 1e-9, "x accumulates across adds");
    AssertClose(joystick.Y, 0, 1e-9, "y unchanged by horizontal adds");
    AssertClose(joystick.Magnitude, 90, 1e-9, "magnitude accumulates");

    joystick.Add(0, 40);
    AssertClose(joystick.X, 90, 1e-9, "x kept after a vertical add");
    AssertClose(joystick.Y, 40, 1e-9, "y accumulates");
    AssertClose(joystick.Magnitude, Math.Sqrt(90 * 90 + 40 * 40), 1e-9, "combined magnitude");

    var x = joystick.X;
    var y = joystick.Y;
    Thread.Sleep(30); // no time dependency: holding must not auto-centre or decay
    AssertClose(joystick.X, x, 0, "position holds without add (x)");
    AssertClose(joystick.Y, y, 0, "position holds without add (y)");
    AssertClose(joystick.Magnitude, Math.Sqrt(x * x + y * y), 0, "holding keeps the magnitude, no auto-centre");
});

Test("joystick_clamps_at_radius_and_keeps_direction", () =>
{
    var joystick = new JoystickVector(240);
    for (var i = 0; i < 400; i++)
        Assert(joystick.Add(50, 0), $"rightward add {i} reports a change");

    AssertClose(joystick.Magnitude, 240, 1e-9, "rightward saturation hits exactly the radius");
    Assert(joystick.X > 0 && Math.Abs(joystick.Y) < 1e-9, "still pointing right after saturation");
    Assert(WheelMath.GetSelectionIndex(joystick.X, joystick.Y, 8, 64) == 2, "saturated right selects the right sector");

    var before = joystick.Magnitude;
    joystick.Add(50, 0);
    AssertClose(joystick.Magnitude, before, 1e-12, "further push does not grow past the radius");

    var diagonal = new JoystickVector(240);
    diagonal.Add(1_000_000, -1_000_000);
    AssertClose(diagonal.Magnitude, 240, 1e-9, "diagonal oversize clamps to the radius");
    Assert(diagonal.X > 0 && diagonal.Y < 0, "diagonal keeps its direction");
    AssertClose(Math.Abs(diagonal.X), Math.Abs(diagonal.Y), 1e-9, "diagonal stays at 45 degrees");
});

Test("joystick_pull_back_and_reverse_direction", () =>
{
    var joystick = new JoystickVector(240);
    for (var i = 0; i < 20; i++)
        joystick.Add(50, 0);
    Assert(WheelMath.GetSelectionIndex(joystick.X, joystick.Y, 8, 64) == 2, "pushed right selects the right sector");
    AssertClose(joystick.Magnitude, 240, 1e-9, "pushed to the right rim");

    joystick.Add(-50, 0); // 190
    AssertClose(joystick.Magnitude, 190, 1e-9, "pulling back reduces the magnitude");
    Assert(joystick.Magnitude < 240, "magnitude strictly decreases while pulling back");

    joystick.Add(-50, 0); // 140
    joystick.Add(-50, 0); // 90
    joystick.Add(-50, 0); // 40 -> back near the origin, inside the dead zone
    Assert(Math.Abs(joystick.X) < 64 && Math.Abs(joystick.Y) < 64, "back near the origin");
    Assert(WheelMath.GetSelectionIndex(joystick.X, joystick.Y, 8, 64) == -1, "near the centre clears the selection");

    joystick.Add(-50, 0); // -10
    Assert(WheelMath.GetSelectionIndex(joystick.X, joystick.Y, 8, 64) == -1, "still inside the dead zone just left of centre");
    joystick.Add(-50, 0); // -60
    Assert(WheelMath.GetSelectionIndex(joystick.X, joystick.Y, 8, 64) == -1, "-60 is still inside the dead zone");
    joystick.Add(-50, 0); // -110
    Assert(WheelMath.GetSelectionIndex(joystick.X, joystick.Y, 8, 64) == 6, "pushing left now selects the left sector, not stuck on the right");
});

Test("joystick_all_sector_directions_reachable_without_debounce", () =>
{
    const int count = 8;
    const double deadZone = 64;
    var joystick = new JoystickVector(240);
    var radius = 0.8 * joystick.MaxRadiusPx;
    for (var i = 0; i < count; i++)
    {
        var radians = (-90 + i * 360.0 / count) * Math.PI / 180.0;
        var targetX = Math.Cos(radians) * radius;
        var targetY = Math.Sin(radians) * radius;
        var dx = (int)Math.Round(targetX - joystick.X);
        var dy = (int)Math.Round(targetY - joystick.Y);
        joystick.Add(dx, dy);
        Assert(joystick.Magnitude <= joystick.MaxRadiusPx + 1e-9, $"direction {i} stays within the radius");
        var index = WheelMath.GetSelectionIndex(joystick.X, joystick.Y, count, deadZone);
        Assert(index == i, $"direction {i} selects sector {i} immediately (no debounce), got {index}");
    }
});

Test("joystick_extreme_input_stays_finite_and_clamped", () =>
{
    var joystick = new JoystickVector(240);
    Assert(joystick.Add(int.MaxValue, int.MaxValue), "extreme add reports a change");
    Assert(double.IsFinite(joystick.X) && double.IsFinite(joystick.Y), "extreme add keeps finite coordinates");
    Assert(double.IsFinite(joystick.Magnitude), "extreme add keeps a finite magnitude");
    AssertClose(joystick.Magnitude, 240, 1e-6, "extreme add clamps to the radius");
    Assert(joystick.X > 0 && joystick.Y > 0, "extreme diagonal keeps its quadrant");
});

Test("wheel_page_cycle_wraps_and_clamps", () =>
{
    Assert(WheelPageCycle.Next(0, 0) == -1, "no pages -> -1");
    Assert(WheelPageCycle.Next(5, 0) == -1, "no pages ignores current index");
    Assert(WheelPageCycle.Next(0, 1) == 0 && WheelPageCycle.Next(7, 1) == 0, "a single page stays at 0");
    Assert(WheelPageCycle.Next(0, 3) == 1, "0 -> 1");
    Assert(WheelPageCycle.Next(1, 3) == 2, "1 -> 2");
    Assert(WheelPageCycle.Next(2, 3) == 0, "2 -> 0 (wrap)");
    Assert(WheelPageCycle.Next(-5, 3) == 1, "negative current clamps to 0 then advances to 1");
    Assert(WheelPageCycle.Next(10, 3) == 0, "oversized current clamps to 2 then wraps to 0");
    Assert(WheelPageCycle.Next(int.MaxValue, 3) == 0, "extreme current index is safe");
});

Console.WriteLine($"RESULT passed={passed} failed={failures}");
return failures == 0 ? 0 : 1;

static double AngularDifference(double a, double b)
{
    var difference = Math.Abs(WheelMath.NormalizeAngle(a) - WheelMath.NormalizeAngle(b));
    return Math.Min(difference, 360.0 - difference);
}

static void DeleteDirectoryEventually(string directory)
{
    // Antivirus/indexers can briefly hold a freshly written folder on Windows. Retry,
    // and treat "already gone" as success so cleanup never turns a passing test red.
    for (var attempt = 0; attempt < 8; attempt++)
    {
        try
        {
            if (!Directory.Exists(directory))
                return;
            Directory.Delete(directory, recursive: true);
            return;
        }
        catch (IOException)
        {
            Thread.Sleep(80);
        }
        catch (UnauthorizedAccessException)
        {
            Thread.Sleep(80);
        }
    }
}

static string TestScratchRoot()
{
    // Keep scratch folders beside the test binaries. Some managed-code sandboxes allow
    // writes in the workspace but deny creating directories directly under the user TEMP.
    var root = Path.Combine(AppContext.BaseDirectory, "test-temp");
    Directory.CreateDirectory(root);
    return root;
}
