using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MouseGestureZ.Models;
using MouseGestureZ.Services;

namespace MouseGestureZ.UI.Dialogs;

public partial class ActionChainDialog : Window
{
    private readonly List<ActionStep> _steps;
    private bool _suppressUpdate;

    private static readonly (ActionType Type, string Label)[] ActionItems =
    {
        (ActionType.SendKeys, "发送快捷键 (SendKeys)"),
        (ActionType.ActivatePrevWindow, "激活前一个窗口（已修复 mpv 还原）"),
        (ActionType.MinimizeWindow, "最小化窗口"),
        (ActionType.MaximizeOrRestoreWindow, "最大化 / 还原窗口"),
        (ActionType.CloseWindow, "关闭窗口"),
        (ActionType.ToggleTopMost, "切换窗口置顶"),
        (ActionType.AdjustWindowOpacity, "调节窗口透明度"),
        (ActionType.CenterResetWindow, "居中复位窗口大小"),
        (ActionType.CopyWindowPath, "复制当前窗口进程路径"),
        (ActionType.ToggleAppMute, "静音 / 恢复当前应用 (WASAPI)"),
        (ActionType.SystemVolumeUp, "系统音量 +"),
        (ActionType.SystemVolumeDown, "系统音量 -"),
        (ActionType.SystemVolumeMute, "系统静音切换"),
        (ActionType.LaunchOrActivateApp, "启动或唤出指定程序"),
        (ActionType.LaunchGamingBox, "打开 / 唤出小米游戏盒子"),
        (ActionType.ProcessToggleSuspend, "暂停 / 恢复目标进程"),
        (ActionType.ProcessRestart, "重启目标进程"),
        (ActionType.RunCommand, "运行外部命令 / PowerShell / AHK 脚本"),
        (ActionType.ShowOsdToast, "显示 OSD 悬浮提示"),
        (ActionType.Delay, "延迟等待 (ms)")
    };

    public List<ActionStep> ResultSteps => _steps;

