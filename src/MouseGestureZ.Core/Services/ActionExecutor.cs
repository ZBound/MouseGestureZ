using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MouseGestureZ.Models;
using MouseGestureZ.Native;

namespace MouseGestureZ.Services;

public sealed class ActionExecutor
{
    private sealed record SuspendedProcessInfo(DateTime StartTimeUtc);

    private readonly WindowTrackerService _windowTracker;
    private readonly ConfigService _configService;
    private readonly LogService _log;
    private readonly ConcurrentDictionary<uint, SuspendedProcessInfo> _suspendedPids = new();

    public event Action<string>? OsdToastRequested;

    public ActionExecutor(WindowTrackerService windowTracker, ConfigService configService, LogService log)
    {
        _windowTracker = windowTracker;
        _configService = configService;
        _log = log;
    }

    public async Task ExecuteChainAsync(IReadOnlyList<ActionStep> steps, WindowSnapshot target)
    {
        foreach (var step in steps)
        {
            try
            {
                await ExecuteSingleAsync(step, target);
            }
            catch (Exception ex)
            {
                _log.Error("Action", $"执行动作 {step.Type} 失败: {ex.Message}");
            }
        }
    }

    private static bool ActsOnWindow(ActionType type) => type is
        ActionType.MinimizeWindow or ActionType.MaximizeOrRestoreWindow or ActionType.CloseWindow or ActionType.ToggleTopMost
        or ActionType.AdjustWindowOpacity or ActionType.CenterResetWindow
        or ActionType.ProcessToggleSuspend or ActionType.ProcessRestart;

