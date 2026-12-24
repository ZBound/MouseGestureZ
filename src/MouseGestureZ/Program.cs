using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using MouseGestureZ.Native;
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
        using var singleInstance = new Mutex(true, DaemonIpcServer.DaemonMutexName, out bool createdNew);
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
        // Without this the broadcast never reaches an elevated daemon, and the tray icon stays gone after Explorer restarts
        Win32Api.AllowMessageFromLowerIntegrity(Handle, _taskbarCreatedMsg);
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
    private readonly InputThread? _input;
    private readonly Win32Api.WinEventDelegate _desktopSwitchDelegate;
    private readonly System.Windows.Forms.Timer _captureWatch;
    private IntPtr _desktopSwitchHook;
    private readonly GdiTrailOverlay _trailOverlay;
    private readonly HudThread _hud;
    private readonly GdiOsdToast _osdToast;
    private readonly TrayIconManager _tray;
    private readonly DaemonIpcServer _ipc;

    public DaemonApplicationContext(string[] args)
    {
        _uiInvoker = new Control();
        _ = _uiInvoker.Handle;

        _log = new LogService();
        Application.ThreadException += (_, e) => _log.Error("Daemon", $"未捕获线程异常: {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            _log.Error("Daemon", $"未捕获域异常: {e.ExceptionObject}");
            _log.Flush();
        };

        _config = new ConfigService(_log);

        _windowTracker = new WindowTrackerService(_log);
        _windowTracker.Start();

        _executor = new ActionExecutor(_windowTracker, _config, _log);
        _gestureEngine = new GestureEngine(_config, _windowTracker, _executor, _log);
        _hotkeyEngine = new HotkeyEngine(_config, _executor, _log);

        _trailOverlay = new GdiTrailOverlay();
        _hud = new HudThread(() => _config.Current.Visual, _log);
        _osdToast = new GdiOsdToast();

        // The engine raises these on the input thread. The trail and toasts are drawn on the UI thread, the HUD on its own
        var trail = new TrailPresenter(_trailOverlay, () => _config.Current.Visual, InvokeOnLoop, _hud.BringToFront);
        _gestureEngine.TrailStarted += trail.BeginTrail;
        _gestureEngine.TrailPointsBatchAdded += trail.AddPoints;
        _gestureEngine.TrailCleared += trail.ClearTrail;
        _gestureEngine.HudUpdated += _hud.Show;
        _gestureEngine.HudHidden += _hud.Hide;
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

        _captureWatch = new System.Windows.Forms.Timer { Interval = 2000 };
        _captureWatch.Tick += (_, _) => EndCaptureIfSettingsIsGone();

        // Install hooks LAST -> zero startup mouse stutter
        _hooks = new LowLevelHookService(_log)
        {
            OnMouseEvent = _gestureEngine.HandleMouseMessage,
            OnKeyboardEvent = _hotkeyEngine.HandleKeyboardMessage
        };
        _desktopSwitchDelegate = OnDesktopSwitch;
        _input = new InputThread(StartInput, StopInput, _log);
        _input.Start();

        _log.Info("Daemon", $"MouseGestureZ 后台守护进程已启动（纯 Win32/GDI+，管理员: {StartupService.IsRunningAsAdministrator()}）");
    }

    private void StartInput()
    {
        // UAC prompts and the lock screen live on another desktop: button and key releases made there never reach the hooks
        _desktopSwitchHook = Win32Api.SetWinEventHook(
            Win32Api.EVENT_SYSTEM_DESKTOPSWITCH, Win32Api.EVENT_SYSTEM_DESKTOPSWITCH,
            IntPtr.Zero, _desktopSwitchDelegate, 0, 0, Win32Api.WINEVENT_OUTOFCONTEXT);
        _hooks.Start();
    }

    private void StopInput()
    {
        if (_desktopSwitchHook != IntPtr.Zero) Win32Api.UnhookWinEvent(_desktopSwitchHook);
        _hooks.Dispose();
        _gestureEngine.Dispose();
    }

    private void OnDesktopSwitch(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        ResetInputState();
        _hooks.Reinstall();
    }

    private void ResetInputState()
    {
        _gestureEngine.ResetState();
        _hotkeyEngine.ResetState();
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            _input?.Post(() =>
            {
                _log.Info("Daemon", "系统休眠唤醒，重置状态并重挂低级钩子");
                ResetInputState();
                _hooks.Reinstall();
            });
        }
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.SessionLock)
        {
            _input?.Post(() =>
            {
                ResetInputState();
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
                    _captureWatch.Start();
                    break;
                case "CAPTURE_END":
                    _gestureEngine.SuspendedForUiCapture = false;
                    _hotkeyEngine.SuspendedForUiCapture = false;
                    if (!_gestureEngine.SuspendedForUiCapture) _captureWatch.Stop();
                    break;
                case "SHUTDOWN":
                    ExitThread();
                    break;
            }
        });
    }

    /// <summary>If Settings dies with a dialog open, its CAPTURE_END never arrives and gestures would stay off for good.</summary>
    private void EndCaptureIfSettingsIsGone()
    {
        if (DaemonIpcServer.IsInstanceRunning(DaemonIpcServer.SettingsMutexName)) return;
        _captureWatch.Stop();
        _gestureEngine.ForceEndUiCapture();
        _hotkeyEngine.ForceEndUiCapture();
        _log.Warn("Daemon", "设置程序已异常退出，自动恢复手势与热键");
    }

    private void ReloadConfig(bool showToast)
    {
        bool ok = _config.Reload();
        _tray.UpdateState(_config.Current.Engine.Enabled);
        if (!ok) _osdToast.ShowToast("config.json 有错误，已继续使用原来的配置", 3000);
        else if (showToast) _osdToast.ShowToast("配置已重新加载", 1200);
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
        if (!_uiInvoker.InvokeRequired)
        {
            action();
            return;
        }
        try { _uiInvoker.BeginInvoke(action); }
        catch (InvalidOperationException) { } // shutting down
    }

    protected override void ExitThreadCore()
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _shellMsgWin.DestroyHandle();
        _ipc.Dispose();
        _input?.Dispose(); // removes the hooks first, so input is free again whatever follows
        _captureWatch.Dispose();
        _executor.ResumeSuspendedProcesses();
        _windowTracker.Dispose();
        _tray.Dispose();
        _trailOverlay.Dispose();
        _hud.Dispose();
        _osdToast.Dispose();
        _uiInvoker.Dispose();
        _log.Flush();
        base.ExitThreadCore();
    }
}
