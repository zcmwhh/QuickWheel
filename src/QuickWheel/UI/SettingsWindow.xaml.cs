using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using QuickWheel.Core;
using QuickWheel.Models;
using QuickWheel.Native;
using QuickWheel.Services;

namespace QuickWheel.UI;

public partial class SettingsWindow : Window
{
    private readonly List<RadioButton> _hotkeyButtons = [];
    private AppConfig _shownConfig;
    private bool _suppressEvents;
    private bool _allowClose;
    private IReadOnlyList<TaskbarAppInfo>? _lastPreviewApps;
    private List<WheelShortcut> _shortcutDraft = [];

    public SettingsWindow(AppConfig config)
    {
        InitializeComponent();
        UiTheme.ApplyLightWindow(this);
        _shownConfig = config.Clone().Sanitize();
        BuildHotkeyChips();
        LoadFromConfig(_shownConfig);
        SourceInitialized += OnSourceInitialized;
    }

    public event Func<AppConfig, string?>? SaveRequested;
    public event Action? RefreshPreviewRequested;

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        UiTheme.ApplyLightWindowChrome(this);
    }

    private void BuildHotkeyChips()
    {
        var chipStyle = (Style)FindResource("HotkeyChip");
        foreach (var option in Hotkeys.Options)
        {
            var chip = new RadioButton
            {
                Content = option.ShortName,
                Tag = option.Id,
                GroupName = "QuickWheelHotkey",
                Style = chipStyle,
                Margin = new Thickness(0, 0, 8, 8),
                ToolTip = option.ShortDescription,
                Focusable = true,
            };
            chip.Checked += HotkeyChip_Checked;
            _hotkeyButtons.Add(chip);
            HotkeyPanel.Children.Add(chip);
        }
    }

    internal void PrepareForShow(AppConfig config)
    {
        _shownConfig = config.Clone().Sanitize();
        LoadFromConfig(_shownConfig);
        if (_lastPreviewApps is not null)
            SetPreviewApps(_lastPreviewApps, null);
        StatusText.Text = "设置保存在本机，不会上传任何数据。";
        StatusText.Foreground = new SolidColorBrush(Color.FromRgb(107, 124, 144));
    }

    private void LoadFromConfig(AppConfig config)
    {
        _suppressEvents = true;
        try
        {
            foreach (var chip in _hotkeyButtons)
                chip.IsChecked = string.Equals(chip.Tag as string, config.Hotkey, StringComparison.OrdinalIgnoreCase);
            if (_hotkeyButtons.Count > 0 && _hotkeyButtons.TrueForAll(c => c.IsChecked != true))
                _hotkeyButtons[0].IsChecked = true;
            ModeCenterRadio.IsChecked = !string.Equals(config.WheelMode, WheelModes.CursorFollow, StringComparison.OrdinalIgnoreCase);
            ModeCursorRadio.IsChecked = string.Equals(config.WheelMode, WheelModes.CursorFollow, StringComparison.OrdinalIgnoreCase);
            HoldSlider.Value = config.HoldThresholdMs;
            DeadZoneSlider.Value = config.DeadZoneDip;
            RadiusSlider.Value = config.WheelRadiusDip;
            var startupMode = config.ResolvedStartupMode;
            StartupNoneRadio.IsChecked = startupMode == StartupModes.None;
            StartupNormalRadio.IsChecked = startupMode == StartupModes.Normal;
            StartupAdminRadio.IsChecked = startupMode == StartupModes.Admin;
            UpdateValueLabels();
            UpdateHotkeyHint();
            UpdateModeHint();
            _shortcutDraft = WheelShortcuts.CloneList(config.ShortcutWheelItems);
            UpdateShortcutSummary();
            ApplyPreviewSettings();
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void UpdateValueLabels()
    {
        HoldValueText.Text = $"{Math.Round(HoldSlider.Value):0} ms";
        DeadZoneValueText.Text = $"{Math.Round(DeadZoneSlider.Value):0}";
        RadiusValueText.Text = $"{Math.Round(RadiusSlider.Value):0}";
    }

    private string SelectedHotkeyId()
    {
        foreach (var chip in _hotkeyButtons)
        {
            if (chip.IsChecked == true)
                return chip.Tag as string ?? Hotkeys.DefaultId;
        }
        return Hotkeys.DefaultId;
    }

    private string SelectedWheelMode()
        => ModeCursorRadio.IsChecked == true ? WheelModes.CursorFollow : WheelModes.ScreenCenter;

    private void UpdateHotkeyHint()
    {
        var id = SelectedHotkeyId();
        HotkeyHintText.Text = Hotkeys.TryGet(id, out var option) ? option.ShortDescription + "。" : string.Empty;
    }

    private void UpdateModeHint()
    {
        ModeHintText.Text = SelectedWheelMode() == WheelModes.ScreenCenter
            ? "圆盘固定在主屏幕正中；选向期间隐藏光标并屏蔽鼠标移动，结束后光标回到唤出前的位置。显示期间按左键可循环切换圆盘。"
            : "圆盘在触发时的鼠标位置弹出；光标保持可见并实际移动，按相对圆心的方向与中心死区选向。显示期间按左键可循环切换圆盘。";
    }

    private void UpdateShortcutSummary()
    {
        ShortcutSummaryText.Text = _shortcutDraft.Count == 0
            ? "未设置条目 · 第二轮盘为空"
            : $"{_shortcutDraft.Count} 个快捷方式 · 左键循环切换";
    }

    private void EditShortcuts_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ShortcutEditorWindow(_shortcutDraft) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Result is not null)
        {
            _shortcutDraft = WheelShortcuts.CloneList(dialog.Result);
            UpdateShortcutSummary();
            MarkDirty();
        }
    }

    private void ApplyPreviewSettings()
    {
        var radius = Math.Max(1, RadiusSlider.Value);
        var deadZone = DeadZoneSlider.Value;
        var scale = Math.Min(0.66, 168.0 / radius);
        var previewRadius = radius * scale;
        var previewDeadZone = Math.Max(40.0, Math.Min(deadZone * scale, previewRadius - 72.0));
        PreviewWheel.Radius = previewRadius;
        PreviewWheel.DeadZone = Math.Max(24.0, previewDeadZone);
    }

    internal void SetPreviewApps(IReadOnlyList<TaskbarAppInfo>? apps, string? error)
    {
        _lastPreviewApps = apps;
        var actual = apps ?? Array.Empty<TaskbarAppInfo>();
        var items = WheelItemFactory.FromApps(actual);
        PreviewWheel.Items = items;
        PreviewWheel.SelectedIndex = items.Count == 0 ? -1 : Math.Min(2, items.Count - 1);
        ApplyPreviewSettings();
        if (error is not null)
            PreviewCountText.Text = $"读取提示：{error}";
        else if (apps is null)
            PreviewCountText.Text = "正在读取任务栏…";
        else
            PreviewCountText.Text = $"当前任务栏 · {actual.Count} 个应用";
    }

    private AppConfig ReadConfigFromControls()
    {
        var config = new AppConfig
        {
            SchemaVersion = AppConfig.CurrentSchemaVersion,
            Hotkey = SelectedHotkeyId(),
            WheelMode = SelectedWheelMode(),
            HoldThresholdMs = (int)Math.Round(HoldSlider.Value),
            DeadZoneDip = Math.Round(DeadZoneSlider.Value, 1),
            WheelRadiusDip = Math.Round(RadiusSlider.Value, 1),
            StartupMode = SelectedStartupMode(),
            AutoStart = SelectedStartupMode() != StartupModes.None,
            ShortcutWheelItems = WheelShortcuts.CloneList(_shortcutDraft),
        };
        return config;
    }

    private void HotkeyChip_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents)
            return;
        UpdateHotkeyHint();
        MarkDirty();
    }

    private void ModeChip_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || !IsInitialized)
            return;
        UpdateModeHint();
        MarkDirty();
    }

    private void SettingSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressEvents || !IsInitialized)
            return;
        UpdateValueLabels();
        ApplyPreviewSettings();
        MarkDirty();
    }

    private string SelectedStartupMode()
    {
        if (StartupAdminRadio.IsChecked == true)
            return StartupModes.Admin;
        if (StartupNormalRadio.IsChecked == true)
            return StartupModes.Normal;
        return StartupModes.None;
    }

    private void StartupMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || !IsInitialized)
            return;
        MarkDirty();
    }

    private void MarkDirty()
    {
        SetStatus("有尚未保存的更改。", false);
    }

    private void SetStatus(string text, bool isError)
    {
        StatusText.Text = text;
        StatusText.Foreground = isError
            ? new SolidColorBrush(Color.FromRgb(217, 71, 63))
            : new SolidColorBrush(Color.FromRgb(61, 111, 168));
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        var candidate = ReadConfigFromControls();
        var errors = candidate.Validate();
        if (errors.Count > 0)
        {
            SetStatus(string.Join(" ", errors), true);
            return;
        }

        var error = SaveRequested?.Invoke(candidate);
        if (!string.IsNullOrEmpty(error))
        {
            SetStatus(error, true);
            return;
        }

        _shownConfig = candidate.Clone();
        SetStatus("已保存，新设置立即生效。", false);
    }

    private void ResetButton_Click(object sender, RoutedEventArgs e)
    {
        LoadFromConfig(AppConfig.CreateDefault());
        SetStatus("已恢复默认值，点击“保存设置”后生效。", false);
    }

    private void RefreshPreview_Click(object sender, RoutedEventArgs e)
    {
        PreviewCountText.Text = "正在读取任务栏…";
        RefreshPreviewRequested?.Invoke();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    internal void CloseForExit()
    {
        _allowClose = true;
        Close();
    }
}