    private async Task ExecuteSingleAsync(ActionStep step, WindowSnapshot target)
    {
        // "Close window" on empty desktop would ask Windows to shut down, "minimize" would hide the desktop icons
        if (ActsOnWindow(step.Type) && WindowTrackerService.IsShellSurface(target.ClassName))
        {
            _log.Info("Action", $"目标是桌面或任务栏，已跳过: {DescribeAction(step)}");
            return;
        }

        switch (step.Type)
        {
            case ActionType.SendKeys:
                if (target.Hwnd != IntPtr.Zero && Win32Api.GetForegroundWindow() != target.Hwnd)
                {
                    WindowTrackerService.ActivateWindowSafely(target.Hwnd);
                    await Task.Delay(15);
                }
                SendKeyCombo(step.Param1);
                break;

            case ActionType.ActivatePrevWindow:
                _windowTracker.ActivatePreviousWindow();
                break;

            case ActionType.MinimizeWindow:
                if (target.Hwnd != IntPtr.Zero)
                    _windowTracker.MinimizeWindowSafely(target.Hwnd);
                break;

            case ActionType.MaximizeOrRestoreWindow:
                if (target.Hwnd != IntPtr.Zero)
                    WindowTrackerService.MaximizeOrRestoreSafely(target.Hwnd);
                break;

            case ActionType.CloseWindow:
                if (target.Hwnd != IntPtr.Zero)
                    Win32Api.PostMessage(target.Hwnd, Win32Api.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                break;

            case ActionType.ToggleTopMost:
                ToggleTopMost(target);
                break;

            case ActionType.AdjustWindowOpacity:
                AdjustWindowOpacity(target, step.Param1);
                break;

            case ActionType.CenterResetWindow:
                CenterResetWindow(target, step.Param1);
                break;

            case ActionType.CopyWindowPath:
                CopyWindowPath(target);
                break;

            case ActionType.ToggleAppMute:
            {
                var res = WasapiAudio.ToggleWindowMute(target.Hwnd);
                NotifyToast(res.Message);
                _log.Info("Audio", res.Message);
                break;
            }

            case ActionType.SystemVolumeUp:
            case ActionType.SystemVolumeDown:
            case ActionType.SystemVolumeMute:
                SendVolumeKey(step.Type);
                break;

            case ActionType.LaunchGamingBox:
                await LaunchOrActivateGamingBoxAsync();
                break;

            case ActionType.LaunchOrActivateApp:
                LaunchOrActivateApp(step.Param1, step.Param2, target);
                break;

            case ActionType.ProcessToggleSuspend:
                ToggleProcessSuspend(target);
                break;

            case ActionType.ProcessRestart:
                RestartProcess(target);
                break;

            case ActionType.RunCommand:
                RunExternalCommand(step.Param1, step.Param2, step.Flag, target);
                break;

            case ActionType.ShowOsdToast:
                NotifyToast(ExpandTemplate(step.Param1, target));
                break;

            case ActionType.Delay:
                if (int.TryParse(step.Param1, out int ms) && ms > 0)
                    await Task.Delay(Math.Min(ms, 30000));
                break;
        }
    }

    private void ToggleTopMost(WindowSnapshot target)
    {
        if (target.Hwnd == IntPtr.Zero) return;
        long ex = Win32Api.GetWindowLongPtr(target.Hwnd, Win32Api.GWL_EXSTYLE);
        bool isTop = (ex & Win32Api.WS_EX_TOPMOST) != 0;
        Win32Api.SetWindowPos(
            target.Hwnd,
            isTop ? Win32Api.HWND_NOTOPMOST : Win32Api.HWND_TOPMOST,
            0, 0, 0, 0,
            Win32Api.SWP_NOMOVE | Win32Api.SWP_NOSIZE | Win32Api.SWP_NOACTIVATE);
        string name = string.IsNullOrEmpty(target.ProcessName) ? "当前窗口" : Path.GetFileNameWithoutExtension(target.ProcessName);
        NotifyToast(isTop ? $"已取消置顶：{name}" : $"已置顶：{name}");
    }

    private void AdjustWindowOpacity(WindowSnapshot target, string param)
    {
        if (target.Hwnd == IntPtr.Zero) return;
        long ex = Win32Api.GetWindowLongPtr(target.Hwnd, Win32Api.GWL_EXSTYLE);
        byte currentAlpha = 255;
        if ((ex & Win32Api.WS_EX_LAYERED) != 0 && Win32Api.GetLayeredWindowAttributes(target.Hwnd, out _, out byte a, out uint flags) && (flags & Win32Api.LWA_ALPHA) != 0)
        {
            currentAlpha = a;
        }
        else
        {
            Win32Api.SetWindowLongPtr(target.Hwnd, Win32Api.GWL_EXSTYLE, ex | Win32Api.WS_EX_LAYERED);
        }

        int currentPct = (int)Math.Round(currentAlpha * 100.0 / 255.0);
        int nextPct;
        string p = (param ?? string.Empty).Trim();
        if (p.Equals("reset", StringComparison.OrdinalIgnoreCase))
        {
            nextPct = 100;
        }
        else if ((p.StartsWith('+') || p.StartsWith('-')) && int.TryParse(p, out int delta))
        {
            nextPct = Math.Clamp(currentPct + delta, 25, 100);
        }
        else if (int.TryParse(p, out int absPct))
        {
            nextPct = Math.Clamp(absPct, 25, 100);
        }
        else
        {
            nextPct = currentPct > 85 ? 80 : 100;
        }

        byte newAlpha = (byte)Math.Clamp((int)Math.Round(nextPct * 255.0 / 100.0), 64, 255);
        Win32Api.SetLayeredWindowAttributes(target.Hwnd, 0, newAlpha, Win32Api.LWA_ALPHA);
        NotifyToast($"窗口透明度：{nextPct}%");
    }

    private void CenterResetWindow(WindowSnapshot target, string sizeSpec)
    {
        if (target.Hwnd == IntPtr.Zero) return;
        if (Win32Api.IsIconic(target.Hwnd) || Win32Api.IsZoomed(target.Hwnd))
            Win32Api.ShowWindow(target.Hwnd, Win32Api.SW_RESTORE);

        IntPtr hMon = Win32Api.MonitorFromWindow(target.Hwnd, Win32Api.MONITOR_DEFAULTTONEAREST);
        var mi = new Win32Api.MONITORINFO { cbSize = Marshal.SizeOf<Win32Api.MONITORINFO>() };
        if (!Win32Api.GetMonitorInfo(hMon, ref mi)) return;

        int workW = mi.rcWork.Width;
        int workH = mi.rcWork.Height;
        int targetW = (int)(workW * 0.75);
        int targetH = (int)(workH * 0.75);

        string spec = (sizeSpec ?? string.Empty).Trim();
        if (spec.EndsWith('%') && int.TryParse(spec[..^1], out int pct) && pct is >= 20 and <= 100)
        {
            targetW = workW * pct / 100;
            targetH = workH * pct / 100;
        }
        else if (spec.Contains('x', StringComparison.OrdinalIgnoreCase))
        {
            var parts = spec.Split('x', 'X');
            if (parts.Length == 2 && int.TryParse(parts[0], out int w) && int.TryParse(parts[1], out int h) && w >= 200 && h >= 150)
            {
                targetW = Math.Min(w, workW);
                targetH = Math.Min(h, workH);
            }
        }

        int x = mi.rcWork.Left + (workW - targetW) / 2;
        int y = mi.rcWork.Top + (workH - targetH) / 2;
        Win32Api.SetWindowPos(target.Hwnd, IntPtr.Zero, x, y, targetW, targetH, Win32Api.SWP_NOZORDER | Win32Api.SWP_SHOWWINDOW);
        NotifyToast($"已居中复位窗口 ({targetW}×{targetH})");
    }

    private void CopyWindowPath(WindowSnapshot target)
    {
        if (string.IsNullOrEmpty(target.ProcessPath))
        {
            NotifyToast("无法获取当前窗口进程路径");
            return;
        }
        SetClipboardText(target.ProcessPath);
        NotifyToast($"已复制路径：{Path.GetFileName(target.ProcessPath)}");
    }

    // Freezing any of these freezes the desktop itself, including the input needed to undo it
    private static readonly HashSet<string> NeverSuspend = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "dwm.exe", "csrss.exe", "winlogon.exe", "wininit.exe", "services.exe", "lsass.exe", "smss.exe",
        "svchost.exe", "sihost.exe", "ctfmon.exe", "fontdrvhost.exe", "TextInputHost.exe", "ApplicationFrameHost.exe",
        "ShellExperienceHost.exe", "StartMenuExperienceHost.exe", "SearchHost.exe", "LockApp.exe", "Taskmgr.exe"
    };

