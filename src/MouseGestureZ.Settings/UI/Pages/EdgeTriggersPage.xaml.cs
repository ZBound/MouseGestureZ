using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using MouseGestureZ.Models;
using MouseGestureZ.Native;
using MouseGestureZ.Services;
using MouseGestureZ.UI.Dialogs;

namespace MouseGestureZ.UI.Pages;

public partial class EdgeTriggersPage : System.Windows.Controls.UserControl
{
    private readonly ConfigService _configService;
    private bool _loading;

    public sealed class EdgeRow
    {
        public EdgeTriggerRule Rule { get; }
        private readonly ConfigService _cfg;
        public EdgeRow(EdgeTriggerRule rule, ConfigService cfg) { Rule = rule; _cfg = cfg; }
        public bool Enabled { get => Rule.Enabled; set { if (Rule.Enabled != value) { Rule.Enabled = value; _cfg.Save(); } } }
        public string Name => Rule.Name;
        public string ZoneAndEvent => $"{ZoneName} · {EventName}";
        public string ZoneName => DescribeZone(Rule.Zone);
        public string EventName => DescribeEvent(Rule.Event);
        public string ActionSummary => string.Join(" → ", Rule.Actions.Select(ActionExecutor.DescribeAction));
    }

    private static string DescribeZone(ScreenEdgeZone zone) => zone switch
    {
        ScreenEdgeZone.Left => "左边缘",
        ScreenEdgeZone.Right => "右边缘",
        ScreenEdgeZone.Top => "上边缘",
        ScreenEdgeZone.Bottom => "下边缘",
        ScreenEdgeZone.TopLeft => "左上角",
        ScreenEdgeZone.TopRight => "右上角",
        ScreenEdgeZone.BottomLeft => "左下角",
        ScreenEdgeZone.BottomRight => "右下角",
        _ => zone.ToString()
    };

    private static string DescribeEvent(EdgeEventKind kind) => kind switch
    {
        EdgeEventKind.WheelUp => "滚轮↑",
        EdgeEventKind.WheelDown => "滚轮↓",
        EdgeEventKind.MiddleClick => "中键",
        _ => kind.ToString()
    };

    public EdgeTriggersPage(ConfigService configService)
    {
        InitializeComponent();
        _configService = configService;
        RefreshAll();
    }

    public void RefreshAll()
    {
        _loading = true;
        EdgeMarginBox.Text = _configService.Current.Engine.EdgeMarginPx.ToString();
        CornerSizeBox.Text = _configService.Current.Engine.CornerSizePx.ToString();
        EdgeList.ItemsSource = _configService.Current.EdgeTriggers.Select(r => new EdgeRow(r, _configService)).ToList();
        _loading = false;
    }

    private void OnEdgeBoxKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OnEdgeParamsChanged(sender, e);
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private void OnEdgeParamsChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (int.TryParse(EdgeMarginBox.Text, out int m)) _configService.Current.Engine.EdgeMarginPx = Math.Clamp(m, 1, 20);
        if (int.TryParse(CornerSizeBox.Text, out int c)) _configService.Current.Engine.CornerSizePx = Math.Clamp(c, 4, 100);
        _configService.Save();
    }

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        var w = new Window
        {
            Title = "新建边缘触发",
            Width = 360,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this),
            FontFamily = ThemeManager.UiFontFamily,
            Background = (System.Windows.Media.Brush)FindResource("AppBgBrush")
        };
        ThemeManager.UseCrispText(w);
        w.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd != IntPtr.Zero)
                Win32Api.ApplyModernWindowChrome(hwnd, ThemeManager.IsDarkModeActive, useMica: false);
        };
        w.PreviewKeyDown += (_, ke) => { if (ke.Key == Key.Escape) { w.DialogResult = false; w.Close(); } };
        var panel = new StackPanel { Margin = new Thickness(18) };
        var zones = Enum.GetValues<ScreenEdgeZone>();
        var events = Enum.GetValues<EdgeEventKind>();
        var zoneCombo = new System.Windows.Controls.ComboBox { ItemsSource = zones.Select(DescribeZone).ToList(), SelectedIndex = 0, Margin = new Thickness(0, 6, 0, 12) };
        var evCombo = new System.Windows.Controls.ComboBox { ItemsSource = events.Select(DescribeEvent).ToList(), SelectedIndex = 0, Margin = new Thickness(0, 6, 0, 16) };
        var okBtn = new System.Windows.Controls.Button { Content = "下一步：配置动作", Style = (Style)FindResource("AccentButton"), HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        okBtn.Click += (_, _) => { w.DialogResult = true; w.Close(); };

        panel.Children.Add(new TextBlock { Text = "屏幕区域", Style = (Style)FindResource("CaptionText") });
        panel.Children.Add(zoneCombo);
        panel.Children.Add(new TextBlock { Text = "触发事件", Style = (Style)FindResource("CaptionText") });
        panel.Children.Add(evCombo);
        panel.Children.Add(okBtn);
        w.Content = panel;

        if (w.ShowDialog() != true) return;
        var zone = zones[Math.Max(0, zoneCombo.SelectedIndex)];
        var ev = events[Math.Max(0, evCombo.SelectedIndex)];

        var actDlg = new ActionChainDialog(new[] { new ActionStep { Type = ActionType.SystemVolumeUp } }) { Owner = Window.GetWindow(this) };
        if (actDlg.ShowDialog() != true) return;

        _configService.Current.EdgeTriggers.Add(new EdgeTriggerRule
        {
            Name = $"{DescribeZone(zone)}{DescribeEvent(ev)}：{string.Join(" → ", actDlg.ResultSteps.Select(ActionExecutor.DescribeAction))}",
            Enabled = true,
            Zone = zone,
            Event = ev,
            Actions = actDlg.ResultSteps
        });
        _configService.Save();
        RefreshAll();
    }

    private void OnEditRow(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is EdgeRow row)
        {
            var dlg = new ActionChainDialog(row.Rule.Actions) { Owner = Window.GetWindow(this) };
            if (dlg.ShowDialog() == true)
            {
                row.Rule.Actions = dlg.ResultSteps;
                _configService.Save();
                RefreshAll();
            }
        }
    }

    private void OnDeleteRow(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is EdgeRow row)
        {
            if (FluentDialog.ShowConfirm(Window.GetWindow(this), "确认删除", $"确定删除边缘触发「{row.Name}」吗？", "删除", "取消", isDanger: true))
            {
                _configService.Current.EdgeTriggers.RemoveAll(r => r.Id == row.Rule.Id);
                _configService.Save();
                RefreshAll();
            }
        }
    }
}
