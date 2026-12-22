using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using MouseGestureZ.Overlays;
using MouseGestureZ.Services;
using MouseGestureZ.UI;

namespace MouseGestureZ;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        bool waitPrev = Array.Exists(args, a => string.Equals(a, "--wait-prev", StringComparison.OrdinalIgnoreCase));
        using var singleInstance = new Mutex(true, "Local\\MouseGestureZ_Daemon_SingleInstance", out bool createdNew);
        if (!createdNew && waitPrev)
        {
            try
            {
                createdNew = singleInstance.WaitOne(3000);
            }
            catch (AbandonedMutexException)
            {
                createdNew = true;
            }
        }
        if (!createdNew)
        {
            LaunchSettingsProcess();
            return;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

        using var ctx = new DaemonApplicationContext(args);
        Application.Run(ctx);
    }

    internal static void LaunchSettingsProcess()
    {
        string settingsExe = Path.Combine(AppContext.BaseDirectory, "MouseGestureZ.Settings.exe");
        if (!File.Exists(settingsExe))
        {
            MessageBox.Show($"未找到设置程序：{settingsExe}", "MouseGestureZ", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(settingsExe)
            {
                UseShellExecute = true,
                WorkingDirectory = AppContext.BaseDirectory
            });
        }
        catch { }
    }
}

internal sealed class MessageLoopWindow : NativeWindow
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    private readonly uint _taskbarCreatedMsg;
    public event Action? TaskbarRecreated;

    public MessageLoopWindow()
    {
        _taskbarCreatedMsg = RegisterWindowMessage("TaskbarCreated");
        CreateHandle(new CreateParams());
    }

    protected override void WndProc(ref Message m)
    {
        if (_taskbarCreatedMsg != 0 && (uint)m.Msg == _taskbarCreatedMsg)
            TaskbarRecreated?.Invoke();
        base.WndProc(ref m);
    }
}

internal sealed class DaemonApplicationContext : ApplicationContext
{
    private readonly Control _uiInvoker;
    private readonly MessageLoopWindow _shellMsgWin;
    private readonly LogService _log;
    private readonly ConfigService _config;
    private readonly WindowTrackerService _windowTracker;
    private readonly ActionExecutor _executor;
    private readonly GestureEngine _gestureEngine;
    private readonly HotkeyEngine _hotkeyEngine;
    private readonly LowLevelHookService _hooks;
    private readonly GdiTrailOverlay _trailOverlay;
    private readonly GdiHudOverlay _hudOverlay;
    private readonly GdiOsdToast _osdToast;
    private readonly TrayIconManager _tray;
    private readonly DaemonIpcServer _ipc;