    public static bool IsProtectedSystemProcess(string processName) =>
        !string.IsNullOrEmpty(processName) && NeverSuspend.Contains(processName);

    private static DateTime? TryGetProcessStartTimeUtc(uint pid)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return p.StartTime.ToUniversalTime();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Processes we froze stay frozen after we exit, with nothing left that knows how to thaw them.</summary>
    public void ResumeSuspendedProcesses()
    {
        foreach (var (pid, info) in _suspendedPids)
        {
            // Guard against PID reuse: only resume if the process still matches its original start time
            DateTime? nowStart = TryGetProcessStartTimeUtc(pid);
            if (nowStart == null || nowStart.Value != info.StartTimeUtc) continue;

            IntPtr hProc = Win32Api.OpenProcess(Win32Api.PROCESS_SUSPEND_RESUME, false, pid);
            if (hProc == IntPtr.Zero) continue;
            try { Win32Api.NtResumeProcess(hProc); }
            finally { Win32Api.CloseHandle(hProc); }
        }
        _suspendedPids.Clear();
    }

    private void ToggleProcessSuspend(WindowSnapshot target)
    {
        if (target.ProcessId == 0 || target.ProcessId == (uint)Environment.ProcessId) return;
        if (IsProtectedSystemProcess(target.ProcessName))
        {
            NotifyToast($"{target.ProcessName} 是系统关键进程，不能暂停");
            return;
        }
        IntPtr hProc = Win32Api.OpenProcess(Win32Api.PROCESS_SUSPEND_RESUME, false, target.ProcessId);
        if (hProc == IntPtr.Zero)
        {
            NotifyToast("权限不足，无法暂停/恢复该进程");
            return;
        }
        try
        {
            DateTime startUtc = TryGetProcessStartTimeUtc(target.ProcessId) ?? DateTime.MinValue;
            bool currentlySuspended = _suspendedPids.TryGetValue(target.ProcessId, out var info)
                && info.StartTimeUtc == startUtc;
            int status = currentlySuspended ? Win32Api.NtResumeProcess(hProc) : Win32Api.NtSuspendProcess(hProc);
            if (status == 0)
            {
                if (currentlySuspended)
                    _suspendedPids.TryRemove(target.ProcessId, out _);
                else
                    _suspendedPids[target.ProcessId] = new SuspendedProcessInfo(startUtc);
                NotifyToast(currentlySuspended ? $"已恢复进程：{target.ProcessName}" : $"已暂停进程：{target.ProcessName}");
            }
            else
            {
                NotifyToast($"进程操作失败 (0x{status:X8})");
            }
        }
        finally
        {
            Win32Api.CloseHandle(hProc);
        }
    }

