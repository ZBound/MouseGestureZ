using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using MouseGestureZ.Native;
using MouseGestureZ.Services;
using MouseGestureZ.UI;

namespace MouseGestureZ;

public partial class SettingsApp : System.Windows.Application
{
    private Mutex? _singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstance = new Mutex(true, DaemonIpcServer.SettingsMutexName, out bool createdNew);
        if (!createdNew)
        {
            _singleInstance.Dispose();
            _singleInstance = null;
            BringExistingInstanceToFront();
            Shutdown();
            return;
        }

        var log = new LogService();
        var config = new ConfigService(log);
        // Every change saved in Settings UI immediately hot-reloads the running background daemon via IPC
        config.ConfigChanged += _ => Task.Run(() => DaemonIpcClient.SendCommand("RELOAD"));

        ThemeManager.ApplyTheme(config.Current.Visual.Theme);
        var startup = new StartupService(log);

        var mainWin = new MainWindow(config, startup, log);
        MainWindow = mainWin;
        mainWin.Show();

        if (config.LastCorruptBackupPath != null)
        {
            UI.Dialogs.FluentDialog.ShowAlert(mainWin, "配置文件已损坏",
                $"config.json 无法读取，已恢复为默认配置。原文件备份在：\n{config.LastCorruptBackupPath}");
        }
    }

    private static void BringExistingInstanceToFront()
    {
        try
        {
            int ownPid = Environment.ProcessId;
            foreach (var p in Process.GetProcessesByName("MouseGestureZ.Settings"))
            {
                using (p)
                {
                    if (p.Id == ownPid) continue;
                    IntPtr hwnd = p.MainWindowHandle;
                    if (hwnd != IntPtr.Zero && Win32Api.IsWindow(hwnd))
                    {
                        WindowTrackerService.ActivateWindowSafely(hwnd);
                        return;
                    }
                }
            }

            // Fallback: enumerate top-level windows owned by another MouseGestureZ.Settings process
            Win32Api.EnumWindows((hwnd, _) =>
            {
                if (!Win32Api.IsWindowVisible(hwnd)) return true;
                Win32Api.GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == (uint)ownPid) return true;
                string title = Win32Api.GetWindowTitle(hwnd);
                if (string.Equals(title, "MouseGestureZ", StringComparison.Ordinal))
                {
                    WindowTrackerService.ActivateWindowSafely(hwnd);
                    return false;
                }
                return true;
            }, IntPtr.Zero);
        }
        catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Safety net: ensure daemon capture pause is never left engaged if Settings closes abruptly. Not for a second
        // instance that only brought the first one to the front: that would end a recording in progress there.
        if (_singleInstance != null) DaemonIpcClient.SendCommand("CAPTURE_END", 150);
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
