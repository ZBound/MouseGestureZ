using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MouseGestureZ.Models;
using MouseGestureZ.Services;

namespace MouseGestureZ.UI.Dialogs;

public partial class GestureRuleDialog : Window
{
    private readonly AppConfig _config;
    private readonly GestureRecognizer _padRecognizer = new();
    private readonly List<System.Windows.Point> _padPoints = new(128);
    private bool _recording;
    private List<ActionStep> _actions;

    private static readonly (GestureTriggerKind Kind, string Label)[] TriggerItems =
    {
        (GestureTriggerKind.RightDragDirections, "右键方向手势 (如 →↑ / →↓)"),
        (GestureTriggerKind.RightPlusLeftClick, "组合手势：按住右键 + 点左键"),
        (GestureTriggerKind.RightPlusWheelUp, "组合手势：按住右键 + 滚轮向上"),
        (GestureTriggerKind.RightPlusWheelDown, "组合手势：按住右键 + 滚轮向下")
    };

    private readonly List<(string? Id, string Name)> _groupItems = new();

    public GestureRule ResultRule { get; }

    public GestureRuleDialog(AppConfig config, GestureRule? existing = null)
    {
        InitializeComponent();
        _config = config;

        ResultRule = existing != null
            ? new GestureRule
            {
                Id = existing.Id,
                Name = existing.Name,
                Enabled = existing.Enabled,
                TriggerKind = existing.TriggerKind,
                Pattern = existing.Pattern,
                TargetGroupId = existing.TargetGroupId,
                Actions = existing.Actions.Select(a => new ActionStep { Type = a.Type, Param1 = a.Param1, Param2 = a.Param2, Flag = a.Flag }).ToList()
            }
            : new GestureRule { Name = "新手势", Pattern = "R", Actions = new() { new ActionStep { Type = ActionType.SendKeys, Param1 = "" } } };

        _actions = ResultRule.Actions;

        TriggerKindCombo.ItemsSource = TriggerItems.Select(t => t.Label).ToList();
        TriggerKindCombo.SelectedIndex = Math.Max(0, Array.FindIndex(TriggerItems, t => t.Kind == ResultRule.TriggerKind));

        _groupItems.Add((null, "默认（所有非忽略程序）"));
        foreach (var g in config.TargetGroups) _groupItems.Add((g.Id, g.Name));
        TargetGroupCombo.ItemsSource = _groupItems.Select(g => g.Name).ToList();
        int gIdx = _groupItems.FindIndex(g => string.Equals(g.Id, ResultRule.TargetGroupId, StringComparison.OrdinalIgnoreCase));
        TargetGroupCombo.SelectedIndex = Math.Max(0, gIdx);

        NameBox.Text = ResultRule.Name;
        PatternBox.Text = ResultRule.Pattern;
        UpdateArrowPreview();
        UpdateActionSummary();

        Loaded += (_, _) =>
        {
            DaemonIpcClient.SendCommand("CAPTURE_START");
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            Native.Win32Api.ApplyModernWindowChrome(hwnd, ThemeManager.IsDarkModeActive, useMica: false);
        };
        Closed += (_, _) => DaemonIpcClient.SendCommand("CAPTURE_END");
    }