    private void RestartProcess(WindowSnapshot target)
    {
        if (target.ProcessId == 0 || target.ProcessId == (uint)Environment.ProcessId || string.IsNullOrEmpty(target.ProcessPath)) return;
        if (IsProtectedSystemProcess(target.ProcessName))
        {
            NotifyToast($"{target.ProcessName} 是系统关键进程，不能重启");
            return;
        }
        try
        {
            bool wasElevated = ProcessLauncher.IsProcessElevated(target.ProcessId);
            using var proc = Process.GetProcessById((int)target.ProcessId);
            proc.Kill();
            proc.WaitForExit(3000);
            _suspendedPids.TryRemove(target.ProcessId, out _);

            ProcessLauncher.Start(
                target.ProcessPath,
                string.Empty,
                Path.GetDirectoryName(target.ProcessPath),
                hidden: false,
                useShellExecute: true,
                preserveElevation: wasElevated);
            NotifyToast($"已重启：{target.ProcessName}");
        }
        catch (Exception ex)
        {
            NotifyToast($"重启失败：{ex.Message}");
        }
    }

    private void LaunchOrActivateApp(string pathOrExe, string args, WindowSnapshot target)
    {
        if (string.IsNullOrWhiteSpace(pathOrExe)) return;
        if (CommandTemplate.ContainsUntrustedVariable(pathOrExe))
        {
            _log.Warn("Action", "为防止路径注入，启动程序路径不支持 {title}/{clipboard}/{class} 变量");
            return;
        }
        string expandedPath = ExpandTemplate(pathOrExe, target);
        string expandedArgs = CommandTemplate.ExpandArguments(expandedPath, args, target, GetClipboardText);
        string exeName = Path.GetFileNameWithoutExtension(expandedPath);

        // Try activating an existing visible window of this process first
        IntPtr found = IntPtr.Zero;
        Win32Api.EnumWindows((hwnd, _) =>
        {
            if (!Win32Api.IsWindowVisible(hwnd)) return true;
            Win32Api.GetWindowThreadProcessId(hwnd, out uint pid);
            string p = Win32Api.GetProcessImagePath(pid);
            if (!string.IsNullOrEmpty(p) && string.Equals(Path.GetFileNameWithoutExtension(p), exeName, StringComparison.OrdinalIgnoreCase))
            {
                string title = Win32Api.GetWindowTitle(hwnd);
                if (!string.IsNullOrWhiteSpace(title))
                {
                    found = hwnd;
                    return false;
                }
            }
            return true;
        }, IntPtr.Zero);

        if (found != IntPtr.Zero)
        {
            WindowTrackerService.ActivateWindowSafely(found);
            return;
        }

        ProcessLauncher.Start(
            expandedPath,
            expandedArgs,
            File.Exists(expandedPath) ? Path.GetDirectoryName(expandedPath) : null,
            hidden: false,
            useShellExecute: true);
    }

    /// <summary>
    /// Exact port of 浏览器恢复与游戏盒子.ahk Ctrl+G logic:
    /// finds running visible GamingBox/Launcher window, or launches latest version Launcher.exe and activates it.
    /// </summary>
    private async Task LaunchOrActivateGamingBoxAsync()
    {
        IntPtr existing = FindGamingBoxWindow();
        if (existing != IntPtr.Zero)
        {
            WindowTrackerService.ActivateWindowSafely(existing);
            return;
        }

        string launcher = FindGamingBoxLauncher();
        if (string.IsNullOrEmpty(launcher))
        {
            NotifyToast("未找到小米游戏盒子启动程序");
            return;
        }

        try
        {
            ProcessLauncher.Start(
                launcher,
                string.Empty,
                Path.GetDirectoryName(launcher),
                hidden: false,
                useShellExecute: true);
        }
        catch (Exception ex)
        {
            NotifyToast($"启动小米游戏盒子失败：{ex.Message}");
            return;
        }

        for (int i = 0; i < 75; i++)
        {
            await Task.Delay(200);
            IntPtr h = FindGamingBoxWindow();
            if (h != IntPtr.Zero)
            {
                WindowTrackerService.ActivateWindowSafely(h);
                return;
            }
        }
    }

