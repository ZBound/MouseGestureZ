using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MouseGestureZ.Models;
using MouseGestureZ.Services;
using MouseGestureZ.UI.Dialogs;

namespace MouseGestureZ.UI.Pages;

public partial class AppearancePage : System.Windows.Controls.UserControl
{
    private readonly ConfigService _configService;
    private readonly DispatcherTimer _saveTimer;
    private bool _loading;

    public AppearancePage(ConfigService configService)
    {
        _loading = true; // sliders raise ValueChanged while the XAML is still being read
        InitializeComponent();
        _configService = configService;

        ThemeCombo.ItemsSource = new[] { "跟随系统", "浅色模式", "深色模式" };
        HudPosCombo.ItemsSource = new[] { "跟随光标", "屏幕中央" };
        TimeoutActionCombo.ItemsSource = new[] { "自动转原生右键拖拽", "静默取消手势" };
        RockerModeCombo.ItemsSource = new[] { "松开左键触发（原版手感）", "按下左键即刻触发" };

        // Dragging a slider changes the value dozens of times a second: preview at once, write the file when it settles
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _saveTimer.Tick += (_, _) => FlushPendingSave();
        Unloaded += (_, _) => FlushPendingSave();

        RefreshAll();
    }

    public void RefreshAll()
    {
        FlushPendingSave();
        _loading = true;
        var v = _configService.Current.Visual;
        var e = _configService.Current.Engine;

        ThemeCombo.SelectedIndex = v.Theme switch { AppThemeMode.Light => 1, AppThemeMode.Dark => 2, _ => 0 };
        ShowTrailCheck.IsChecked = v.ShowTrail;
        TrailColorBox.Text = v.TrailColor;
        TrailWidthSlider.Value = v.TrailWidth;
        TrailAlphaSlider.Value = Math.Round(v.TrailOpacity * 100.0 / 255.0);
        TrailStartSlider.Value = v.TrailStartMovePx;

        ShowHudCheck.IsChecked = v.ShowHud;
        HudPosCombo.SelectedIndex = v.HudPosition == HudPositionMode.ScreenCenter ? 1 : 0;
        HudMarginBox.Text = v.HudCursorMargin.ToString();
        HudBgBox.Text = v.HudBackgroundColor;
        HudAlphaBox.Text = v.HudBackgroundOpacity.ToString();
        HudFgBox.Text = v.HudForegroundColor;
        HudUnmatchedBox.Text = v.HudUnmatchedColor;
        HudRadiusBox.Text = v.HudCornerRadius.ToString("0.#");
        HudFontSizeBox.Text = v.HudFontSize.ToString("0.#");
        HudFontBox.Text = v.HudFontFamily;
        ShowOsdCheck.IsChecked = v.ShowOsdToast;

        ThresholdBox.Text = e.ThresholdPx.ToString();
        IntervalBox.Text = e.IntervalMs.ToString();
        TimeoutThresholdBox.Text = e.TimeoutThresholdPx.ToString();
        TimeoutMsBox.Text = e.TimeoutMs.ToString();
        LongXBox.Text = e.LongThresholdX.ToString();
        LongYBox.Text = e.LongThresholdY.ToString();
        TimeoutActionCombo.SelectedIndex = e.TimeoutAction == TimeoutBehavior.CancelSilently ? 1 : 0;
        RockerModeCombo.SelectedIndex = e.RockerLeftTrigger == RockerTriggerMode.OnLeftDown ? 1 : 0;

        EightDirCheck.IsChecked = e.EightDirections;
        DpiScaleCheck.IsChecked = e.UseDpiScaling;
        PreventCtxtCheck.IsChecked = e.PreventContextMenuOnUnmatched;
        ActiveAsTargetCheck.IsChecked = e.ActiveAsTarget;
        ActivateOnDownCheck.IsChecked = e.ActivateOnRightDown;

        FieldInput.ClearError(TrailColorBox, HudMarginBox, HudBgBox, HudAlphaBox, HudFgBox, HudUnmatchedBox, HudRadiusBox,
            HudFontSizeBox, HudFontBox, ThresholdBox, IntervalBox, TimeoutThresholdBox, TimeoutMsBox, LongXBox, LongYBox);
        VisualErrorText.Text = EngineErrorText.Text = string.Empty;

        UpdateVisualState();
        _loading = false;
    }

    /// <summary>Preview, slider read-outs, selected swatch and preset, all derived from the current settings.</summary>
    private void UpdateVisualState()
    {
        var v = _configService.Current.Visual;
        TrailWidthValue.Text = $"{v.TrailWidth:0.#} px";
        TrailAlphaValue.Text = $"{Math.Round(v.TrailOpacity * 100.0 / 255.0)}%";
        TrailStartValue.Text = $"{v.TrailStartMovePx} px";

        foreach (var swatch in TrailSwatches.Children.OfType<System.Windows.Controls.RadioButton>())
            swatch.IsChecked = string.Equals(swatch.Tag as string, v.TrailColor, StringComparison.OrdinalIgnoreCase);

        var preset = v.MatchingPreset();
        FluentPresetBtn.IsChecked = preset == VisualPreset.FluentModern;
        ClassicPresetBtn.IsChecked = preset == VisualPreset.ClassicMgl;
        CustomPresetBtn.IsChecked = preset == null;

        UpdateLivePreview();
    }