    public ActionChainDialog(IEnumerable<ActionStep> initialSteps)
    {
        InitializeComponent();
        _steps = initialSteps.Select(s => new ActionStep
        {
            Type = s.Type,
            Param1 = s.Param1,
            Param2 = s.Param2,
            Flag = s.Flag
        }).ToList();

        if (_steps.Count == 0)
            _steps.Add(new ActionStep { Type = ActionType.SendKeys, Param1 = "Ctrl+W" });

        ActionTypeCombo.ItemsSource = ActionItems.Select(a => a.Label).ToList();
        RefreshList(0);
        Loaded += (_, _) =>
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            Native.Win32Api.ApplyModernWindowChrome(hwnd, ThemeManager.IsDarkModeActive, useMica: false);
        };
    }

    private void RefreshList(int selectIndex)
    {
        _suppressUpdate = true;
        StepsList.Items.Clear();
        for (int i = 0; i < _steps.Count; i++)
            StepsList.Items.Add($"{i + 1}. {ActionExecutor.DescribeAction(_steps[i])}");
        if (_steps.Count > 0)
            StepsList.SelectedIndex = Math.Clamp(selectIndex, 0, _steps.Count - 1);
        _suppressUpdate = false;
        LoadSelectedStep();
    }

    private void OnStepSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!_suppressUpdate) LoadSelectedStep();
    }

    private void LoadSelectedStep()
    {
        int idx = StepsList.SelectedIndex;
        if (idx < 0 || idx >= _steps.Count)
        {
            EditorPanel.IsEnabled = false;
            return;
        }

        EditorPanel.IsEnabled = true;
        var step = _steps[idx];
        _suppressUpdate = true;
        int typeIdx = Array.FindIndex(ActionItems, a => a.Type == step.Type);
        ActionTypeCombo.SelectedIndex = Math.Max(0, typeIdx);
        Param1Box.Text = step.Param1;
        Param2Box.Text = step.Param2;
        FlagCheck.IsChecked = step.Flag;
        UpdateFieldHints(step.Type);
        _suppressUpdate = false;
    }

    private void UpdateFieldHints(ActionType type)
    {
        Param1Label.Visibility = Param1Box.Visibility = Visibility.Visible;
        Param2Label.Visibility = Param2Box.Visibility = Visibility.Collapsed;
        FlagCheck.Visibility = Visibility.Collapsed;

        switch (type)
        {
            case ActionType.SendKeys:
                Param1Label.Text = "快捷键组合";
                HintText.Text = "示例：Ctrl+W、Alt+Left、Ctrl+Shift+T、Ctrl+Alt+A、F5、Ctrl+Home";
                break;
            case ActionType.AdjustWindowOpacity:
                Param1Label.Text = "透明度变化或数值";
                HintText.Text = "示例：-10、+10、80、reset（留空则在 80% / 100% 之间切换）";
                break;
            case ActionType.CenterResetWindow:
                Param1Label.Text = "目标窗口尺寸（留空默认屏幕 75% 并居中）";
                HintText.Text = "示例：80%、1280x720，或留空自动恢复居中";
                break;
            case ActionType.LaunchOrActivateApp:
                Param1Label.Text = "程序路径或可执行文件名";
                Param2Label.Text = "启动参数（可选）";
                Param2Label.Visibility = Param2Box.Visibility = Visibility.Visible;
                HintText.Text = "若该程序已有可见窗口则直接激活到前台，否则启动程序。";
                break;
            case ActionType.RunCommand:
                Param1Label.Text = "命令 / 可执行程序（如 powershell.exe、cmd.exe 或脚本路径）";
                Param2Label.Text = "命令行参数（支持 {exe} {title} {hwnd} {processPath} {clipboard}）";
                Param2Label.Visibility = Param2Box.Visibility = Visibility.Visible;
                FlagCheck.Visibility = Visibility.Visible;
                HintText.Text = "示例：命令填 powershell.exe，参数填 -NoProfile -Command \"...\"\n变量内容只作为参数传入，不会被当成命令执行；PowerShell 代码里请写成 '{title}'，cmd 和批处理会去掉 & | % 等符号。";
                break;
            case ActionType.ShowOsdToast:
                Param1Label.Text = "提示文字";
                HintText.Text = "支持变量：{exe}、{title}、{hwnd}、{processPath}、{clipboard}";
                break;
            case ActionType.Delay:
                Param1Label.Text = "延迟毫秒数 (ms)";
                HintText.Text = "示例：100、300";
                break;
            default:
                Param1Label.Visibility = Param1Box.Visibility = Visibility.Collapsed;
                HintText.Text = "该内置动作无需额外参数。";
                break;
        }
    }

    private void OnActionTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUpdate) return;
        int idx = StepsList.SelectedIndex;
        int tIdx = ActionTypeCombo.SelectedIndex;
        if (idx < 0 || tIdx < 0) return;

        _steps[idx].Type = ActionItems[tIdx].Type;
        UpdateFieldHints(_steps[idx].Type);
        StepsList.Items[idx] = $"{idx + 1}. {ActionExecutor.DescribeAction(_steps[idx])}";
    }

    private void OnParamChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressUpdate) return;
        int idx = StepsList.SelectedIndex;
        if (idx < 0 || idx >= _steps.Count) return;

        _steps[idx].Param1 = Param1Box.Text;
        _steps[idx].Param2 = Param2Box.Text;
        _steps[idx].Flag = FlagCheck.IsChecked == true;
        StepsList.Items[idx] = $"{idx + 1}. {ActionExecutor.DescribeAction(_steps[idx])}";
    }

    private void OnAddStep(object sender, RoutedEventArgs e)
    {
        _steps.Add(new ActionStep { Type = ActionType.SendKeys, Param1 = "" });
        RefreshList(_steps.Count - 1);
    }

    private void OnRemoveStep(object sender, RoutedEventArgs e)
    {
        int idx = StepsList.SelectedIndex;
        if (idx < 0 || _steps.Count <= 1) return;
        _steps.RemoveAt(idx);
        RefreshList(Math.Max(0, idx - 1));
    }

    private void OnMoveUp(object sender, RoutedEventArgs e)
    {
        int idx = StepsList.SelectedIndex;
        if (idx <= 0) return;
        (_steps[idx - 1], _steps[idx]) = (_steps[idx], _steps[idx - 1]);
        RefreshList(idx - 1);
    }

    private void OnMoveDown(object sender, RoutedEventArgs e)
    {
        int idx = StepsList.SelectedIndex;
        if (idx < 0 || idx >= _steps.Count - 1) return;
        (_steps[idx + 1], _steps[idx]) = (_steps[idx], _steps[idx + 1]);
        RefreshList(idx + 1);
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