    public DaemonApplicationContext(string[] args)
    {
        _uiInvoker = new Control();
        _ = _uiInvoker.Handle;

        _log = new LogService();
        Application.ThreadException += (_, e) => _log.Error("Daemon", $"未捕获线程异常: {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => _log.Error("Daemon", $"未捕获域异常: {e.ExceptionObject}");

        _config = new ConfigService(_log);

        _windowTracker = new WindowTrackerService(_log);
        _windowTracker.Start();

        _executor = new ActionExecutor(_windowTracker, _config, _log);
        _gestureEngine = new GestureEngine(_config, _windowTracker, _executor, _log);
        _hotkeyEngine = new HotkeyEngine(_config, _executor, _log);

        _trailOverlay = new GdiTrailOverlay();
        _hudOverlay = new GdiHudOverlay();
        _osdToast = new GdiOsdToast();

        _gestureEngine.TrailStarted += (sx, sy, cx, cy) =>
            _trailOverlay.BeginTrail(sx, sy, cx, cy, _config.Current.Visual);
        _gestureEngine.TrailPointsBatchAdded += pts =>
            _trailOverlay.AddPointsBatch(pts);
        _gestureEngine.TrailCleared += () =>
            _trailOverlay.ClearAndHide();
        _gestureEngine.HudUpdated += (x, y, arrows, label, matched) =>
            _hudOverlay.UpdateHud(x, y, arrows, label, matched, _config.Current.Visual);
        _gestureEngine.HudHidden += () =>
            _hudOverlay.HideHud();
        _executor.OsdToastRequested += msg =>
            InvokeOnLoop(() => _osdToast.ShowToast(msg, _config.Current.Visual.OsdDurationMs));

        _tray = new TrayIconManager();
        _tray.UpdateState(_config.Current.Engine.Enabled);
        _tray.OpenSettingsRequested += Program.LaunchSettingsProcess;
        _tray.ToggleEnabledRequested += ToggleGlobalEnabled;
        _tray.ReloadConfigRequested += () => ReloadConfig(showToast: true);
        _tray.ExitRequested += ExitThread;

        _shellMsgWin = new MessageLoopWindow();
        _shellMsgWin.TaskbarRecreated += () =>
        {
            _log.Info("Daemon", "检测到 Explorer 任务栏重启，正在重建托盘图标");
            _tray.EnsureVisible();
        };

        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        _ipc = new DaemonIpcServer(HandleIpcCommand);
        _ipc.Start();

        // Install hooks LAST -> zero startup mouse stutter
        _hooks = new LowLevelHookService(_log)
        {
            OnMouseEvent = _gestureEngine.HandleMouseMessage,
            OnKeyboardEvent = _hotkeyEngine.HandleKeyboardMessage
        };
        _hooks.Start();

        _log.Info("Daemon", $"MouseGestureZ 后台守护进程已启动（纯 Win32/GDI+，管理员: {StartupService.IsRunningAsAdministrator()}）");
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            InvokeOnLoop(() =>
            {
                _log.Info("Daemon", "系统休眠唤醒，重置状态并重挂低级钩子");
                _gestureEngine.ResetState();
                _hooks.Reinstall();
            });
        }
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.SessionLock)
        {
            InvokeOnLoop(() =>
            {
                _gestureEngine.ResetState();
                if (e.Reason == SessionSwitchReason.SessionUnlock)
                {
                    _log.Info("Daemon", "桌面解锁，重挂低级钩子");
                    _hooks.Reinstall();
                }
            });
        }
    }

    private void HandleIpcCommand(string cmd)
    {
        InvokeOnLoop(() =>
        {
            switch (cmd)
            {
                case "RELOAD":
                    ReloadConfig(showToast: false);
                    break;
                case "CAPTURE_START":
                    _gestureEngine.SuspendedForUiCapture = true;
                    _hotkeyEngine.SuspendedForUiCapture = true;
                    break;
                case "CAPTURE_END":
                    _gestureEngine.SuspendedForUiCapture = false;
                    _hotkeyEngine.SuspendedForUiCapture = false;
                    break;
                case "SHUTDOWN":
                    ExitThread();
                    break;
            }
        });
    }

    private void ReloadConfig(bool showToast)
    {
        _config.Reload();
        _tray.UpdateState(_config.Current.Engine.Enabled);
        if (showToast) _osdToast.ShowToast("配置已重新加载", 1200);
    }

    private void ToggleGlobalEnabled()
    {
        bool next = !_config.Current.Engine.Enabled;
        _config.Current.Engine.Enabled = next;
        _config.Save();
        _tray.UpdateState(next);
        _osdToast.ShowToast(next ? "MouseGestureZ：已恢复" : "MouseGestureZ：已暂停", 1200);
    }

    private void InvokeOnLoop(Action action)
    {
        if (_uiInvoker.IsDisposed || !_uiInvoker.IsHandleCreated) return;
        if (_uiInvoker.InvokeRequired) _uiInvoker.BeginInvoke(action);
        else action();
    }

    protected override void ExitThreadCore()
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _shellMsgWin.DestroyHandle();
        _ipc.Dispose();
        _hooks.Dispose();
        _gestureEngine.Dispose();
        _windowTracker.Dispose();
        _tray.Dispose();
        _trailOverlay.Dispose();
        _hudOverlay.Dispose();
        _osdToast.Dispose();
        _uiInvoker.Dispose();
        base.ExitThreadCore();
    }
}
