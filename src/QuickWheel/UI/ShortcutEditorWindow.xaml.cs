using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using QuickWheel.Core;

namespace QuickWheel.UI;

/// <summary>Draft editor for the second wheel. Changes become persistent only after the main settings Save.</summary>
public partial class ShortcutEditorWindow : Window
{
    private readonly ObservableCollection<EditableShortcut> _items = [];
    private bool _loadingSelection;
    private IReadOnlyList<WheelShortcut>? _result;

    public ShortcutEditorWindow(IEnumerable<WheelShortcut> shortcuts)
    {
        InitializeComponent();
        UiTheme.ApplyLightWindow(this);
        foreach (var item in shortcuts)
            _items.Add(EditableShortcut.From(item));
        ShortcutList.ItemsSource = _items;
        ShortcutList.SelectedIndex = _items.Count > 0 ? 0 : -1;
        UpdateButtons();
    }

    internal IReadOnlyList<WheelShortcut>? Result => _result;

    private EditableShortcut? Selected => ShortcutList.SelectedItem as EditableShortcut;

    private void ShortcutList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSelection)
            return;
        LoadFieldsFromSelection();
        UpdateButtons();
        EditStatusText.Text = string.Empty;
    }

    private void LoadFieldsFromSelection()
    {
        _loadingSelection = true;
        try
        {
            var item = Selected;
            FieldsPanel.IsEnabled = item is not null;
            NameBox.Text = item?.Name ?? string.Empty;
            TargetBox.Text = item?.Target ?? string.Empty;
            ArgumentsBox.Text = item?.Arguments ?? string.Empty;
            IconPathBox.Text = item?.IconPath ?? string.Empty;
        }
        finally
        {
            _loadingSelection = false;
        }
    }

    private void Field_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingSelection)
            return;
        var item = Selected;
        if (item is null)
            return;
        item.Name = NameBox.Text;
        item.Target = TargetBox.Text;
        item.Arguments = ArgumentsBox.Text;
        item.IconPath = IconPathBox.Text;
    }

    private void AddButton_Click(object sender, RoutedEventArgs e)
    {
        if (_items.Count >= ConfigLimits.WheelShortcutMaxCount)
        {
            SetStatus($"最多只能添加 {ConfigLimits.WheelShortcutMaxCount} 个系统快捷方式。");
            return;
        }
        var item = new EditableShortcut { Name = "新快捷方式", Target = string.Empty };
        _items.Add(item);
        ShortcutList.SelectedItem = item;
        ShortcutList.ScrollIntoView(item);
        NameBox.Focus();
        NameBox.SelectAll();
        SetStatus("已添加新条目，请填写名称和启动目标。", false);
        UpdateButtons();
    }

    private void RemoveButton_Click(object sender, RoutedEventArgs e)
    {
        var index = ShortcutList.SelectedIndex;
        if (index < 0 || index >= _items.Count)
            return;
        _items.RemoveAt(index);
        ShortcutList.SelectedIndex = _items.Count == 0 ? -1 : Math.Min(index, _items.Count - 1);
        if (_items.Count == 0)
            LoadFieldsFromSelection();
        UpdateButtons();
        SetStatus("已删除，点击“确定”后再到主窗口保存。", false);
    }

    private void MoveUpButton_Click(object sender, RoutedEventArgs e) => MoveSelected(-1);
    private void MoveDownButton_Click(object sender, RoutedEventArgs e) => MoveSelected(1);

    private void MoveSelected(int offset)
    {
        var item = Selected;
        if (item is null)
            return;
        var index = _items.IndexOf(item);
        var target = index + offset;
        if (target < 0 || target >= _items.Count)
            return;
        _items.Move(index, target);
        ShortcutList.SelectedItem = item;
        ShortcutList.ScrollIntoView(item);
        UpdateButtons();
        SetStatus("顺序已调整，点击“确定”后再到主窗口保存。", false);
    }

    private void ResetButton_Click(object sender, RoutedEventArgs e)
    {
        _items.Clear();
        foreach (var entry in WheelShortcuts.CreateDefaults())
            _items.Add(EditableShortcut.From(entry));
        ShortcutList.SelectedIndex = _items.Count > 0 ? 0 : -1;
        UpdateButtons();
        SetStatus("已恢复默认的 8 个系统快捷方式（尚未保存）。", false);
    }

    private void BrowseTarget_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择启动目标",
            Filter = "程序或快捷方式|*.exe;*.lnk;*.cmd;*.bat;*.msc;*.url|所有文件|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) != true)
            return;
        TargetBox.Text = dialog.FileName;
        if (string.IsNullOrWhiteSpace(NameBox.Text) || NameBox.Text == "新快捷方式")
            NameBox.Text = Path.GetFileNameWithoutExtension(dialog.FileName);
    }

    private void BrowseIcon_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择图标来源",
            Filter = "图标或图片|*.ico;*.png;*.exe;*.dll;*.lnk|所有文件|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) == true)
            IconPathBox.Text = dialog.FileName;
    }

    private void OkButton_Click(object sender, RoutedEventArgs e)
    {
        var entries = _items.Select(item => item.ToShortcut()).ToList();
        var errors = WheelShortcuts.ValidateList(entries);
        if (errors.Count > 0)
        {
            SetStatus(string.Join(" ", errors.Take(4)), true);
            return;
        }
        _result = entries;
        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void UpdateButtons()
    {
        var selectedIndex = ShortcutList.SelectedIndex;
        RemoveButton.IsEnabled = selectedIndex >= 0;
        MoveUpButton.IsEnabled = selectedIndex > 0;
        MoveDownButton.IsEnabled = selectedIndex >= 0 && selectedIndex < _items.Count - 1;
    }

    private void SetStatus(string text, bool isError = true)
    {
        EditStatusText.Text = text;
        EditStatusText.Foreground = isError
            ? new SolidColorBrush(Color.FromRgb(217, 71, 63))
            : new SolidColorBrush(Color.FromRgb(94, 109, 126));
    }

    private sealed class EditableShortcut : INotifyPropertyChanged
    {
        private string _name = string.Empty;
        private string _target = string.Empty;
        private string _arguments = string.Empty;
        private string _iconPath = string.Empty;

        public string Name
        {
            get => _name;
            set { _name = value ?? string.Empty; OnPropertyChanged(); }
        }

        public string Target
        {
            get => _target;
            set { _target = value ?? string.Empty; OnPropertyChanged(); OnPropertyChanged(nameof(TargetPreview)); }
        }

        public string Arguments
        {
            get => _arguments;
            set { _arguments = value ?? string.Empty; OnPropertyChanged(); }
        }

        public string IconPath
        {
            get => _iconPath;
            set { _iconPath = value ?? string.Empty; OnPropertyChanged(); }
        }

        public string TargetPreview => string.IsNullOrWhiteSpace(_target) ? "未设置启动目标" : _target;

        public event PropertyChangedEventHandler? PropertyChanged;

        public static EditableShortcut From(WheelShortcut source) => new()
        {
            Name = source.Name,
            Target = source.Target,
            Arguments = source.Arguments,
            IconPath = source.IconPath,
        };

        public WheelShortcut ToShortcut() => new()
        {
            Name = Name.Trim(),
            Target = Target.Trim(),
            Arguments = Arguments.Trim(),
            IconPath = IconPath.Trim(),
        };

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

        public override string ToString() => string.IsNullOrWhiteSpace(Name) ? "新快捷方式" : Name;
    }
}