    private static IntPtr FindGamingBoxWindow()
    {
        IntPtr found = IntPtr.Zero;
        Win32Api.EnumWindows((hwnd, _) =>
        {
            if (!Win32Api.IsWindowVisible(hwnd)) return true;
            Win32Api.GetWindowThreadProcessId(hwnd, out uint pid);
            string exe = Path.GetFileName(Win32Api.GetProcessImagePath(pid));
            if (!exe.Equals("GamingBox.exe", StringComparison.OrdinalIgnoreCase)
                && !exe.Equals("Launcher.exe", StringComparison.OrdinalIgnoreCase))
                return true;

            string title = Win32Api.GetWindowTitle(hwnd);
            if (string.IsNullOrWhiteSpace(title)) return true;
            if (Regex.IsMatch(title, @"(GDI\+ Window|AutoHotkey|MSCTFIME|Default IME|^IME)", RegexOptions.IgnoreCase))
                return true;

            if (Regex.IsMatch(title, @"小米游戏盒|GamingBox|Timi", RegexOptions.IgnoreCase))
            {
                found = hwnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static string FindGamingBoxLauncher()
    {
        string[] bases =
        {
            @"C:\Program Files (x86)\Timi Personal Computing\GamingBox",
            @"C:\Program Files\Timi Personal Computing\GamingBox"
        };

        string bestExe = string.Empty;
        string bestVer = string.Empty;

        foreach (string dir in bases)
        {
            if (!Directory.Exists(dir)) continue;
            foreach (string sub in Directory.GetDirectories(dir))
            {
                string candidate = Path.Combine(sub, "Launcher.exe");
                if (!File.Exists(candidate)) continue;
                string ver = Path.GetFileName(sub);
                if (string.IsNullOrEmpty(bestExe) || CompareVersionStrings(ver, bestVer) > 0)
                {
                    bestExe = candidate;
                    bestVer = ver;
                }
            }
            string rootCandidate = Path.Combine(dir, "Launcher.exe");
            if (string.IsNullOrEmpty(bestExe) && File.Exists(rootCandidate))
                bestExe = rootCandidate;
        }
        return bestExe;
    }

    public static int CompareVersionStrings(string a, string b)
    {
        var pa = a.Split('.');
        var pb = b.Split('.');
        int len = Math.Max(pa.Length, pb.Length);
        for (int i = 0; i < len; i++)
        {
            int na = i < pa.Length && int.TryParse(pa[i], out int va) ? va : 0;
            int nb = i < pb.Length && int.TryParse(pb[i], out int vb) ? vb : 0;
            if (na != nb) return na.CompareTo(nb);
        }
        return 0;
    }

    private void RunExternalCommand(string fileName, string arguments, bool hidden, WindowSnapshot target)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return;
        if (CommandTemplate.ContainsUntrustedVariable(fileName))
        {
            _log.Warn("Command", "为防止命令路径注入，可执行程序名不支持 {title}/{clipboard}/{class} 变量");
            NotifyToast("外部命令程序路径不能包含窗口标题或剪贴板变量");
            return;
        }

        string exe = ExpandTemplate(fileName, target);
        string? cachedClip = null;
        string GetClipOnce() => cachedClip ??= GetClipboardText();
        string args = CommandTemplate.ExpandArguments(exe, arguments, target, GetClipOnce);

        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["MGZ_EXE"] = target.ProcessName,
            ["MGZ_TITLE"] = target.Title,
            ["MGZ_HWND"] = target.Hwnd.ToInt64().ToString(),
            ["MGZ_CLASS"] = target.ClassName,
            ["MGZ_PROCESS_PATH"] = target.ProcessPath
        };
        if (arguments.Contains("{clipboard}", StringComparison.OrdinalIgnoreCase) || cachedClip != null)
            env["MGZ_CLIPBOARD"] = GetClipOnce();

        ProcessLauncher.Start(
            exe,
            args,
            File.Exists(exe) ? Path.GetDirectoryName(exe) : null,
            hidden: hidden,
            useShellExecute: !hidden,
            extraEnv: hidden ? env : null);
        // Log the template, not the expanded text: {clipboard} may hold a password, and this file is plain text in %TEMP%
        _log.Info("Command", $"已运行外部命令: {fileName} {arguments}");
    }

    public static string ExpandTemplate(string template, WindowSnapshot target, string? clipboardOverride = null) =>
        CommandTemplate.ExpandText(template, target, () => clipboardOverride ?? GetClipboardText());

    private const ushort MenuMaskVk = 0xE8; // Unassigned harmless VK used as Win/Alt menu mask

    /// <summary>Marks a held Alt/Win as "used", so releasing it opens neither the app's menu bar nor the Start menu.</summary>
    public static void SendMenuMaskKey()
    {
        var inputs = new List<Win32Api.INPUT>(2);
        AddKey(inputs, MenuMaskVk, keyUp: false);
        AddKey(inputs, MenuMaskVk, keyUp: true);
        Win32Api.SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<Win32Api.INPUT>());
    }

    public static void SendKeyCombo(string combo)
    {
        if (!HotkeyEngine.TryParseKeyCombo(combo, out bool ctrl, out bool alt, out bool shift, out bool win, out uint vk))
            return;

        var inputs = new List<Win32Api.INPUT>();

        // Temporarily release physically held modifiers that are NOT wanted in the target chord
        bool physLWin = IsKeyDown(0x5B);
        bool physRWin = IsKeyDown(0x5C);
        bool physLAlt = IsKeyDown(0xA4);
        bool physRAlt = IsKeyDown(0xA5);
        bool physLCtrl = IsKeyDown(0xA2);
        bool physRCtrl = IsKeyDown(0xA3);
        bool physLShift = IsKeyDown(0xA0);
        bool physRShift = IsKeyDown(0xA1);

        // Mask Win/Alt key release so releasing physical Win (e.g. after Ctrl+Win+Z) never opens Start Menu!
        if ((!win && (physLWin || physRWin)) || (!alt && (physLAlt || physRAlt)))
        {
            AddKey(inputs, MenuMaskVk, keyUp: false);
            AddKey(inputs, MenuMaskVk, keyUp: true);
        }

        if (!win && physLWin) AddKey(inputs, 0x5B, keyUp: true);
        if (!win && physRWin) AddKey(inputs, 0x5C, keyUp: true);
        if (!alt && physLAlt) AddKey(inputs, 0xA4, keyUp: true);
        if (!alt && physRAlt) AddKey(inputs, 0xA5, keyUp: true);
        if (!ctrl && physLCtrl) AddKey(inputs, 0xA2, keyUp: true);
        if (!ctrl && physRCtrl) AddKey(inputs, 0xA3, keyUp: true);
        if (!shift && physLShift) AddKey(inputs, 0xA0, keyUp: true);
        if (!shift && physRShift) AddKey(inputs, 0xA1, keyUp: true);

        if (ctrl && !physLCtrl && !physRCtrl) AddKey(inputs, 0x11, keyUp: false);
        if (alt && !physLAlt && !physRAlt) AddKey(inputs, 0x12, keyUp: false);
        if (shift && !physLShift && !physRShift) AddKey(inputs, 0x10, keyUp: false);
        if (win && !physLWin && !physRWin) AddKey(inputs, 0x5B, keyUp: false);

        AddKey(inputs, (ushort)vk, keyUp: false);
        AddKey(inputs, (ushort)vk, keyUp: true);

        if (win && !physLWin && !physRWin) AddKey(inputs, 0x5B, keyUp: true);
        if (shift && !physLShift && !physRShift) AddKey(inputs, 0x10, keyUp: true);
        if (alt && !physLAlt && !physRAlt) AddKey(inputs, 0x12, keyUp: true);
        if (ctrl && !physLCtrl && !physRCtrl) AddKey(inputs, 0x11, keyUp: true);

        Win32Api.SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<Win32Api.INPUT>());
    }

