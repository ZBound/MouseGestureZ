using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MouseGestureZ.Models;
using MouseGestureZ.Services;

namespace MouseGestureZ.UI.Pages;

public partial class AppearancePage : System.Windows.Controls.UserControl
{
    private readonly ConfigService _configService;
    private bool _loading;

    public AppearancePage(ConfigService configService)
    {
        InitializeComponent();
        _configService = configService;

        ThemeCombo.ItemsSource = new[] { "跟随系统", "浅色模式", "深色模式" };
        HudPosCombo.ItemsSource = new[] { "跟随光标", "屏幕中央" };
        TimeoutActionCombo.ItemsSource = new[] { "自动转原生右键拖拽", "静默取消手势" };
        RockerModeCombo.ItemsSource = new[] { "松开左键触发（原版确认手感）", "按下左键即刻触发（极速）" };

        RefreshAll();
    }

    public void RefreshAll()
    {
        _loading = true;
        var v = _configService.Current.Visual;
        var e = _configService.Current.Engine;

        ThemeCombo.SelectedIndex = v.Theme switch { AppThemeMode.Light => 1, AppThemeMode.Dark => 2, _ => 0 };
        ShowTrailCheck.IsChecked = v.ShowTrail;
        TrailColorBox.Text = v.TrailColor;
        TrailWidthBox.Text = v.TrailWidth.ToString("0.#");
        TrailAlphaBox.Text = v.TrailOpacity.ToString();
        TrailStartBox.Text = v.TrailStartMovePx.ToString();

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

        UpdateLivePreview();
        _loading = false;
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

    private void OnApplyFluentPreset(object sender, RoutedEventArgs e)
    {
        _configService.Current.Visual.ApplyPreset(VisualPreset.FluentModern);
        _configService.Save();
        RefreshAll();
    }

    private void OnApplyClassicPreset(object sender, RoutedEventArgs e)
    {
        _configService.Current.Visual.ApplyPreset(VisualPreset.ClassicMgl);
        _configService.Save();
        RefreshAll();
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
        v.ShowTrail = ShowTrailCheck.IsChecked == true;
        if (!string.IsNullOrWhiteSpace(TrailColorBox.Text)) v.TrailColor = TrailColorBox.Text.Trim();
        if (double.TryParse(TrailWidthBox.Text, out double tw)) v.TrailWidth = Math.Clamp(tw, 1, 20);
        if (byte.TryParse(TrailAlphaBox.Text, out byte ta)) v.TrailOpacity = ta;
        if (int.TryParse(TrailStartBox.Text, out int ts)) v.TrailStartMovePx = Math.Clamp(ts, 0, 100);

        v.ShowHud = ShowHudCheck.IsChecked == true;
        v.HudPosition = HudPosCombo.SelectedIndex == 1 ? HudPositionMode.ScreenCenter : HudPositionMode.FollowCursor;
        if (int.TryParse(HudMarginBox.Text, out int hm)) v.HudCursorMargin = Math.Clamp(hm, 0, 100);
        if (!string.IsNullOrWhiteSpace(HudBgBox.Text)) v.HudBackgroundColor = HudBgBox.Text.Trim();
        if (byte.TryParse(HudAlphaBox.Text, out byte ha)) v.HudBackgroundOpacity = ha;
        if (!string.IsNullOrWhiteSpace(HudFgBox.Text)) v.HudForegroundColor = HudFgBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(HudUnmatchedBox.Text)) v.HudUnmatchedColor = HudUnmatchedBox.Text.Trim();
        if (double.TryParse(HudRadiusBox.Text, out double hr)) v.HudCornerRadius = Math.Clamp(hr, 0, 24);
        if (double.TryParse(HudFontSizeBox.Text, out double hf)) v.HudFontSize = Math.Clamp(hf, 9, 32);
        if (!string.IsNullOrWhiteSpace(HudFontBox.Text)) v.HudFontFamily = HudFontBox.Text.Trim();
        v.ShowOsdToast = ShowOsdCheck.IsChecked == true;

        _configService.Save();
        UpdateLivePreview();
    }

    private void OnEngineChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var eng = _configService.Current.Engine;
        if (int.TryParse(ThresholdBox.Text, out int th)) eng.ThresholdPx = Math.Clamp(th, 10, 400);
        if (int.TryParse(IntervalBox.Text, out int iv)) eng.IntervalMs = Math.Clamp(iv, 5, 100);
        if (int.TryParse(TimeoutThresholdBox.Text, out int tt)) eng.TimeoutThresholdPx = Math.Clamp(tt, 0, 100);
        if (int.TryParse(TimeoutMsBox.Text, out int tm)) eng.TimeoutMs = Math.Clamp(tm, 0, 10000);
        if (int.TryParse(LongXBox.Text, out int lx)) eng.LongThresholdX = Math.Clamp(lx, 100, 3000);
        if (int.TryParse(LongYBox.Text, out int ly)) eng.LongThresholdY = Math.Clamp(ly, 100, 3000);
        eng.TimeoutAction = TimeoutActionCombo.SelectedIndex == 1 ? TimeoutBehavior.CancelSilently : TimeoutBehavior.NativeRightDrag;
        eng.RockerLeftTrigger = RockerModeCombo.SelectedIndex == 1 ? RockerTriggerMode.OnLeftDown : RockerTriggerMode.OnLeftUp;

        eng.EightDirections = EightDirCheck.IsChecked == true;
        eng.UseDpiScaling = DpiScaleCheck.IsChecked == true;
        eng.PreventContextMenuOnUnmatched = PreventCtxtCheck.IsChecked == true;
        eng.ActiveAsTarget = ActiveAsTargetCheck.IsChecked == true;
        eng.ActivateOnRightDown = ActivateOnDownCheck.IsChecked == true;

        _configService.Save();
    }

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
