using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using MouseGestureZ.Native;
using MouseGestureZ.Services;

namespace MouseGestureZ.Overlays;

/// <summary>
/// Interactive crosshair window picker: hover over any window to see live highlight + info,
/// left-click to capture its ProcessName / WindowClass / Title, right-click or Esc to cancel.
/// </summary>
public sealed class WindowPickerOverlay : Window
{
    private readonly System.Windows.Shapes.Rectangle _highlightRect;
    private readonly Border _infoPill;
    private readonly TextBlock _infoText;
    private readonly DispatcherTimer _pollTimer;
    private WindowSnapshot? _hovered;

    public WindowSnapshot? SelectedWindow { get; private set; }

    public WindowPickerOverlay()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(1, 0, 0, 0)); // Captures clicks transparently
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Cursor = System.Windows.Input.Cursors.Cross;

        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        _highlightRect = new System.Windows.Shapes.Rectangle
        {
            Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0, 120, 212)),
            StrokeThickness = 3,
            Fill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(28, 0, 120, 212)),
            RadiusX = 6,
            RadiusY = 6,
            Visibility = Visibility.Collapsed
        };

        _infoText = new TextBlock
        {
            Foreground = System.Windows.Media.Brushes.White,
            FontFamily = MouseGestureZ.UI.ThemeManager.UiFontFamily,
            FontSize = 12,
            Text = "移动光标到目标窗口上，左键单击拾取（Esc / 右键取消）"
        };

        _infoPill = new Border
        {
            Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(225, 24, 24, 24)),
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(120, 0, 120, 212)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
            Child = _infoText
        };

        var canvas = new Canvas();
        canvas.Children.Add(_highlightRect);
        canvas.Children.Add(_infoPill);
        Content = canvas;

        Canvas.SetLeft(_infoPill, 24);
        Canvas.SetTop(_infoPill, 24);

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        _pollTimer.Tick += OnPoll;

        Loaded += (_, _) => _pollTimer.Start();
        Closed += (_, _) => _pollTimer.Stop();

        MouseLeftButtonDown += (_, _) =>
        {
            SelectedWindow = _hovered;
            DialogResult = SelectedWindow != null;
            Close();
        };
        MouseRightButtonDown += (_, _) =>
        {
            SelectedWindow = null;
            DialogResult = false;
            Close();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                SelectedWindow = null;
                DialogResult = false;
                Close();
            }
        };
    }

    private void OnPoll(object? sender, EventArgs e)
    {
        if (!Win32Api.GetCursorPos(out var pt)) return;

        // Temporarily click-through via visibility is flickering; instead find first visible top-level window under cursor excluding our own PID
        uint ownPid = (uint)Environment.ProcessId;
        IntPtr found = IntPtr.Zero;
        Win32Api.EnumWindows((hwnd, _) =>
        {
            if (!Win32Api.IsWindowVisible(hwnd) || Win32Api.IsIconic(hwnd)) return true;
            Win32Api.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == ownPid) return true;
            if (Win32Api.DwmGetWindowAttribute(hwnd, Win32Api.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;
            if (Win32Api.GetWindowRect(hwnd, out var rc)
                && pt.X >= rc.Left && pt.X <= rc.Right && pt.Y >= rc.Top && pt.Y <= rc.Bottom
                && rc.Width > 10 && rc.Height > 10)
            {
                found = hwnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);

        if (found == IntPtr.Zero) return;

        Win32Api.GetWindowThreadProcessId(found, out uint tPid);
        string path = Win32Api.GetProcessImagePath(tPid);
        string exe = string.IsNullOrEmpty(path) ? string.Empty : System.IO.Path.GetFileName(path);
        string cls = Win32Api.GetWindowClassName(found);
        string title = Win32Api.GetWindowTitle(found);
        _hovered = new WindowSnapshot(found, found, tPid, exe, path, cls, cls, title);

        var source = PresentationSource.FromVisual(this);
        double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        if (Win32Api.GetWindowRect(found, out var rect))
        {
            Canvas.SetLeft(_highlightRect, (rect.Left / dpiX) - Left);
            Canvas.SetTop(_highlightRect, (rect.Top / dpiY) - Top);
            _highlightRect.Width = Math.Max(0, rect.Width / dpiX);
            _highlightRect.Height = Math.Max(0, rect.Height / dpiY);
            _highlightRect.Visibility = Visibility.Visible;
        }

        _infoText.Text = $"进程: {exe}\n类名: {cls}\n标题: {(title.Length > 48 ? title[..48] + "..." : title)}\n[左键确认拾取 / 右键或 Esc 取消]";
        double pillX = (pt.X / dpiX) - Left + 20;
        double pillY = (pt.Y / dpiY) - Top + 20;
        if (pillX + 360 > Width) pillX = (pt.X / dpiX) - Left - 360;
        if (pillY + 100 > Height) pillY = (pt.Y / dpiY) - Top - 100;
        Canvas.SetLeft(_infoPill, Math.Max(8, pillX));
        Canvas.SetTop(_infoPill, Math.Max(8, pillY));
    }
}
