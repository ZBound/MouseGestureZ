using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MouseGestureZ.Models;
using MouseGestureZ.Native;

namespace MouseGestureZ.Services;

public sealed record WindowSnapshot(
    IntPtr Hwnd,
    IntPtr PointHwnd,
    uint ProcessId,
    string ProcessName,
    string ProcessPath,
    string ClassName,
    string PointClassName,
    string Title);

public sealed class WindowTrackerService : IDisposable
{
    private sealed record SavedWindowState(Win32Api.RECT NormalRect, bool WasMaximized);

    private readonly LogService _log;
    private readonly object _lock = new();
    private readonly List<IntPtr> _history = new();
    private readonly Win32Api.WinEventDelegate _eventDelegate;
    private IntPtr _hookHandle;
    private IntPtr _lastForeground;
    private static readonly object WindowOpLock = new();
    private static readonly ConcurrentDictionary<IntPtr, SavedWindowState> SavedPlacements = new();
    private static readonly ConcurrentDictionary<string, Regex?> RegexCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<uint, (string Path, bool HasGameModule)> ProcessGameModuleCache = new();
    private readonly uint _ownPid = (uint)Environment.ProcessId;

    // Upper bound for a cross-process question asked from inside the mouse hook. Normal answers take 1-10 ms.
    // Separate probes so a stalled Explorer network folder never blocks fullscreen game detection.
    private const int HookProbeTimeoutMs = 40;
    private static readonly TimeBoxedProbe ExplorerHitTestProbe = new("MGZ-Probe-MSAA");
    private static readonly TimeBoxedProbe GameModuleProbe = new("MGZ-Probe-Game");

    public WindowTrackerService(LogService log)
    {
        _log = log;
        _eventDelegate = OnWinEvent;
        SeedInitialHistory();
    }

    public void Start()
    {
        if (_hookHandle != IntPtr.Zero) return;
        _hookHandle = Win32Api.SetWinEventHook(
            Win32Api.EVENT_SYSTEM_FOREGROUND,
            Win32Api.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            _eventDelegate,
            0,
            0,
            Win32Api.WINEVENT_OUTOFCONTEXT | Win32Api.WINEVENT_SKIPOWNPROCESS);
        _lastForeground = Win32Api.GetForegroundWindow();
    }

    private void SeedInitialHistory()
    {
        var list = new List<IntPtr>();
        Win32Api.EnumWindows((hwnd, _) =>
        {
            if (IsActivationTarget(hwnd) && Win32Api.GetWindowRect(hwnd, out var rc) && rc.Width > 0 && rc.Height > 0)
            {
                list.Add(hwnd);
            }
            return true;
        }, IntPtr.Zero);

        // EnumWindows returns top-to-bottom Z-order; reverse so most recent is at end
        list.Reverse();
        lock (_lock)
        {
            _history.Clear();
            _history.AddRange(list);
        }
    }

    private void OnWinEvent(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (eventType != Win32Api.EVENT_SYSTEM_FOREGROUND || idObject != 0 || hwnd == IntPtr.Zero || hwnd == _lastForeground)
            return;

        IntPtr prev = _lastForeground;
        _lastForeground = hwnd;

        if (prev != IntPtr.Zero && IsActivationTarget(prev))
        {
            lock (_lock)
            {
                _history.RemoveAll(h => h == prev || !Win32Api.IsWindow(h));
                _history.Add(prev);
                if (_history.Count > 50) _history.RemoveAt(0);
            }
        }
    }