    private void UpdateLivePreview()
    {
        var v = _configService.Current.Visual;
        PreviewTrailPath.Visibility = v.ShowTrail ? Visibility.Visible : Visibility.Collapsed;
        var tc = ParseColor(v.TrailColor, Colors.DodgerBlue);
        tc.A = v.TrailOpacity;
        PreviewTrailPath.Stroke = new SolidColorBrush(tc);
        PreviewTrailPath.StrokeThickness = Math.Clamp(v.TrailWidth, 1, 14);

        PreviewHudBorder.Visibility = v.ShowHud ? Visibility.Visible : Visibility.Collapsed;
        var bg = ParseColor(v.HudBackgroundColor, System.Windows.Media.Color.FromRgb(30, 30, 30));
        bg.A = v.HudBackgroundOpacity;
        PreviewHudBorder.Background = new SolidColorBrush(bg);

        var bd = ParseColor(v.HudBorderColor, Colors.Transparent);
        PreviewHudBorder.BorderBrush = new SolidColorBrush(bd);
        PreviewHudBorder.BorderThickness = bd.A > 0 ? new Thickness(1) : new Thickness(0);
        PreviewHudBorder.CornerRadius = new CornerRadius(Math.Max(0, v.HudCornerRadius));

        var fg = new SolidColorBrush(ParseColor(v.HudForegroundColor, Colors.White));
        var font = ThemeManager.ResolveSafeFontFamily(string.IsNullOrWhiteSpace(v.HudFontFamily) ? "Microsoft YaHei UI" : v.HudFontFamily);
        double fs = Math.Clamp(v.HudFontSize, 9, 24);
        PreviewHudArrows.Foreground = PreviewHudSep.Foreground = PreviewHudAction.Foreground = fg;
        PreviewHudArrows.FontFamily = PreviewHudSep.FontFamily = PreviewHudAction.FontFamily = font;
        PreviewHudArrows.FontSize = PreviewHudSep.FontSize = PreviewHudAction.FontSize = fs;
        PreviewHudBorder.Padding = ThemeManager.CenteredPadding(12, 6, font, fs);
    }

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>Writes a slider change that is still waiting for the drag to settle.</summary>
    public void FlushPendingSave()
    {
        if (!_saveTimer.IsEnabled) return;
        _saveTimer.Stop();
        _configService.Save();
    }

