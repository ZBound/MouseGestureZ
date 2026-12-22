using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MouseGestureZ.Models;
using MouseGestureZ.Services;
using MouseGestureZ.UI.Dialogs;

namespace MouseGestureZ.UI.Pages;

public partial class HotkeysPage : System.Windows.Controls.UserControl
{
    private readonly ConfigService _configService;
    private bool _loading;

    public sealed class HotkeyRow
    {
        public HotkeyRule Rule { get; }
        private readonly ConfigService _cfg;
        public HotkeyRow(HotkeyRule rule, ConfigService cfg, string scope)
        {
            Rule = rule;
            _cfg = cfg;
            Scope = scope;
        }
        public bool Enabled
        {
            get => Rule.Enabled;
            set { if (Rule.Enabled != value) { Rule.Enabled = value; _cfg.Save(); } }
        }
        public string KeyCombo => Rule.KeyCombo;
        public string Name => Rule.Name;
        public string Scope { get; }
        public string ActionSummary => string.Join(" → ", Rule.Actions.Select(ActionExecutor.DescribeAction));
    }

    public HotkeysPage(ConfigService configService)
    {
        InitializeComponent();
        _configService = configService;
        RefreshAll();
    }

    public void RefreshAll()
    {
        _loading = true;
        var cfg = _configService.Current;
        TaskbarWheelCheck.IsChecked = cfg.Taskbar.WheelVolumeControl;
        TaskbarMuteCheck.IsChecked = cfg.Taskbar.MiddleClickEmptyMute;

        var groupMap = cfg.TargetGroups.ToDictionary(g => g.Id, g => g.Name, StringComparer.OrdinalIgnoreCase);
        var rows = new List<HotkeyRow>();
        foreach (var hk in cfg.Hotkeys)
        {
            string scope = string.IsNullOrEmpty(hk.TargetGroupId)
                ? "全局"
                : $"仅 {(groupMap.TryGetValue(hk.TargetGroupId, out var n) ? n : hk.TargetGroupId)}";
            rows.Add(new HotkeyRow(hk, _configService, scope));
        }
        HotkeysList.ItemsSource = rows;
        _loading = false;
    }

    private void OnTaskbarChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _configService.Current.Taskbar.WheelVolumeControl = TaskbarWheelCheck.IsChecked == true;
        _configService.Current.Taskbar.MiddleClickEmptyMute = TaskbarMuteCheck.IsChecked == true;
        _configService.Save();
    }

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        var dlg = new HotkeyRuleDialog(_configService.Current) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() == true)
        {
            _configService.Current.Hotkeys.Add(dlg.ResultRule);
            _configService.Save();
            RefreshAll();
        }
    }

    private void OnRowCardClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && sender is FrameworkElement fe && fe.DataContext is HotkeyRow row)
            EditRule(row);
    }

    private void OnEditRow(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is HotkeyRow row)
            EditRule(row);
    }

    private void EditRule(HotkeyRow row)
    {
        var dlg = new HotkeyRuleDialog(_configService.Current, row.Rule) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() == true)
        {
            int idx = _configService.Current.Hotkeys.FindIndex(h => h.Id == row.Rule.Id);
            if (idx >= 0) _configService.Current.Hotkeys[idx] = dlg.ResultRule;
            _configService.Save();
            RefreshAll();
        }
    }

    private void OnDeleteRow(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is HotkeyRow row)
        {
            if (FluentDialog.ShowConfirm(Window.GetWindow(this), "确认删除", $"确定删除快捷键「{row.Name}」吗？", "删除", "取消", isDanger: true))
            {
                _configService.Current.Hotkeys.RemoveAll(h => h.Id == row.Rule.Id);
                _configService.Save();
                RefreshAll();
            }
        }
    }
}
