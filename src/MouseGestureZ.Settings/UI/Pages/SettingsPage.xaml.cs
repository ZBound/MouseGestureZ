using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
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
    private bool _autoStartBusy;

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

        ConfigPathText.Text = $"配置文件路径：{_configService.ConfigPath}";
        EnvInfoText.Text = $"MouseGestureZ v{typeof(SettingsPage).Assembly.GetName().Version?.ToString(3)}（.NET 8 框架依赖版）\nOS: {Environment.OSVersion}\nRuntime: .NET {Environment.Version}";
        _loading = false;
        _ = RefreshAutoStartAsync();
    }

    /// <summary>Asks Windows for the real state. That starts schtasks.exe, so it must not hold up the window.</summary>
    private async Task RefreshAutoStartAsync()
    {
        if (_autoStartBusy) return;
        _autoStartBusy = true;
        try
        {
            var (enabled, elevated) = await Task.Run(_startupService.GetAutoStartState);
            ShowAutoStart(enabled, elevated);
        }
        finally
        {
            _autoStartBusy = false;
        }
    }

    private void ShowAutoStart(bool enabled, bool elevated)
    {
        _loading = true;
        AutoStartCheck.IsChecked = enabled;
        AdminAutoStartCheck.IsChecked = enabled && elevated;
        AutoStartCheck.IsEnabled = AdminAutoStartCheck.IsEnabled = true;
        _loading = false;
    }

    private async void OnAutoStartToggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        // The main switch never asks for more than the user already has: from a standard process it sets up ordinary
        // auto-start. Only the administrator switch brings up a UAC prompt.
        bool viaAdminSwitch = sender == AdminAutoStartCheck;
        bool admin = viaAdminSwitch
            ? AdminAutoStartCheck.IsChecked == true
            : StartupService.IsRunningAsAdministrator() && _configService.Current.Startup.RunAsAdminOnStartup;
        bool enable = viaAdminSwitch ? admin || AutoStartCheck.IsChecked == true : AutoStartCheck.IsChecked == true;

        _autoStartBusy = true;
        AutoStartCheck.IsEnabled = AdminAutoStartCheck.IsEnabled = false;
        StartupMsgText.Text = "正在更新自启设置…";
        try
        {
            var (ok, msg, enabledNow, elevatedNow) = await Task.Run(() =>
            {
                var (success, message) = _startupService.SetAutoStart(enable, admin);
                var state = _startupService.GetAutoStartState();
                return (success, message, state.Enabled, state.Elevated);
            });

            if (ok && enable)
            {
                _configService.Current.Startup.RunAsAdminOnStartup = admin;
                _configService.Save(notify: false);
            }
            StartupMsgText.Text = msg;
            ShowAutoStart(enabledNow, elevatedNow);
        }
        catch (Exception ex)
        {
            StartupMsgText.Text = $"更新自启设置失败：{ex.Message}";
            ShowAutoStart(AutoStartCheck.IsChecked == true, AdminAutoStartCheck.IsChecked == true);
        }
        finally
        {
            _autoStartBusy = false;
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
        if (!_configService.Reload())
        {
            FluentDialog.ShowAlert(Window.GetWindow(this), "配置文件有错误",
                "config.json 无法读取，已继续使用当前配置，文件没有被改动。\n请检查最近手动修改的位置，具体原因见“运行日志”。");
            return;
        }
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
            if (!ConfigService.InspectImportFile(dlg.FileName, out var sensitive))
            {
                FluentDialog.ShowAlert(Window.GetWindow(this), "导入失败", "请确认所选 JSON 配置文件格式正确。");
                return;
            }

            if (sensitive.Count > 0)
            {
                string preview = string.Join("\n", sensitive.Count > 6
                    ? new[] { string.Join("\n", sensitive.GetRange(0, 6)), $"…… 共 {sensitive.Count} 项" }
                    : new[] { string.Join("\n", sensitive) });
                bool confirmed = FluentDialog.ShowConfirm(
                    Window.GetWindow(this),
                    "导入安全确认",
                    $"所选配置包含以下外部命令或程序启动规则，请确认来源可信后再导入：\n\n{preview}",
                    "确认导入",
                    "取消",
                    isDanger: true);
                if (!confirmed) return;
            }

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