    public bool IsActivationTarget(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Win32Api.IsWindow(hwnd)) return false;
        Win32Api.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == _ownPid) return false;

        long style = Win32Api.GetWindowLongPtr(hwnd, Win32Api.GWL_STYLE);
        long exStyle = Win32Api.GetWindowLongPtr(hwnd, Win32Api.GWL_EXSTYLE);
        if ((style & Win32Api.WS_VISIBLE) == 0) return false;
        if ((style & Win32Api.WS_DISABLED) != 0) return false;
        if ((exStyle & Win32Api.WS_EX_TOOLWINDOW) != 0 && (exStyle & Win32Api.WS_EX_APPWINDOW) == 0) return false;

        // Exclude UWP cloaked windows (hidden virtual desktop / suspended store frames)
        if (Win32Api.DwmGetWindowAttribute(hwnd, Win32Api.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            return false;

        string cls = Win32Api.GetWindowClassName(hwnd);
        if (cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW" or "Windows.UI.Core.CoreWindow")
            return false;

        return true;
    }

    /// <summary>
    /// Detects the Win32/mpv (--no-title-bar) minimize/restore collapse anomaly where a normal window
    /// shrinks to SM_CXMIN x SM_CYMIN (e.g. 236x64 at 175% DPI) near the top-left corner.
    /// </summary>
    public static bool IsCollapsedRestoreRect(Win32Api.RECT current, Win32Api.RECT savedNormal)
    {
        if (savedNormal.Width < 300 || savedNormal.Height < 180)
            return false;
        if (current.Width <= 0 || current.Height <= 0)
            return true;

        bool tinyDimensions = current.Width <= 360 && current.Height <= 160;
        bool drasticallyShrunk = current.Width < savedNormal.Width * 0.45 && current.Height < savedNormal.Height * 0.45;
        return tinyDimensions && drasticallyShrunk;
    }

    private static void SaveValidPlacement(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Win32Api.IsWindow(hwnd) || Win32Api.IsIconic(hwnd))
            return;

        var wp = new Win32Api.WINDOWPLACEMENT { length = Marshal.SizeOf<Win32Api.WINDOWPLACEMENT>() };
        if (!Win32Api.GetWindowPlacement(hwnd, ref wp))
            return;

        var normal = wp.rcNormalPosition;
        if (normal.Width >= 300 && normal.Height >= 180)
        {
            if (SavedPlacements.Count > 64)
            {
                foreach (var key in SavedPlacements.Keys)
                {
                    if (!Win32Api.IsWindow(key))
                        SavedPlacements.TryRemove(key, out _);
                }
            }
            SavedPlacements[hwnd] = new SavedWindowState(normal, Win32Api.IsZoomed(hwnd));
        }
    }

    private void RecordWindowInHistory(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsActivationTarget(hwnd)) return;
        lock (_lock)
        {
            _history.RemoveAll(h => h == hwnd || !Win32Api.IsWindow(h));
            _history.Add(hwnd);
            if (_history.Count > 50) _history.RemoveAt(0);
        }
    }

    /// <summary>
    /// Minimizes a window cleanly while snapshotting its valid normal placement.
    /// Serialized with ActivateWindowSafely so right-down activation and minimize gestures never collide
    /// (which previously left mpv trapped at top-left 236x64), and guarded against hung windows.
    /// </summary>
    public void MinimizeWindowSafely(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Win32Api.IsWindow(hwnd)) return;

        lock (WindowOpLock)
        {
            if (!Win32Api.IsWindow(hwnd) || Win32Api.IsIconic(hwnd))
                return;

            SaveValidPlacement(hwnd);
            RecordWindowInHistory(hwnd);

            bool responsive = Win32Api.IsWindowResponsive(hwnd, 100);
            if (!responsive)
            {
                Win32Api.PostMessage(hwnd, Win32Api.WM_SYSCOMMAND, new IntPtr(Win32Api.SC_MINIMIZE), IntPtr.Zero);
                return;
            }

            IntPtr res = Win32Api.SendMessageTimeout(
                hwnd,
                Win32Api.WM_SYSCOMMAND,
                new IntPtr(Win32Api.SC_MINIMIZE),
                IntPtr.Zero,
                Win32Api.SMTO_ABORTIFHUNG,
                350,
                out _);

            if (res == IntPtr.Zero && !Win32Api.IsIconic(hwnd))
            {
                Win32Api.PostMessage(hwnd, Win32Api.WM_SYSCOMMAND, new IntPtr(Win32Api.SC_MINIMIZE), IntPtr.Zero);
                return;
            }

            // Guard: if a borderless/no-title-bar window (e.g. mpv) failed to enter iconic state and collapsed to top-left tiny rect, repair & retry cleanly
            if (!Win32Api.IsIconic(hwnd)
                && SavedPlacements.TryGetValue(hwnd, out var saved)
                && Win32Api.GetWindowRect(hwnd, out var afterRc)
                && IsCollapsedRestoreRect(afterRc, saved.NormalRect))
            {
                _log.Warn("Window", $"最小化过程中检测到窗口异常塌缩 ({afterRc.Width}x{afterRc.Height})，正在修复并重新最小化");
                RepairWindowPlacement(hwnd, saved, minimizeAfter: true);
            }
        }
    }

    public static void MaximizeOrRestoreSafely(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Win32Api.IsWindow(hwnd)) return;
        lock (WindowOpLock)
        {
            if (!Win32Api.IsWindow(hwnd)) return;
            SaveValidPlacement(hwnd);
            int cmd = Win32Api.IsZoomed(hwnd) ? Win32Api.SC_RESTORE : Win32Api.SC_MAXIMIZE;
            if (!Win32Api.IsWindowResponsive(hwnd, 100)
                || Win32Api.SendMessageTimeout(hwnd, Win32Api.WM_SYSCOMMAND, new IntPtr(cmd), IntPtr.Zero, Win32Api.SMTO_ABORTIFHUNG, 350, out _) == IntPtr.Zero)
            {
                Win32Api.PostMessage(hwnd, Win32Api.WM_SYSCOMMAND, new IntPtr(cmd), IntPtr.Zero);
            }
        }
    }

    private static void RepairWindowPlacement(IntPtr hwnd, SavedWindowState saved, bool minimizeAfter)
    {
        var wp = new Win32Api.WINDOWPLACEMENT { length = Marshal.SizeOf<Win32Api.WINDOWPLACEMENT>() };
        if (!Win32Api.GetWindowPlacement(hwnd, ref wp)) return;

        wp.rcNormalPosition = saved.NormalRect;
        wp.showCmd = minimizeAfter
            ? Win32Api.SW_SHOWMINIMIZED
            : (saved.WasMaximized ? Win32Api.SW_MAXIMIZE : Win32Api.SW_SHOWNORMAL);
        Win32Api.SetWindowPlacement(hwnd, ref wp);

        if (!minimizeAfter && !saved.WasMaximized)
        {
            Win32Api.SetWindowPos(
                hwnd,
                IntPtr.Zero,
                saved.NormalRect.Left,
                saved.NormalRect.Top,
                saved.NormalRect.Width,
                saved.NormalRect.Height,
                Win32Api.SWP_NOZORDER | Win32Api.SWP_NOACTIVATE);
        }
    }

    /// <summary>
    /// Activates the previously active window cleanly.
    /// Serialized, guarded against hung windows, and self-heals mpv's Win32 restore placement collapse.
    /// </summary>
    public bool ActivatePreviousWindow()
    {
        IntPtr currentFg = Win32Api.GetForegroundWindow();
        List<IntPtr> candidates;
        lock (_lock)
        {
            candidates = new List<IntPtr>(_history);
        }

        for (int i = candidates.Count - 1; i >= 0; i--)
        {
            IntPtr hPrev = candidates[i];
            if (hPrev == currentFg || !Win32Api.IsWindow(hPrev)) continue;
            if (!IsActivationTarget(hPrev)) continue;

            return ActivateWindowSafely(hPrev, CancellationToken.None, _log);
        }

        // Fallback: scan Z-order if history is exhausted
        IntPtr fallback = IntPtr.Zero;
        Win32Api.EnumWindows((hwnd, _) =>
        {
            if (hwnd != currentFg && IsActivationTarget(hwnd))
            {
                fallback = hwnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);

        return fallback != IntPtr.Zero && ActivateWindowSafely(fallback, CancellationToken.None, _log);
    }

    public static bool ActivateWindowSafely(IntPtr hwnd, CancellationToken ct = default, LogService? log = null)
    {
        if (ct.IsCancellationRequested || hwnd == IntPtr.Zero || !Win32Api.IsWindow(hwnd)) return false;

        bool wasIconic = false;
        SavedWindowState? saved = null;

        lock (WindowOpLock)
        {
            if (ct.IsCancellationRequested || !Win32Api.IsWindow(hwnd)) return false;

            // A window that does not answer must never be joined to other input queues below: AttachThreadInput would make
            // keyboard and mouse input of the foreground app wait for the hung one.
            bool responsive = Win32Api.IsWindowResponsive(hwnd, 100);

            wasIconic = Win32Api.IsIconic(hwnd);
            if (wasIconic)
            {
                // Pre-restore integrity check: if Windows/mpv corrupted rcNormalPosition while iconic, repair it BEFORE restoring
                if (SavedPlacements.TryGetValue(hwnd, out saved))
                {
                    var wp = new Win32Api.WINDOWPLACEMENT { length = Marshal.SizeOf<Win32Api.WINDOWPLACEMENT>() };
                    if (Win32Api.GetWindowPlacement(hwnd, ref wp) && IsCollapsedRestoreRect(wp.rcNormalPosition, saved.NormalRect))
                    {
                        wp.rcNormalPosition = saved.NormalRect;
                        wp.showCmd = Win32Api.SW_SHOWMINIMIZED;
                        Win32Api.SetWindowPlacement(hwnd, ref wp);
                        log?.Warn("Window", "检测到最小化窗口的还原坐标已损坏，已在还原前修复");
                    }
                }

                if (responsive)
                {
                    // Restore via synchronous WM_SYSCOMMAND(SC_RESTORE) on target UI thread (matches Taskbar click)
                    Win32Api.SendMessageTimeout(
                        hwnd,
                        Win32Api.WM_SYSCOMMAND,
                        new IntPtr(Win32Api.SC_RESTORE),
                        IntPtr.Zero,
                        Win32Api.SMTO_ABORTIFHUNG,
                        400,
                        out _);

                    if (Win32Api.IsIconic(hwnd))
                        Win32Api.ShowWindow(hwnd, Win32Api.SW_RESTORE);
                }
                else
                {
                    Win32Api.ShowWindowAsync(hwnd, Win32Api.SW_RESTORE);
                }
            }
            else
            {
                SaveValidPlacement(hwnd);
            }

            if (ct.IsCancellationRequested) return false;

            // 2. Direct SetForegroundWindow
            bool activated = Win32Api.SetForegroundWindow(hwnd);
            if (!activated)
            {
                // 3. Fallback: AttachThreadInput with current foreground thread (NO minimize/restore flicker!)
                IntPtr fg = Win32Api.GetForegroundWindow();
                if (responsive && (fg == IntPtr.Zero || Win32Api.IsWindowResponsive(fg, 100)))
                {
                    uint fgThread = fg != IntPtr.Zero ? Win32Api.GetWindowThreadProcessId(fg, out _) : 0;
                    uint curThread = Win32Api.GetCurrentThreadId();
                    uint targetThread = Win32Api.GetWindowThreadProcessId(hwnd, out _);

                    bool attachedFg = false;
                    bool attachedTarget = false;
                    try
                    {
                        if (fgThread != 0 && fgThread != curThread)
                            attachedFg = Win32Api.AttachThreadInput(curThread, fgThread, true);
                        if (targetThread != 0 && targetThread != curThread && targetThread != fgThread)
                            attachedTarget = Win32Api.AttachThreadInput(curThread, targetThread, true);

                        Win32Api.BringWindowToTop(hwnd);
                        Win32Api.SetForegroundWindow(hwnd);
                        activated = Win32Api.GetForegroundWindow() == hwnd;
                    }
                    finally
                    {
                        if (attachedTarget) Win32Api.AttachThreadInput(curThread, targetThread, false);
                        if (attachedFg) Win32Api.AttachThreadInput(curThread, fgThread, false);
                    }
                }
            }

            // Immediate post-restore collapse self-healing
            if (wasIconic && responsive && saved != null && !Win32Api.IsIconic(hwnd) && !Win32Api.IsZoomed(hwnd)
                && Win32Api.GetWindowRect(hwnd, out var restoredRc)
                && IsCollapsedRestoreRect(restoredRc, saved.NormalRect))
            {
                log?.Warn("Window", $"还原后检测到窗口异常塌缩 ({restoredRc.Width}x{restoredRc.Height})，已自动恢复原尺寸 ({saved.NormalRect.Width}x{saved.NormalRect.Height})");
                RepairWindowPlacement(hwnd, saved, minimizeAfter: false);
            }

            // Deferred 150ms verification for mpv's asynchronous vo_reconfig / w32_common resize
            if (wasIconic && responsive && saved != null)
            {
                var capturedSaved = saved;
                _ = Task.Run(async () =>
                {
                    await Task.Delay(150);
                    lock (WindowOpLock)
                    {
                        if (!Win32Api.IsWindow(hwnd) || Win32Api.IsIconic(hwnd) || Win32Api.IsZoomed(hwnd))
                            return;
                        if (Win32Api.GetWindowRect(hwnd, out var lateRc) && IsCollapsedRestoreRect(lateRc, capturedSaved.NormalRect))
                        {
                            log?.Warn("Window", $"延迟检测到窗口异常塌缩 ({lateRc.Width}x{lateRc.Height})，已自动恢复原尺寸 ({capturedSaved.NormalRect.Width}x{capturedSaved.NormalRect.Height})");
                            RepairWindowPlacement(hwnd, capturedSaved, minimizeAfter: false);
                        }
                    }
                });
            }

            return activated;
        }
    }

    public static WindowSnapshot CaptureAtPoint(Win32Api.POINT pt, bool useActiveAsTarget)
    {
        IntPtr pointHwnd = Win32Api.WindowFromPoint(pt);
        IntPtr rootHwnd = useActiveAsTarget
            ? Win32Api.GetForegroundWindow()
            : (pointHwnd != IntPtr.Zero ? Win32Api.GetAncestor(pointHwnd, Win32Api.GA_ROOT) : Win32Api.GetForegroundWindow());

        if (rootHwnd == IntPtr.Zero) rootHwnd = pointHwnd;

        Win32Api.GetWindowThreadProcessId(rootHwnd, out uint pid);
        string path = Win32Api.GetProcessImagePath(pid);
        string exe = string.IsNullOrEmpty(path) ? string.Empty : Path.GetFileName(path);
        string cls = Win32Api.GetWindowClassName(rootHwnd);
        string ptCls = Win32Api.GetWindowClassName(pointHwnd);
        string title = Win32Api.GetWindowTitle(rootHwnd);

        return new WindowSnapshot(rootHwnd, pointHwnd, pid, exe, path, cls, ptCls, title);
    }

    public static WindowSnapshot CaptureForeground()
    {
        IntPtr fg = Win32Api.GetForegroundWindow();
        Win32Api.GetWindowThreadProcessId(fg, out uint pid);
        string path = Win32Api.GetProcessImagePath(pid);
        string exe = string.IsNullOrEmpty(path) ? string.Empty : Path.GetFileName(path);
        return new WindowSnapshot(fg, fg, pid, exe, path, Win32Api.GetWindowClassName(fg), Win32Api.GetWindowClassName(fg), Win32Api.GetWindowTitle(fg));
    }

    public static bool IsMatch(TargetRule rule, WindowSnapshot win)
    {
        if (string.IsNullOrWhiteSpace(rule.Value)) return false;
        return rule.Kind switch
        {
            TargetMatchKind.ProcessName => string.Equals(win.ProcessName, rule.Value, StringComparison.OrdinalIgnoreCase),
            TargetMatchKind.WindowClass => string.Equals(win.ClassName, rule.Value, StringComparison.OrdinalIgnoreCase),
            TargetMatchKind.WindowTitleRegex => SafeRegexMatch(win.Title, rule.Value),
            _ => false
        };
    }

    public static bool IsIgnored(AppConfig cfg, WindowSnapshot win)
    {
        foreach (var rule in cfg.IgnoreTargets)
        {
            if (IsMatch(rule, win)) return true;
        }
        return false;
    }

    public static TargetGroup? FindMatchingGroup(AppConfig cfg, WindowSnapshot win)
    {
        foreach (var group in cfg.TargetGroups)
        {
            foreach (var rule in group.Rules)
            {
                if (IsMatch(rule, win)) return group;
            }
        }
        return null;
    }

    private static readonly HashSet<string> KnownNonGameProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        // System & Shell
        "explorer.exe", "SearchHost.exe", "ShellExperienceHost.exe", "StartMenuExperienceHost.exe",
        "TextInputHost.exe", "LockApp.exe", "Taskmgr.exe",
        // IM / Chat & Media lightboxes
        "64Gram.exe", "Telegram.exe", "AyuGram.exe", "Kotatogram.exe",
        "WeChat.exe", "Weixin.exe", "QQ.exe", "TIM.exe", "WXWork.exe", "DingTalk.exe", "Feishu.exe", "Discord.exe",
        // Video & Audio players
        "mpv.exe", "mpvnet.exe", "PotPlayerMini.exe", "PotPlayerMini64.exe", "vlc.exe",
        "mpc-hc.exe", "mpc-hc64.exe", "mpc-be.exe", "mpc-be64.exe", "tsukimi.exe", "cloudmusic.exe",
        // Image viewers & File managers & Screenshot/Pin tools
        "dopus.exe", "dopusrt.exe", "QuickLook.exe", "QuickView.exe", "Honeyview.exe", "BandiView.exe",
        "ImageGlass.exe", "FSViewer.exe", "i_view64.exe", "i_view32.exe", "xnviewmp.exe", "nomacs.exe",
        "PixPin.exe", "Snipaste.exe", "ShareX.exe", "flameshot.exe", "FSCapture.exe", "digiKam.exe",
        // Readers, Office, Editors, Terminals, Browsers
        "POWERPNT.EXE", "wpp.exe", "wps.exe", "SumatraPDF.exe", "Acrobat.exe", "FoxitPDFEditor.exe",
        "FoxitPDFReader.exe", "WindowsTerminal.exe", "Code.exe", "Obsidian.exe", "sublime_text.exe",
        "chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "vivaldi.exe", "opera.exe", "arc.exe", "zen.exe"
    };

    private static readonly HashSet<string> KnownNonGameClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "CabinetWClass", "ExploreWClass", "ApplicationFrameWindow", "Windows.UI.Core.CoreWindow",
        "WinUIDesktopWin32WindowClass", "TaskManagerWindow",
        "MozillaWindowClass", "mpv", "PotPlayer", "PotPlayer64", "MediaPlayerClassicW",
        "TXGuiFoundation", "WeChatMainWndForPC", "ImagePreviewWnd", "Weixin",
        "gdkWindowToplevel", "wxWindowNR", "WRY_WINDOW",
        "SUMATRA_PDF_FRAME", "PPTFrameClass", "screenClass", "CASCADIA_HOSTING_WINDOW_CLASS"
    };

    private static readonly HashSet<string> KnownGameEngineClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "UnityWndClass", "UnrealWindow", "LaunchUnrealUWindowsClient", "CryENGINE",
        "GLFW30", "SDL_app", "Valve001", "RiotWindowClass", "Direct3DWindowClass",
        "W2ViewportClass", "RGSS Player", "TVPMainWindow", "BGI - Main window",
        "sgaWindow", "AliceRunWindowClass", "Sys40WindowClass", "Godot_Engine",
        "Warcraft III", "GxWindowClass", "GxWindowClassD3d", "GxWindowClassOpenGl"
    };

    private static readonly HashSet<string> GameRuntimeDlls = new(StringComparer.OrdinalIgnoreCase)
    {
        "d3d12.dll", "d3d9.dll", "vulkan-1.dll",
        "xinput1_4.dll", "xinput1_3.dll", "xinput9_1_0.dll", "dinput8.dll",
        "UnityPlayer.dll", "GameAssembly.dll",
        "steam_api.dll", "steam_api64.dll", "EOSSDK-Win64-Shipping.dll",
        "nvngx_dlss.dll", "amd_ags_x64.dll",
        "fmod.dll", "fmod64.dll", "fmodstudio.dll",
        "PhysX3_x64.dll", "PhysX_64.dll", "bink2w64.dll", "libScePad.dll"
    };

    public static bool IsKnownNonGameWindow(string className, string processName)
    {
        if (!string.IsNullOrEmpty(processName) && KnownNonGameProcesses.Contains(processName))
            return true;

        if (string.IsNullOrEmpty(className)) return false;
        if (KnownNonGameClasses.Contains(className)) return true;

        // Standard desktop UI frameworks are never fullscreen 3D games (Qt5/Qt6 = 64Gram/Telegram/VLC/PixPin/Snipaste/WeChat4, Chromium/Electron, WPF, WinForms, DOpus)
        if (className.StartsWith("Qt5", StringComparison.OrdinalIgnoreCase)
            || className.StartsWith("Qt6", StringComparison.OrdinalIgnoreCase)
            || className.StartsWith("Chrome_WidgetWin_", StringComparison.OrdinalIgnoreCase)
            || className.StartsWith("HwndWrapper[", StringComparison.OrdinalIgnoreCase)
            || className.StartsWith("WindowsForms10.", StringComparison.OrdinalIgnoreCase)
            || className.StartsWith("dopus.", StringComparison.OrdinalIgnoreCase)
            || className.StartsWith("WeChat", StringComparison.OrdinalIgnoreCase)
            || className.StartsWith("PotPlayer", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return false;
    }

    public static bool IsKnownGameWindowClass(string className)
    {
        if (string.IsNullOrEmpty(className)) return false;
        if (KnownGameEngineClasses.Contains(className)) return true;
        return className.StartsWith("GxWindowClass", StringComparison.OrdinalIgnoreCase)
            || className.StartsWith("RenPy", StringComparison.OrdinalIgnoreCase)
            || className.StartsWith("KiriKiri", StringComparison.OrdinalIgnoreCase);
    }

    public static bool HasGameRuntimeModule(IEnumerable<string> moduleNames)
    {
        foreach (string mod in moduleNames)
        {
            if (GameRuntimeDlls.Contains(mod))
                return true;
            if (mod.StartsWith("oo2core_", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static bool EvaluateBorderlessFullscreenGame(
        string className,
        string processName,
        long style,
        long exStyle,
        bool coversEntireMonitor,
        bool hasOwner,
        bool isD3dExclusiveForeground,
        bool isCursorClipped,
        bool hasGameRuntimeModule)
    {
        if (IsKnownNonGameWindow(className, processName))
            return false;

        if (isD3dExclusiveForeground)
            return true;

        if (!coversEntireMonitor)
            return false;

        const long WS_CAPTION = 0x00C00000L;
        const long WS_THICKFRAME = 0x00040000L;
        if ((style & (WS_CAPTION | WS_THICKFRAME)) != 0)
            return false;

        // Translucent/DComp/overlay/toolwindow/owned popups (e.g. 64Gram media viewer, image lightboxes) are NOT games
        const long NonGameOverlayExMask = Win32Api.WS_EX_LAYERED | Win32Api.WS_EX_NOREDIRECTIONBITMAP | Win32Api.WS_EX_TOOLWINDOW | Win32Api.WS_EX_NOACTIVATE;
        if (hasOwner || (exStyle & NonGameOverlayExMask) != 0)
            return false;

        // Require positive game signal so unknown borderless desktop apps are never falsely blocked
        return IsKnownGameWindowClass(className) || hasGameRuntimeModule || isCursorClipped;
    }

    public static bool IsFullscreenGameWindow(WindowSnapshot win)
    {
        if (win.Hwnd == IntPtr.Zero) return false;
        if (IsKnownNonGameWindow(win.ClassName, win.ProcessName))
            return false;

        bool isForeground = Win32Api.GetForegroundWindow() == win.Hwnd;
        bool isD3dExclusive = isForeground
            && Win32Api.SHQueryUserNotificationState(out int state) == 0
            && state == 3;
        if (isD3dExclusive)
            return true;

        if (!Win32Api.GetWindowRect(win.Hwnd, out var rc)) return false;
        IntPtr hMon = Win32Api.MonitorFromWindow(win.Hwnd, Win32Api.MONITOR_DEFAULTTONEAREST);
        var mi = new Win32Api.MONITORINFO { cbSize = Marshal.SizeOf<Win32Api.MONITORINFO>() };
        if (!Win32Api.GetMonitorInfo(hMon, ref mi)) return false;

        bool coversEntireMonitor = rc.Left <= mi.rcMonitor.Left && rc.Top <= mi.rcMonitor.Top
            && rc.Right >= mi.rcMonitor.Right && rc.Bottom >= mi.rcMonitor.Bottom;
        if (!coversEntireMonitor) return false;

        long style = Win32Api.GetWindowLongPtr(win.Hwnd, Win32Api.GWL_STYLE);
        long exStyle = Win32Api.GetWindowLongPtr(win.Hwnd, Win32Api.GWL_EXSTYLE);
        bool hasOwner = Win32Api.GetWindow(win.Hwnd, Win32Api.GW_OWNER) != IntPtr.Zero;

        const long WS_CAPTION = 0x00C00000L;
        const long WS_THICKFRAME = 0x00040000L;
        const long NonGameOverlayExMask = Win32Api.WS_EX_LAYERED | Win32Api.WS_EX_NOREDIRECTIONBITMAP | Win32Api.WS_EX_TOOLWINDOW | Win32Api.WS_EX_NOACTIVATE;
        if ((style & (WS_CAPTION | WS_THICKFRAME)) != 0 || hasOwner || (exStyle & NonGameOverlayExMask) != 0)
            return false;

        if (IsKnownGameWindowClass(win.ClassName))
            return true;

        bool isClipped = isForeground && IsCursorClippedInside(mi.rcMonitor);
        bool hasGameModule = CheckProcessHasGameModuleCached(win.ProcessId, win.ProcessPath);
        return EvaluateBorderlessFullscreenGame(
            win.ClassName, win.ProcessName, style, exStyle,
            coversEntireMonitor, hasOwner, false, isClipped, hasGameModule);
    }

    private static bool IsCursorClippedInside(Win32Api.RECT monitorRect)
    {
        if (!Win32Api.GetClipCursor(out var clip)) return false;
        int vWidth = Win32Api.GetSystemMetrics(Win32Api.SM_CXVIRTUALSCREEN);
        int vHeight = Win32Api.GetSystemMetrics(Win32Api.SM_CYVIRTUALSCREEN);
        if (clip.Width <= 0 || clip.Height <= 0 || vWidth <= 0 || vHeight <= 0) return false;
        // Clipped if strictly smaller than the virtual desktop OR tightly confined to the single monitor
        bool strictlySmaller = clip.Width < vWidth || clip.Height < vHeight;
        bool insideMonitor = clip.Left >= monitorRect.Left - 2 && clip.Top >= monitorRect.Top - 2
            && clip.Right <= monitorRect.Right + 2 && clip.Bottom <= monitorRect.Bottom + 2;
        return strictlySmaller && insideMonitor && (clip.Width < monitorRect.Width || clip.Height < monitorRect.Height || vWidth > monitorRect.Width);
    }

    private static bool CheckProcessHasGameModuleCached(uint pid, string processPath)
    {
        if (pid == 0) return false;
        if (ProcessGameModuleCache.TryGetValue(pid, out var cached)
            && string.Equals(cached.Path, processPath, StringComparison.OrdinalIgnoreCase))
        {
            return cached.HasGameModule;
        }

        // A module snapshot of a large game can take 100 ms+. If it misses the deadline, this one click is treated as
        // "not a game" and the finished result is already cached for the next one.
        return GameModuleProbe.TryRun(() =>
        {
            if (ProcessGameModuleCache.Count > 64)
                ProcessGameModuleCache.Clear();

            bool detected = QueryProcessHasGameModule(pid, processPath);
            ProcessGameModuleCache[pid] = (processPath, detected);
            return detected;
        }, HookProbeTimeoutMs, out bool result) && result;
    }

    private static bool QueryProcessHasGameModule(uint pid, string processPath)
    {
        IntPtr snap = Win32Api.CreateToolhelp32Snapshot(Win32Api.TH32CS_SNAPMODULE | Win32Api.TH32CS_SNAPMODULE32, pid);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1))
        {
            const int ERROR_ACCESS_DENIED = 5;
            int err = Marshal.GetLastWin32Error();
            // When running elevated, ERROR_ACCESS_DENIED on an opaque borderless non-system non-UI-framework process
            // indicates kernel game anti-cheat protection (EAC / BattlEye / ACE / Vanguard / mhyprot).
            if (err == ERROR_ACCESS_DENIED
                && StartupService.IsRunningAsAdministrator()
                && !string.IsNullOrEmpty(processPath)
                && !processPath.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return false;
        }

        try
        {
            var entry = new Win32Api.MODULEENTRY32W { dwSize = (uint)Marshal.SizeOf<Win32Api.MODULEENTRY32W>() };
            if (!Win32Api.Module32FirstW(snap, ref entry)) return false;
            do
            {
                string mod = entry.szModule;
                if (!string.IsNullOrEmpty(mod)
                    && (GameRuntimeDlls.Contains(mod) || mod.StartsWith("oo2core_", StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            } while (Win32Api.Module32NextW(snap, ref entry));
            return false;
        }
        finally
        {
            Win32Api.CloseHandle(snap);
        }
    }

    /// <summary>
    /// Checks whether the mouse pointer is currently hovering over an item/icon in File Explorer or Desktop,
    /// replicating MouseGestureZ's MG_TreeListHitTest() so right-click/right-drag on files is never hijacked.
    /// </summary>
    public static bool IsOverExplorerOrDesktopIcon(Win32Api.POINT pt, WindowSnapshot win)
    {
        bool isExplorerSurface = win.ClassName is "CabinetWClass" or "ExploreWClass" or "Progman" or "WorkerW";
        if (!isExplorerSurface) return false;

        // Only inspect list/tree surfaces
        bool isListSurface = win.PointClassName is "SysListView32" or "SysTreeView32" or "DirectUIHWND" or "UIItemsView";
        if (!isListSurface) return false;

        // MSAA has no timeout of its own: a folder that is still loading, or a sleeping network drive, can hold the call
        // for hundreds of milliseconds, with the cursor frozen all that time. It also cannot be called reliably from the
        // hook callback itself (COM rejects outgoing calls there), so it runs on the probe thread with a deadline.
        IntPtr pointHwnd = win.PointHwnd;
        return ExplorerHitTestProbe.TryRun(() => HitTestListItem(pt, pointHwnd), HookProbeTimeoutMs, out bool over) && over;
    }

    private static bool HitTestListItem(Win32Api.POINT pt, IntPtr pointHwnd)
    {
        if (!Win32Api.IsWindowResponsive(pointHwnd, 20)) return false;
        if (Win32Api.AccessibleObjectFromPoint(pt, out object? accObj, out object? childId) != 0 || accObj == null)
            return false;

        try
        {
            if (accObj is not IAccessible acc || acc.get_accRole(childId ?? 0, out object? roleObj) != 0)
                return false;

            // ROLE_SYSTEM_LISTITEM (0x22), ROLE_SYSTEM_OUTLINEITEM (0x24), ROLE_SYSTEM_TEXT (0x2A), ROLE_SYSTEM_GRAPHIC (0x28)
            return roleObj is int role && role is 0x22 or 0x24 or 0x2A or 0x28;
        }
        finally
        {
            if (Marshal.IsComObject(accObj)) Marshal.ReleaseComObject(accObj);
        }
    }

    /// <summary>Desktop and taskbar windows: closing, minimizing or fading them acts on the shell itself, not on an app.</summary>
    public static bool IsShellSurface(string className) =>
        className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";

    public static bool IsOverTaskbar(Win32Api.POINT pt, out bool isEmptyArea)
    {
        isEmptyArea = false;
        IntPtr ptHwnd = Win32Api.WindowFromPoint(pt);
        if (ptHwnd == IntPtr.Zero) return false;

        IntPtr root = Win32Api.GetAncestor(ptHwnd, Win32Api.GA_ROOT);
        string rootCls = Win32Api.GetWindowClassName(root);
        if (rootCls is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd"))
            return false;

        string ptCls = Win32Api.GetWindowClassName(ptHwnd);
        // Matches 浏览器恢复与游戏盒子.ahk empty-taskbar heuristic for Win10 & Win11
        isEmptyArea = ptHwnd == root
            || ptCls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
                or "Windows.UI.Composition.DesktopWindowContentBridge"
                or "ReBarWindow32"
                or "MSTaskSwWClass";
        return true;
    }

    private static bool SafeRegexMatch(string input, string pattern)
    {
        try
        {
            var regex = RegexCache.GetOrAdd(pattern, p =>
            {
                try { return new Regex(p, RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromMilliseconds(50)); }
                catch { return null; }
            });
            return regex != null && regex.IsMatch(input);
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_hookHandle != IntPtr.Zero)
        {
            Win32Api.UnhookWinEvent(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
    }
}