    private void OnTrailSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        var v = _configService.Current.Visual;
        // Only the slider that moved: writing all three back would round values the user never touched
        if (sender == TrailWidthSlider) v.TrailWidth = Math.Round(e.NewValue, 1);
        else if (sender == TrailAlphaSlider) v.TrailOpacity = (byte)Math.Round(e.NewValue * 255.0 / 100.0);
        else if (sender == TrailStartSlider) v.TrailStartMovePx = (int)Math.Round(e.NewValue);
        UpdateVisualState();
        ScheduleSave();
    }

    private void OnPickTrailSwatch(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string hex)
        {
            TrailColorBox.Text = hex;
            OnVisualChanged(sender, e);
        }
    }

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var mode = ThemeCombo.SelectedIndex switch { 1 => AppThemeMode.Light, 2 => AppThemeMode.Dark, _ => AppThemeMode.System };
        _configService.Current.Visual.Theme = mode;
        ThemeManager.ApplyTheme(mode);
        _configService.Save();
    }

    private void OnApplyFluentPreset(object sender, RoutedEventArgs e) => ApplyPreset(VisualPreset.FluentModern);

    private void OnApplyClassicPreset(object sender, RoutedEventArgs e) => ApplyPreset(VisualPreset.ClassicMgl);

    private void ApplyPreset(VisualPreset preset)
    {
        var v = _configService.Current.Visual;
        bool proceed = v.MatchingPreset() != null || FluentDialog.ShowConfirm(
            Window.GetWindow(this), "应用外观预设",
            "当前是自定义外观。应用预设会覆盖你调整过的轨迹和提示框样式，确定继续吗？", "应用预设", "取消");
        if (proceed)
        {
            v.ApplyPreset(preset);
            _configService.Save();
        }
        RefreshAll(); // also puts the selection back if the user cancelled
    }

    private void OnVisualBoxKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OnVisualChanged(sender, e);
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private void OnEngineBoxKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OnEngineChanged(sender, e);
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private void OnVisualChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var v = _configService.Current.Visual;
        var errors = new List<string>();

        v.ShowTrail = ShowTrailCheck.IsChecked == true;
        if (FieldInput.TryColor(TrailColorBox, out string trail)) v.TrailColor = trail;
        else errors.Add("轨迹颜色应为 #RRGGBB");

        v.ShowHud = ShowHudCheck.IsChecked == true;
        v.HudPosition = HudPosCombo.SelectedIndex == 1 ? HudPositionMode.ScreenCenter : HudPositionMode.FollowCursor;
        if (FieldInput.TryInt(HudMarginBox, 0, 100, out int hm)) v.HudCursorMargin = hm;
        else errors.Add("光标偏移应为 0–100 的整数");
        if (FieldInput.TryColor(HudBgBox, out string bg)) v.HudBackgroundColor = bg;
        else errors.Add("背景色应为 #RRGGBB");
        if (FieldInput.TryInt(HudAlphaBox, 0, 255, out int ha)) v.HudBackgroundOpacity = (byte)ha;
        else errors.Add("透明度应为 0–255 的整数");
        if (FieldInput.TryColor(HudFgBox, out string fg)) v.HudForegroundColor = fg;
        else errors.Add("命中字色应为 #RRGGBB");
        if (FieldInput.TryColor(HudUnmatchedBox, out string un)) v.HudUnmatchedColor = un;
        else errors.Add("未命中色应为 #RRGGBB");
        if (FieldInput.TryDouble(HudRadiusBox, 0, 24, out double hr)) v.HudCornerRadius = hr;
        else errors.Add("圆角应为 0–24");
        if (FieldInput.TryDouble(HudFontSizeBox, 9, 32, out double hf)) v.HudFontSize = hf;
        else errors.Add("字号应为 9–32");
        if (!string.IsNullOrWhiteSpace(HudFontBox.Text)) v.HudFontFamily = HudFontBox.Text.Trim();
        v.ShowOsdToast = ShowOsdCheck.IsChecked == true;

        ShowErrors(VisualErrorText, errors);
        _saveTimer.Stop(); // covered by the save below
        _configService.Save();
        UpdateVisualState();
    }

    private void OnEngineChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var eng = _configService.Current.Engine;
        var errors = new List<string>();

        if (FieldInput.TryInt(ThresholdBox, 10, 400, out int th)) eng.ThresholdPx = th;
        else errors.Add("判定阈值应为 10–400 的整数");
        if (FieldInput.TryInt(IntervalBox, 5, 100, out int iv)) eng.IntervalMs = iv;
        else errors.Add("采样间隔应为 5–100 的整数");
        if (FieldInput.TryInt(TimeoutThresholdBox, 0, 100, out int tt)) eng.TimeoutThresholdPx = tt;
        else errors.Add("停顿死区应为 0–100 的整数");
        if (FieldInput.TryInt(TimeoutMsBox, 0, 10000, out int tm)) eng.TimeoutMs = tm;
        else errors.Add("停顿超时应为 0–10000 的整数");
        if (FieldInput.TryInt(LongXBox, 100, 3000, out int lx)) eng.LongThresholdX = lx;
        else errors.Add("水平长距应为 100–3000 的整数");
        if (FieldInput.TryInt(LongYBox, 100, 3000, out int ly)) eng.LongThresholdY = ly;
        else errors.Add("垂直长距应为 100–3000 的整数");

        eng.TimeoutAction = TimeoutActionCombo.SelectedIndex == 1 ? TimeoutBehavior.CancelSilently : TimeoutBehavior.NativeRightDrag;
        eng.RockerLeftTrigger = RockerModeCombo.SelectedIndex == 1 ? RockerTriggerMode.OnLeftDown : RockerTriggerMode.OnLeftUp;

        eng.EightDirections = EightDirCheck.IsChecked == true;
        eng.UseDpiScaling = DpiScaleCheck.IsChecked == true;
        eng.PreventContextMenuOnUnmatched = PreventCtxtCheck.IsChecked == true;
        eng.ActiveAsTarget = ActiveAsTargetCheck.IsChecked == true;
        eng.ActivateOnRightDown = ActivateOnDownCheck.IsChecked == true;

        ShowErrors(EngineErrorText, errors);
        _configService.Save();
    }

    private static void ShowErrors(TextBlock target, List<string> errors) =>
        target.Text = errors.Count == 0 ? string.Empty : $"未保存：{string.Join("；", errors)}。原来的设置仍然有效。";

    private void OnResetClassicFeel(object sender, RoutedEventArgs e)
    {
        _configService.Current.Engine.ApplyClassicMglFeel();
        _configService.Save();
        RefreshAll();
    }

    private static System.Windows.Media.Color ParseColor(string hex, System.Windows.Media.Color fallback)
    {
        try
        {
            if (System.Windows.Media.ColorConverter.ConvertFromString(hex) is System.Windows.Media.Color c)
                return c;
        }
        catch { }
        return fallback;
    }
}
