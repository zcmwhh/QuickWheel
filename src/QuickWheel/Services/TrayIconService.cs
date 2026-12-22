using System;
using System.Drawing;
using System.IO;
using System.Windows;
using QuickWheel.Core;
using Forms = System.Windows.Forms;

namespace QuickWheel.Services;

/// <summary>System tray icon, native context menu, and balloon notifications.</summary>
internal sealed class TrayIconService : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Forms.ToolStripMenuItem _settingsItem;
    private readonly Forms.ToolStripMenuItem _refreshItem;
    private readonly Forms.ToolStripMenuItem _elevateItem;
    private readonly Forms.ToolStripMenuItem _exitItem;
    private readonly Icon _icon;
    private AppConfig _config;

    public TrayIconService(AppConfig config, bool elevated = false)
    {
        _config = config.Clone();
        _icon = LoadTrayIcon();
        _menu = new Forms.ContextMenuStrip
        {
            ShowImageMargin = false,
            Font = new Font("Microsoft YaHei UI", 9.5f),
            Padding = new Forms.Padding(4, 4, 4, 4),
        };

        var titleItem = new Forms.ToolStripMenuItem("快捷轮盘")
        {
            Enabled = false,
            Font = new Font("Microsoft YaHei UI", 9.5f, System.Drawing.FontStyle.Bold),
        };
        _settingsItem = new Forms.ToolStripMenuItem("打开设置…");
        _refreshItem = new Forms.ToolStripMenuItem("刷新任务栏应用");
        _elevateItem = new Forms.ToolStripMenuItem(
            elevated ? "已以管理员身份运行" : "以管理员身份重新启动…")
        {
            Enabled = !elevated,
            ToolTipText = elevated
                ? "任务管理器等管理员窗口位于前台时也可呼出轮盘。"
                : "仅在你需要任务管理器等管理员窗口位于前台时使用；会弹出用户账户控制（UAC）确认。",
        };
        _exitItem = new Forms.ToolStripMenuItem("退出快捷轮盘");
        _settingsItem.Click += (_, _) => SettingsRequested?.Invoke();
        _refreshItem.Click += (_, _) => RefreshRequested?.Invoke();
        _elevateItem.Click += (_, _) => ElevationRequested?.Invoke();
        _exitItem.Click += (_, _) => ExitRequested?.Invoke();
        _menu.Items.Add(titleItem);
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(_settingsItem);
        _menu.Items.Add(_refreshItem);
        _menu.Items.Add(_elevateItem);
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(_exitItem);

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _icon,
            Text = BuildTooltip(),
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _notifyIcon.MouseDoubleClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
                SettingsRequested?.Invoke();
        };
    }

    public event Action? SettingsRequested;
    public event Action? RefreshRequested;
    public event Action? ElevationRequested;
    public event Action? ExitRequested;

    public void UpdateConfig(AppConfig config)
    {
        _config = config.Clone();
        _notifyIcon.Text = BuildTooltip();
    }

    public void ShowInfo(string title, string text)
        => _notifyIcon.ShowBalloonTip(3500, title, text, Forms.ToolTipIcon.Info);

    public void ShowError(string text)
        => _notifyIcon.ShowBalloonTip(5000, "快捷轮盘", text, Forms.ToolTipIcon.Warning);

    private string BuildTooltip()
    {
        var hotkey = Hotkeys.TryGet(_config.Hotkey, out var option) ? option.ShortName : "CapsLock";
        var text = $"快捷轮盘 · 按住 {hotkey} 约 {_config.HoldThresholdMs} 毫秒呼出";
        return text.Length <= 120 ? text : text[..120];
    }

    private static Icon LoadTrayIcon()
    {
        var resource = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/QuickWheel.ico"));
        if (resource?.Stream is null)
            return (Icon)SystemIcons.Application.Clone();
        using var stream = resource.Stream;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        copy.Position = 0;
        return new Icon(copy, Forms.SystemInformation.SmallIconSize);
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _icon.Dispose();
    }
}
