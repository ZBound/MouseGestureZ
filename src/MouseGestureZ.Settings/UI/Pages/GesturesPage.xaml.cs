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

public partial class GesturesPage : System.Windows.Controls.UserControl
{
    private readonly ConfigService _configService;
    private readonly List<(string? Id, string Name)> _filterItems = new();
    private bool _loading;

    public sealed class GestureRow
    {
        public GestureRule Rule { get; }
        private readonly ConfigService _cfg;
        public GestureRow(GestureRule rule, ConfigService cfg, string groupName)
        {
            Rule = rule;
            _cfg = cfg;
            GroupName = groupName;
        }
        public bool Enabled
        {
            get => Rule.Enabled;
            set { if (Rule.Enabled != value) { Rule.Enabled = value; _cfg.Save(); } }
        }
        public string ArrowsDisplay => GestureRecognizer.FormatSequenceArrows(Rule.Pattern, Rule.TriggerKind);
        public string Name => Rule.Name;
        public string GroupName { get; }
        public string ActionSummary => string.Join(" → ", Rule.Actions.Select(ActionExecutor.DescribeAction));
    }

    public GesturesPage(ConfigService configService)
    {
        InitializeComponent();
        _configService = configService;
        RefreshAll();
    }

    public void RefreshAll()
    {
        _loading = true;
        string? prevFilter = GroupFilterCombo.SelectedIndex >= 0 && GroupFilterCombo.SelectedIndex < _filterItems.Count
            ? _filterItems[GroupFilterCombo.SelectedIndex].Id
            : "__ALL__";

        _filterItems.Clear();
        _filterItems.Add(("__ALL__", "全部规则"));
        _filterItems.Add((null, "默认（全局）"));
        foreach (var g in _configService.Current.TargetGroups)
            _filterItems.Add((g.Id, g.Name));

        GroupFilterCombo.ItemsSource = _filterItems.Select(x => x.Name).ToList();
        int idx = _filterItems.FindIndex(x => x.Id == prevFilter);
        GroupFilterCombo.SelectedIndex = Math.Max(0, idx);
        _loading = false;
        RefreshList();
    }

    private void RefreshList()
    {
        var cfg = _configService.Current;
        string? filterId = GroupFilterCombo.SelectedIndex >= 0 ? _filterItems[GroupFilterCombo.SelectedIndex].Id : "__ALL__";
        var groupMap = cfg.TargetGroups.ToDictionary(g => g.Id, g => g.Name, StringComparer.OrdinalIgnoreCase);

        var rows = new List<GestureRow>();
        foreach (var g in cfg.Gestures)
        {
            if (filterId != "__ALL__")
            {
                if (filterId == null && !string.IsNullOrEmpty(g.TargetGroupId)) continue;
                if (filterId != null && !string.Equals(g.TargetGroupId, filterId, StringComparison.OrdinalIgnoreCase)) continue;
            }
            string gName = string.IsNullOrEmpty(g.TargetGroupId)
                ? "默认"
                : (groupMap.TryGetValue(g.TargetGroupId, out var n) ? n : g.TargetGroupId);
            rows.Add(new GestureRow(g, _configService, gName));
        }
        GesturesList.ItemsSource = rows;
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading) RefreshList();
    }

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        var dlg = new GestureRuleDialog(_configService.Current) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() == true)
        {
            _configService.Current.Gestures.Add(dlg.ResultRule);
            _configService.Save();
            RefreshList();
        }
    }

    private void OnRowCardClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && sender is FrameworkElement fe && fe.DataContext is GestureRow row)
            EditRule(row);
    }

    private void OnEditRow(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is GestureRow row)
            EditRule(row);
    }

    private void EditRule(GestureRow row)
    {
        var dlg = new GestureRuleDialog(_configService.Current, row.Rule) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() == true)
        {
            int idx = _configService.Current.Gestures.FindIndex(g => g.Id == row.Rule.Id);
            if (idx >= 0) _configService.Current.Gestures[idx] = dlg.ResultRule;
            _configService.Save();
            RefreshList();
        }
    }

    private void OnDeleteRow(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is GestureRow row)
        {
            if (FluentDialog.ShowConfirm(Window.GetWindow(this), "确认删除", $"确定删除手势「{row.Name}」吗？", "删除", "取消", isDanger: true))
            {
                _configService.Current.Gestures.RemoveAll(g => g.Id == row.Rule.Id);
                _configService.Save();
                RefreshList();
            }
        }
    }
}
