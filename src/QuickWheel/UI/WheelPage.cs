using System;
using System.Collections.Generic;
using QuickWheel.Core;
using QuickWheel.Models;

namespace QuickWheel.UI;

internal enum WheelPageKind
{
    TaskbarApps,
    Shortcuts,
}

/// <summary>A complete wheel page. Adding a new feature wheel later only requires adding a page here.</summary>
internal sealed class WheelPage
{
    public required WheelPageKind Kind { get; init; }
    public required string Key { get; init; }
    public required string Title { get; init; }
    public required IReadOnlyList<WheelItem> Items { get; init; }
}

internal static class WheelPageFactory
{
    public const string TaskbarKey = "taskbar-apps";
    public const string ShortcutsKey = "system-shortcuts";

    /// <summary>Builds the ordered deck. The first entry is always the taskbar wheel.</summary>
    public static IReadOnlyList<WheelPage> Build(
        IReadOnlyList<TaskbarAppInfo> taskbarApps,
        IReadOnlyList<WheelShortcut> shortcuts)
    {
        var pages = new List<WheelPage>
        {
            new()
            {
                Kind = WheelPageKind.TaskbarApps,
                Key = TaskbarKey,
                Title = "任务栏应用",
                Items = WheelItemFactory.FromApps(taskbarApps),
            },
            new()
            {
                Kind = WheelPageKind.Shortcuts,
                Key = ShortcutsKey,
                Title = "系统快捷方式",
                Items = WheelItemFactory.FromShortcuts(shortcuts),
            },
        };
        return pages;
    }
}
