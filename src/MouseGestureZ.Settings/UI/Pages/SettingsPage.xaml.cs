using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using MouseGestureZ.Models;
using MouseGestureZ.Services;
using MouseGestureZ.UI.Dialogs;

namespace MouseGestureZ.UI.Pages;

public partial class SettingsPage : System.Windows.Controls.UserControl
{
    private readonly ConfigService _configService;
    private readonly StartupService _startupService;
    private readonly Action _onConfigReloaded;
    private bool _loading;

    public SettingsPage(ConfigService configService, StartupService startupService, Action onConfigReloaded)
    {
        InitializeComponent();
        _configService = configService;
        _startupService = startupService;
        _onConfigReloaded = onConfigReloaded;
        RefreshAll();
    }

    public void RefreshAll()
    {
        _loading = true;
        bool isAdmin = StartupService.IsRunningAsAdministrator();
        PrivilegeStatusText.Text = isAdmin ? "当前权限：管理员（已完整解锁所有提权窗口）" : "当前权限：标准用户（管理员窗口下将被 UIPI 拦截）";
        RestartAdminBtn.Visibility = isAdmin ? Visibility.Collapsed : Visibility.Visible;

        AutoStartCheck.IsChecked = _startupService.IsAutoStartEnabled();
        AdminAutoStartCheck.IsChecked = _configService.Current.Startup.RunAsAdminOnStartup;

        ConfigPathText.Text = $"配置文件路径：{_configService.ConfigPath}";
        EnvInfoText.Text = $"MouseGestureZ v2.0 (.NET 8 WPF 轻量框架依赖版)\nOS: {Environment.OSVersion}\nRuntime: .NET {Environment.Version}";
        _loading = false;
    }

    private void OnAutoStartToggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool enable = AutoStartCheck.IsChecked == true;
        bool runAsAdmin = AdminAutoStartCheck.IsChecked == true;
        _configService.Current.Startup.RunAsAdminOnStartup = runAsAdmin;
        _configService.Save(notify: false);

        var (ok, msg) = _startupService.SetAutoStart(enable, runAsAdmin);
        StartupMsgText.Text = msg;
        if (!ok)
        {
            _loading = true;
            AutoStartCheck.IsChecked = _startupService.IsAutoStartEnabled();
            _loading = false;
        }
    }

    private void OnRestartAdmin(object sender, RoutedEventArgs e)
    {
        // Request UAC FIRST: if user cancels UAC, the running daemon stays completely untouched
        if (_startupService.RestartAsAdministrator("--wait-prev"))
        {
            DaemonIpcClient.SendCommand("SHUTDOWN", 250);
            System.Windows.Application.Current.Shutdown();
        }
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        string? dir = Path.GetDirectoryName(_configService.ConfigPath);
        if (!string.IsNullOrEmpty(dir))
            Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
    }

    private void OnReload(object sender, RoutedEventArgs e)
    {
        _configService.Reload();
        _onConfigReloaded();
        StartupMsgText.Text = "已重新加载配置文件";
    }

    private void OnExport(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "JSON 配置文件 (*.json)|*.json",
            FileName = "MouseGestureZ-config.json"
        };
        if (dlg.ShowDialog() == true)
        {
            _configService.ExportTo(dlg.FileName);
            StartupMsgText.Text = $"已导出到：{dlg.FileName}";
        }
    }

    private void OnImport(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "JSON 配置文件 (*.json)|*.json"
        };
        if (dlg.ShowDialog() == true)
        {
            if (_configService.ImportFrom(dlg.FileName))
            {
                _onConfigReloaded();
                StartupMsgText.Text = "配置导入成功";
            }
            else
            {
                FluentDialog.ShowAlert(Window.GetWindow(this), "导入失败", "请确认所选 JSON 配置文件格式正确。");
            }
        }
    }

    private void OnResetDefaults(object sender, RoutedEventArgs e)
    {
        if (FluentDialog.ShowConfirm(Window.GetWindow(this), "确认恢复默认", "确定将所有手势、快捷键与外观恢复为默认配置吗？此操作会覆盖当前配置。", "恢复默认", "取消", isDanger: true))
        {
            _configService.Save(DefaultConfigFactory.CreateDefault(), notify: true);
            _onConfigReloaded();
            StartupMsgText.Text = "已恢复默认配置";
        }
    }
}
