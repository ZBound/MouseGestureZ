using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using MouseGestureZ.Models;
using MouseGestureZ.Native;
using MouseGestureZ.Services;

namespace MouseGestureZ.UI.Dialogs;

public partial class HotkeyRuleDialog : Window
{
    private readonly AppConfig _config;
    private readonly List<(string? Id, string Name)> _groupItems = new();
    private List<ActionStep> _actions;

    public HotkeyRule ResultRule { get; }

    public HotkeyRuleDialog(AppConfig config, HotkeyRule? existing = null)
    {
        InitializeComponent();
        _config = config;

        ResultRule = existing != null
            ? new HotkeyRule
            {
                Id = existing.Id,
                Name = existing.Name,
                Enabled = existing.Enabled,
                KeyCombo = existing.KeyCombo,
                TargetGroupId = existing.TargetGroupId,
                Actions = existing.Actions.Select(a => new ActionStep { Type = a.Type, Param1 = a.Param1, Param2 = a.Param2, Flag = a.Flag }).ToList()
            }
            : new HotkeyRule { Name = "新快捷键", KeyCombo = "Alt+X", Actions = new() { new ActionStep { Type = ActionType.ShowOsdToast, Param1 = "已触发" } } };

        _actions = ResultRule.Actions;

        _groupItems.Add((null, "全局（所有窗口生效）"));
        foreach (var g in config.TargetGroups) _groupItems.Add((g.Id, $"仅 {g.Name}"));
        TargetGroupCombo.ItemsSource = _groupItems.Select(g => g.Name).ToList();
        int gIdx = _groupItems.FindIndex(g => string.Equals(g.Id, ResultRule.TargetGroupId, StringComparison.OrdinalIgnoreCase));
        TargetGroupCombo.SelectedIndex = Math.Max(0, gIdx);

        NameBox.Text = ResultRule.Name;
        HotkeyBox.Text = ResultRule.KeyCombo;
        UpdateActionSummary();

        Loaded += (_, _) =>
        {
            DaemonIpcClient.SendCommand("CAPTURE_START");
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            Native.Win32Api.ApplyModernWindowChrome(hwnd, ThemeManager.IsDarkModeActive, useMica: false);
        };
        Closed += (_, _) => DaemonIpcClient.SendCommand("CAPTURE_END");
    }

    private void OnHotkeyBoxPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        e.Handled = true;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return;

        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0) return;

        var parts = new List<string>();
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) parts.Add("Ctrl");
        if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) parts.Add("Alt");
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) parts.Add("Shift");
        if ((Win32Api.GetAsyncKeyState(0x5B) & 0x8000) != 0 || (Win32Api.GetAsyncKeyState(0x5C) & 0x8000) != 0)
            parts.Add("Win");
        parts.Add(HotkeyEngine.FormatVkName(vk));
        HotkeyBox.Text = string.Join("+", parts);
    }

    private void OnClearHotkey(object sender, RoutedEventArgs e) => HotkeyBox.Text = string.Empty;

    private void UpdateActionSummary()
    {
        ActionSummaryText.Text = _actions.Count == 0
            ? "（未配置动作）"
            : string.Join(" → ", _actions.Select(ActionExecutor.DescribeAction));
    }

    private void OnEditActions(object sender, RoutedEventArgs e)
    {
        var dlg = new ActionChainDialog(_actions) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _actions = dlg.ResultSteps;
            UpdateActionSummary();
        }
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        string combo = HotkeyBox.Text.Trim();
        if (!HotkeyEngine.TryParseKeyCombo(combo, out _, out _, out _, out _, out _))
        {
            FluentDialog.ShowAlert(this, "快捷键格式无效", "请重新录制或输入有效的快捷键（如 Ctrl+Win+Z、Alt+Q）。");
            return;
        }
        ResultRule.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? combo : NameBox.Text.Trim();
        ResultRule.KeyCombo = combo;
        ResultRule.TargetGroupId = _groupItems[Math.Max(0, TargetGroupCombo.SelectedIndex)].Id;
        ResultRule.Actions = _actions;

        var conflict = RuleConflictChecker.FindHotkeyConflict(_config, ResultRule);
        if (conflict != null)
        {
            bool proceed = FluentDialog.ShowConfirm(
                this,
                "快捷键冲突提示",
                $"当前作用域内已存在相同的快捷键「{combo}」：\n现有规则：{conflict.Name}\n\n是否仍要保存？",
                "仍然保存",
                "返回修改");
            if (!proceed) return;
        }

        DialogResult = true;
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
