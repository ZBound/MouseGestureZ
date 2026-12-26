using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MouseGestureZ.Native;

namespace MouseGestureZ.UI.Dialogs;

/// <summary>
/// Dark/light theme-aware Fluent Design modal dialog replacing legacy Win32 MessageBox.
/// </summary>
public static class FluentDialog
{
    public static bool ShowConfirm(
        Window? owner,
        string title,
        string message,
        string confirmText = "确定",
        string cancelText = "取消",
        bool isDanger = false)
    {
        int choice = ShowChoice(owner, title, message,
            (confirmText, true, isDanger),
            (cancelText, false, false));
        return choice == 0;
    }

    public static void ShowAlert(Window? owner, string title, string message, string okText = "知道了")
    {
        ShowChoice(owner, title, message, (okText, true, false));
    }

    public static int ShowChoice(
        Window? owner,
        string title,
        string message,
        params (string Label, bool IsAccent, bool IsDanger)[] buttons)
    {
        int selected = -1;
        var win = CreateBaseWindow(owner, title, 410);

        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        root.Children.Add(new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13.5,
            LineHeight = 21,
            Foreground = (System.Windows.Media.Brush)win.FindResource("PrimaryTextBrush"),
            Margin = new Thickness(0, 0, 0, 20)
        });

        var btnRow = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right
        };

        for (int i = 0; i < buttons.Length; i++)
        {
            int idx = i;
            var spec = buttons[i];
            var btn = new System.Windows.Controls.Button
            {
                Content = spec.Label,
                MinWidth = 84,
                Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0),
                IsDefault = i == 0,
                IsCancel = i == buttons.Length - 1 && buttons.Length > 1
            };
            if (spec.IsDanger)
                btn.Style = (Style)win.FindResource("DangerButton");
            else if (spec.IsAccent)
                btn.Style = (Style)win.FindResource("AccentButton");

            btn.Click += (_, _) =>
            {
                selected = idx;
                win.DialogResult = true;
                win.Close();
            };
            btnRow.Children.Add(btn);
        }

        root.Children.Add(btnRow);
        win.Content = root;
        win.ShowDialog();
        return selected;
    }

    public static string? ShowInput(
        Window? owner,
        string title,
        string prompt,
        string defaultValue = "",
        string okText = "创建",
        string cancelText = "取消")
    {
        var win = CreateBaseWindow(owner, title, 380);
        string? result = null;

        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        root.Children.Add(new TextBlock
        {
            Text = prompt,
            Style = (Style)win.FindResource("CaptionText"),
            Margin = new Thickness(0, 0, 0, 8)
        });

        var box = new System.Windows.Controls.TextBox
        {
            Text = defaultValue,
            Margin = new Thickness(0, 0, 0, 18)
        };
        root.Children.Add(box);

        var btnRow = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right
        };

        var okBtn = new System.Windows.Controls.Button
        {
            Content = okText,
            Style = (Style)win.FindResource("AccentButton"),
            MinWidth = 84,
            IsDefault = true
        };
        okBtn.Click += (_, _) =>
        {
            result = box.Text.Trim();
            win.DialogResult = true;
            win.Close();
        };

        var cancelBtn = new System.Windows.Controls.Button
        {
            Content = cancelText,
            MinWidth = 84,
            Margin = new Thickness(8, 0, 0, 0),
            IsCancel = true
        };
        cancelBtn.Click += (_, _) =>
        {
            win.DialogResult = false;
            win.Close();
        };

        btnRow.Children.Add(okBtn);
        btnRow.Children.Add(cancelBtn);
        root.Children.Add(btnRow);
        win.Content = root;
        win.Loaded += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };

        return win.ShowDialog() == true ? result : null;
    }

    private static Window CreateBaseWindow(Window? owner, string title, double width)
    {
        var win = new Window
        {
            Title = title,
            Width = width,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            Owner = owner
        };
        ThemeManager.UseCrispText(win);
        win.SetResourceReference(Window.BackgroundProperty, "AppBgBrush");
        win.SetResourceReference(Window.FontFamilyProperty, "UiFont");
        try
        {
            win.Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/app.ico"));
        }
        catch { }

        win.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(win).Handle;
            if (hwnd != IntPtr.Zero)
                Win32Api.ApplyModernWindowChrome(hwnd, ThemeManager.IsDarkModeActive, useMica: false);
        };
        win.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                win.DialogResult = false;
                win.Close();
            }
        };
        return win;
    }
}