    private void OnTriggerKindChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TriggerKindCombo.SelectedIndex < 0) return;
        var kind = TriggerItems[TriggerKindCombo.SelectedIndex].Kind;
        bool isDir = kind == GestureTriggerKind.RightDragDirections;
        RecorderCard.Visibility = isDir ? Visibility.Visible : Visibility.Collapsed;
        PatternBox.IsReadOnly = !isDir;
        if (!isDir)
        {
            PatternBox.Text = kind switch
            {
                GestureTriggerKind.RightPlusLeftClick => "LB",
                GestureTriggerKind.RightPlusWheelUp => "WU",
                GestureTriggerKind.RightPlusWheelDown => "WD",
                _ => ""
            };
        }
        else if (PatternBox.Text is "LB" or "WU" or "WD")
        {
            PatternBox.Text = string.Empty; // left over from a combination trigger, not a stroke
        }
        UpdateArrowPreview();
    }

    private void OnPatternTextChanged(object sender, TextChangedEventArgs e) => UpdateArrowPreview();

    private void UpdateArrowPreview()
    {
        var kind = TriggerKindCombo.SelectedIndex >= 0 ? TriggerItems[TriggerKindCombo.SelectedIndex].Kind : GestureTriggerKind.RightDragDirections;
        string txt = GestureRecognizer.FormatSequenceArrows(PatternBox.Text.Trim().ToUpperInvariant(), kind);
        ArrowPreview.Text = string.IsNullOrEmpty(txt) ? "—" : txt;
    }

    private void UpdateActionSummary()
    {
        ActionSummaryText.Text = _actions.Count == 0
            ? "（未配置动作）"
            : string.Join(" → ", _actions.Select(ActionExecutor.DescribeAction));
    }

    private void OnQuickDir(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string d)
        {
            PatternBox.Text = (PatternBox.Text.Trim().ToUpperInvariant() + d);
            PadStrokePath.Data = null;
        }
    }

    private void OnBackspaceDir(object sender, RoutedEventArgs e)
    {
        string s = PatternBox.Text.Trim();
        if (s.Length > 0) PatternBox.Text = s[..^1];
    }

    private void OnClearDir(object sender, RoutedEventArgs e)
    {
        PatternBox.Text = string.Empty;
        _padPoints.Clear();
        PadStrokePath.Data = null;
        PadHint.Text = "已清空，请按住右键平滑划出手势";
    }

    private EngineSettings BuildPadSettings() => new()
    {
        EightDirections = _config.Engine.EightDirections,
        ThresholdPx = 42, // Tuned anti-jitter threshold for stable recording
        LongThresholdX = 280,
        LongThresholdY = 140,
        LongThreshold8Dir = 220,
        TimeoutMs = 0
    };

    private System.Windows.Point ClampToCanvas(System.Windows.Point pt) => new(
        Math.Clamp(pt.X, 4, Math.Max(4, RecorderCanvas.ActualWidth - 4)),
        Math.Clamp(pt.Y, 4, Math.Max(4, RecorderCanvas.ActualHeight - 4)));

    private void OnPadRightDown(object sender, MouseButtonEventArgs e)
    {
        _recording = true;
        RecorderCanvas.CaptureMouse();
        var pt = ClampToCanvas(e.GetPosition(RecorderCanvas));
        _padPoints.Clear();
        _padPoints.Add(pt);
        PadStrokePath.Data = null;
        _padRecognizer.Begin((int)Math.Round(pt.X), (int)Math.Round(pt.Y), Environment.TickCount64, BuildPadSettings());
        PadHint.Text = "正在录制，松开右键完成...";
        e.Handled = true;
    }

    private void OnPadMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_recording) return;
        var pt = ClampToCanvas(e.GetPosition(RecorderCanvas));

        if (_padPoints.Count > 0)
        {
            var last = _padPoints[^1];
            double dx = pt.X - last.X;
            double dy = pt.Y - last.Y;
            if (dx * dx + dy * dy < 16.0) return; // >= 4px step filters hand tremor
        }

        _padPoints.Add(pt);
        RebuildPadStroke();

        var res = _padRecognizer.Update((int)Math.Round(pt.X), (int)Math.Round(pt.Y), Environment.TickCount64, BuildPadSettings(), 6, false);
        if (res.DirectionAdded)
        {
            PatternBox.Text = res.Sequence;
            PadHint.Text = $"已识别：{GestureRecognizer.FormatSequenceArrows(res.Sequence)}";
        }
    }

    private void OnPadRightUp(object sender, MouseButtonEventArgs e)
    {
        if (!_recording) return;
        _recording = false;
        RecorderCanvas.ReleaseMouseCapture();
        if (!string.IsNullOrEmpty(_padRecognizer.Sequence))
        {
            PatternBox.Text = _padRecognizer.Sequence;
            PadHint.Text = $"录制完成：{GestureRecognizer.FormatSequenceArrows(_padRecognizer.Sequence)}（可重新划线覆盖）";
        }
        else
        {
            PadHint.Text = "移动距离过短（需 ≥ 42px），请重新按住右键划线";
        }
        e.Handled = true;
    }

    private void RebuildPadStroke()
    {
        if (_padPoints.Count < 2) return;
        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(_padPoints[0], false, false);
            if (_padPoints.Count == 2)
            {
                ctx.LineTo(_padPoints[1], true, true);
            }
            else
            {
                for (int i = 1; i < _padPoints.Count - 1; i++)
                {
                    var mid = new System.Windows.Point(
                        (_padPoints[i].X + _padPoints[i + 1].X) * 0.5,
                        (_padPoints[i].Y + _padPoints[i + 1].Y) * 0.5);
                    ctx.QuadraticBezierTo(_padPoints[i], mid, true, true);
                }
                ctx.LineTo(_padPoints[^1], true, true);
            }
        }
        geom.Freeze();
        PadStrokePath.Data = geom;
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
        string pat = PatternBox.Text.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(pat))
        {
            FluentDialog.ShowAlert(this, "提示", "请录制或输入手势轨迹代码。");
            return;
        }
        if (TriggerItems[Math.Max(0, TriggerKindCombo.SelectedIndex)].Kind == GestureTriggerKind.RightDragDirections
            && !GestureRecognizer.IsValidDirectionPattern(pat))
        {
            FluentDialog.ShowAlert(this, "手势代码无效", "只能使用方向代码：4 向为 L / R / U / D，8 向为 1–4 和 6–9。含有其他字符的手势永远不会触发。");
            return;
        }
        ResultRule.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? pat : NameBox.Text.Trim();
        ResultRule.TriggerKind = TriggerItems[Math.Max(0, TriggerKindCombo.SelectedIndex)].Kind;
        ResultRule.TargetGroupId = _groupItems[Math.Max(0, TargetGroupCombo.SelectedIndex)].Id;
        ResultRule.Pattern = pat;
        ResultRule.Actions = _actions;

        var conflict = RuleConflictChecker.FindGestureConflict(_config, ResultRule);
        if (conflict != null)
        {
            string arrows = GestureRecognizer.FormatSequenceArrows(pat, ResultRule.TriggerKind);
            bool proceed = FluentDialog.ShowConfirm(
                this,
                "手势冲突提示",
                $"当前分组内已存在相同的手势「{arrows}」：\n现有规则：{conflict.Name}\n\n同一分组内只有排在前面的启用规则会生效，是否仍要保存？",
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
