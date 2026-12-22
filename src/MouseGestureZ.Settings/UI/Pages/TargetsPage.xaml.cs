using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MouseGestureZ.Models;
using MouseGestureZ.Overlays;
using MouseGestureZ.Services;
using MouseGestureZ.UI.Dialogs;

namespace MouseGestureZ.UI.Pages;

public partial class TargetsPage : System.Windows.Controls.UserControl
{
    private readonly ConfigService _configService;
    private bool _loading;

    private static readonly (TargetMatchKind Kind, string Label)[] MatchKinds =
    {
        (TargetMatchKind.ProcessName, "进程名 (exe)"),
        (TargetMatchKind.WindowClass, "窗口类名"),
        (TargetMatchKind.WindowTitleRegex, "标题正则")
    };

    public sealed class RuleRow
    {
        public TargetRule Rule { get; }
        public RuleRow(TargetRule r) => Rule = r;
        public string KindDisplay => Rule.Kind switch
        {
            TargetMatchKind.ProcessName => "进程名",
            TargetMatchKind.WindowClass => "窗口类名",
            TargetMatchKind.WindowTitleRegex => "标题正则",
            _ => Rule.Kind.ToString()
        };
        public string Value => Rule.Value;
    }

    public TargetsPage(ConfigService configService)
    {
        InitializeComponent();
        _configService = configService;
        RuleKindCombo.ItemsSource = MatchKinds.Select(k => k.Label).ToList();
        RuleKindCombo.SelectedIndex = 0;
        RefreshAll();
    }

    public void RefreshAll()
    {
        _loading = true;
        int prevIdx = GroupsList.SelectedIndex;
        AutoFullscreenCheck.IsChecked = _configService.Current.Engine.AutoIgnoreFullscreenGames;
        ExplorerIconCheck.IsChecked = _configService.Current.Engine.ExplorerIconPassThrough;

        GroupsList.Items.Clear();
        GroupsList.Items.Add("全局忽略列表");
        foreach (var g in _configService.Current.TargetGroups)
            GroupsList.Items.Add(g.Name);

        GroupsList.SelectedIndex = prevIdx >= 0 && prevIdx < GroupsList.Items.Count ? prevIdx : 0;
        _loading = false;
        RefreshRulesList();
    }

    private List<TargetRule>? GetActiveRuleList()
    {
        int idx = GroupsList.SelectedIndex;
        if (idx == 0) return _configService.Current.IgnoreTargets;
        if (idx > 0 && idx - 1 < _configService.Current.TargetGroups.Count)
            return _configService.Current.TargetGroups[idx - 1].Rules;
        return null;
    }

    private void RefreshRulesList()
    {
        int idx = GroupsList.SelectedIndex;
        SelectedGroupHeader.Text = idx == 0
            ? "全局忽略列表（命中后直接放行所有右键操作）"
            : (idx > 0 && idx - 1 < _configService.Current.TargetGroups.Count
                ? $"分组「{_configService.Current.TargetGroups[idx - 1].Name}」的匹配规则"
                : "匹配规则");

        var list = GetActiveRuleList();
        RulesList.ItemsSource = list?.Select(r => new RuleRow(r)).ToList();
    }

    private void OnGroupSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading) RefreshRulesList();
    }

    private void OnOptionChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _configService.Current.Engine.AutoIgnoreFullscreenGames = AutoFullscreenCheck.IsChecked == true;
        _configService.Current.Engine.ExplorerIconPassThrough = ExplorerIconCheck.IsChecked == true;
        _configService.Save();
    }

    private void OnAddGroup(object sender, RoutedEventArgs e)
    {
        string? name = FluentDialog.ShowInput(Window.GetWindow(this), "新建应用分组", "输入分组名称（如 播放器、IDE）", okText: "创建");
        if (!string.IsNullOrWhiteSpace(name))
        {
            _configService.Current.TargetGroups.Add(new TargetGroup { Name = name });
            _configService.Save();
            RefreshAll();
            GroupsList.SelectedIndex = GroupsList.Items.Count - 1;
        }
    }

    private void OnDeleteGroup(object sender, RoutedEventArgs e)
    {
        int idx = GroupsList.SelectedIndex;
        if (idx <= 0 || idx - 1 >= _configService.Current.TargetGroups.Count) return;
        var grp = _configService.Current.TargetGroups[idx - 1];
        if (FluentDialog.ShowConfirm(Window.GetWindow(this), "确认删除", $"确定删除分组「{grp.Name}」吗？", "删除", "取消", isDanger: true))
        {
            _configService.Current.TargetGroups.RemoveAt(idx - 1);
            _configService.Save();
            RefreshAll();
        }
    }

    private void OnAddRule(object sender, RoutedEventArgs e)
    {
        var list = GetActiveRuleList();
        string val = RuleValueBox.Text.Trim();
        if (list == null || string.IsNullOrEmpty(val)) return;

        var kind = MatchKinds[Math.Max(0, RuleKindCombo.SelectedIndex)].Kind;
        list.Add(new TargetRule { Kind = kind, Value = val });
        RuleValueBox.Text = string.Empty;
        _configService.Save();
        RefreshRulesList();
    }

    private void OnDeleteRuleRow(object sender, RoutedEventArgs e)
    {
        var list = GetActiveRuleList();
        if (list != null && sender is FrameworkElement fe && fe.Tag is RuleRow row)
        {
            list.Remove(row.Rule);
            _configService.Save();
            RefreshRulesList();
        }
    }

    private void OnPickWindow(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        DaemonIpcClient.SendCommand("CAPTURE_START");
        if (owner != null) owner.WindowState = WindowState.Minimized;
        try
        {
            var picker = new WindowPickerOverlay();
            bool? ok = picker.ShowDialog();
            if (owner != null)
            {
                owner.WindowState = WindowState.Normal;
                owner.Activate();
            }

            if (ok == true && picker.SelectedWindow != null)
            {
                var snap = picker.SelectedWindow;
                int choice = FluentDialog.ShowChoice(
                    owner,
                    "窗口拾取结果",
                    $"已拾取目标窗口：\n• 进程名：{snap.ProcessName}\n• 窗口类名：{snap.ClassName}\n• 窗口标题：{snap.Title}\n\n请选择要填入的匹配条件：",
                    ($"填入进程名", true, false),
                    ($"填入窗口类名", false, false),
                    ("取消", false, false));

                if (choice == 0)
                {
                    RuleKindCombo.SelectedIndex = 0;
                    RuleValueBox.Text = snap.ProcessName;
                }
                else if (choice == 1)
                {
                    RuleKindCombo.SelectedIndex = 1;
                    RuleValueBox.Text = snap.ClassName;
                }
            }
        }
        finally
        {
            DaemonIpcClient.SendCommand("CAPTURE_END");
        }
    }
}