    public static void SendVolumeKey(ActionType volType)
    {
        ushort vk = volType switch
        {
            ActionType.SystemVolumeUp => 0xAF,
            ActionType.SystemVolumeDown => 0xAE,
            ActionType.SystemVolumeMute => 0xAD,
            _ => 0
        };
        if (vk == 0) return;
        var inputs = new List<Win32Api.INPUT>(2);
        AddKey(inputs, vk, false);
        AddKey(inputs, vk, true);
        Win32Api.SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<Win32Api.INPUT>());
    }

    /// <summary>
    /// Replays a swallowed right-click where it was made. The user has usually moved on by now, so the cursor is put back
    /// where it is at this moment rather than where the button was released, and the whole sequence goes out in a single
    /// SendInput call, which real mouse movement cannot interleave with. Setting the position step by step made the
    /// cursor visibly jump back after every right-click.
    /// </summary>
    public static void EmulateNativeRightClick(int startX, int startY, int endX, int endY)
    {
        if (!Win32Api.GetCursorPos(out var now)) now = new Win32Api.POINT { X = endX, Y = endY };
        SendMouse(BuildRightClickReplay(startX, startY, endX, endY, now.X, now.Y));
    }

    /// <summary>Presses the right button at the start point and leaves it down, with the cursor back at its current position.</summary>
    public static void EmulateNativeRightDownAndMove(int startX, int startY)
    {
        if (!Win32Api.GetCursorPos(out var now)) now = new Win32Api.POINT { X = startX, Y = startY };
        SendMouse(new[]
        {
            MouseStep.MoveTo(startX, startY),
            MouseStep.Button(Win32Api.MOUSEEVENTF_RIGHTDOWN),
            MouseStep.MoveTo(now.X, now.Y)
        });
    }

    public readonly record struct MouseStep(uint Flags, int X, int Y)
    {
        public static MouseStep MoveTo(int x, int y) => new(Win32Api.MOUSEEVENTF_MOVE, x, y);
        public static MouseStep Button(uint flags) => new(flags, 0, 0);
    }

    public static IReadOnlyList<MouseStep> BuildRightClickReplay(int startX, int startY, int endX, int endY, int nowX, int nowY)
    {
        var steps = new List<MouseStep>(5);
        if (nowX != startX || nowY != startY) steps.Add(MouseStep.MoveTo(startX, startY));
        steps.Add(MouseStep.Button(Win32Api.MOUSEEVENTF_RIGHTDOWN));
        if (endX != startX || endY != startY) steps.Add(MouseStep.MoveTo(endX, endY));
        steps.Add(MouseStep.Button(Win32Api.MOUSEEVENTF_RIGHTUP));
        if (nowX != endX || nowY != endY) steps.Add(MouseStep.MoveTo(nowX, nowY));
        return steps;
    }

    private static void SendMouse(IReadOnlyList<MouseStep> steps)
    {
        int left = Win32Api.GetSystemMetrics(Win32Api.SM_XVIRTUALSCREEN);
        int top = Win32Api.GetSystemMetrics(Win32Api.SM_YVIRTUALSCREEN);
        int width = Win32Api.GetSystemMetrics(Win32Api.SM_CXVIRTUALSCREEN);
        int height = Win32Api.GetSystemMetrics(Win32Api.SM_CYVIRTUALSCREEN);

        var inputs = new Win32Api.INPUT[steps.Count];
        for (int i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            bool move = step.Flags == Win32Api.MOUSEEVENTF_MOVE;
            inputs[i] = new Win32Api.INPUT
            {
                type = Win32Api.INPUT_MOUSE,
                U = new Win32Api.InputUnion
                {
                    mi = new Win32Api.MOUSEINPUT
                    {
                        dx = move ? ToAbsolute(step.X, left, width) : 0,
                        dy = move ? ToAbsolute(step.Y, top, height) : 0,
                        dwFlags = move
                            ? Win32Api.MOUSEEVENTF_MOVE | Win32Api.MOUSEEVENTF_ABSOLUTE | Win32Api.MOUSEEVENTF_VIRTUALDESK
                            : step.Flags,
                        dwExtraInfo = Win32Api.InjectedTag
                    }
                }
            };
        }
        Win32Api.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Win32Api.INPUT>());
    }

    /// <summary>
    /// Pixel -> SendInput's 0..65535 desktop range. Windows converts back with a truncating division, so round up here:
    /// that is what makes the round trip land on exactly the same pixel.
    /// </summary>
    public static int ToAbsolute(int pixel, int origin, int size) =>
        size <= 0 ? 0 : (int)(((long)(pixel - origin) * 65536 + size - 1) / size);

    private static void AddKey(List<Win32Api.INPUT> list, ushort vk, bool keyUp)
    {
        uint flags = keyUp ? Win32Api.KEYEVENTF_KEYUP : 0;
        if (IsExtendedVk(vk)) flags |= Win32Api.KEYEVENTF_EXTENDEDKEY;
        list.Add(new Win32Api.INPUT
        {
            type = Win32Api.INPUT_KEYBOARD,
            U = new Win32Api.InputUnion
            {
                ki = new Win32Api.KEYBDINPUT
                {
                    wVk = vk,
                    wScan = (ushort)Win32Api.MapVirtualKey(vk, 0),
                    dwFlags = flags,
                    dwExtraInfo = Win32Api.InjectedTag
                }
            }
        });
    }

    private static bool IsExtendedVk(ushort vk) =>
        vk is 0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28
            or 0x2D or 0x2E or 0x5B or 0x5C or 0xA3 or 0xA5 or 0xAD or 0xAE or 0xAF;

    private static bool IsKeyDown(int vk) => (Win32Api.GetAsyncKeyState(vk) & 0x8000) != 0;

    private void NotifyToast(string text)
    {
        if (!_configService.Current.Visual.ShowOsdToast || string.IsNullOrWhiteSpace(text)) return;
        OsdToastRequested?.Invoke(text);
    }

    private static string GetClipboardText()
    {
        string text = string.Empty;
        var t = new Thread(() =>
        {
            try { if (System.Windows.Forms.Clipboard.ContainsText()) text = System.Windows.Forms.Clipboard.GetText(); }
            catch { }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join(500);
        return text;
    }

    private static void SetClipboardText(string text)
    {
        var t = new Thread(() =>
        {
            try { System.Windows.Forms.Clipboard.SetText(text); }
            catch { }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join(500);
    }

    public static string DescribeAction(ActionStep step) => step.Type switch
    {
        ActionType.SendKeys => $"发送按键: {step.Param1}",
        ActionType.ActivatePrevWindow => "激活前一个窗口",
        ActionType.MinimizeWindow => "最小化窗口",
        ActionType.MaximizeOrRestoreWindow => "最大化 / 还原窗口",
        ActionType.CloseWindow => "关闭窗口",
        ActionType.ToggleTopMost => "切换窗口置顶",
        ActionType.AdjustWindowOpacity => $"调节透明度 ({step.Param1})",
        ActionType.CenterResetWindow => string.IsNullOrWhiteSpace(step.Param1) ? "居中复位窗口 (75%)" : $"居中复位窗口 ({step.Param1})",
        ActionType.CopyWindowPath => "复制窗口进程路径",
        ActionType.ToggleAppMute => "静音 / 恢复当前应用",
        ActionType.SystemVolumeUp => "系统音量 +",
        ActionType.SystemVolumeDown => "系统音量 -",
        ActionType.SystemVolumeMute => "系统静音切换",
        ActionType.LaunchOrActivateApp => $"启动 / 唤出: {step.Param1}",
        ActionType.LaunchGamingBox => "打开 / 唤出小米游戏盒子",
        ActionType.ProcessToggleSuspend => "暂停 / 恢复进程",
        ActionType.ProcessRestart => "重启当前进程",
        ActionType.RunCommand => $"运行命令: {step.Param1} {step.Param2}".Trim(),
        ActionType.ShowOsdToast => $"OSD 提示: {step.Param1}",
        ActionType.Delay => $"延迟 {step.Param1} ms",
        _ => step.Type.ToString()
    };
}
