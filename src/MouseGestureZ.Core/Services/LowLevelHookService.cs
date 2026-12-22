using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using MouseGestureZ.Native;

namespace MouseGestureZ.Services;

public sealed class LowLevelHookService : IDisposable
{
    private readonly LogService _log;
    private readonly Win32Api.LowLevelProc _mouseProc;
    private readonly Win32Api.LowLevelProc _keyboardProc;
    private IntPtr _mouseHook;
    private IntPtr _keyboardHook;

    public Func<int, Win32Api.MSLLHOOKSTRUCT, bool>? OnMouseEvent { get; set; }
    public Func<int, Win32Api.KBDLLHOOKSTRUCT, bool>? OnKeyboardEvent { get; set; }

    public LowLevelHookService(LogService log)
    {
        _log = log;
        _mouseProc = MouseHookCallback;
        _keyboardProc = KeyboardHookCallback;
    }

    public void Start()
    {
        if (_mouseHook != IntPtr.Zero && _keyboardHook != IntPtr.Zero) return;

        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        IntPtr hMod = Win32Api.GetModuleHandle(curModule?.ModuleName);

        if (_mouseHook == IntPtr.Zero)
        {
            _mouseHook = Win32Api.SetWindowsHookEx(Win32Api.WH_MOUSE_LL, _mouseProc, hMod, 0);
            if (_mouseHook == IntPtr.Zero)
                _log.Error("Hook", $"安装鼠标钩子失败 (Win32={Marshal.GetLastWin32Error()})");
            else
                _log.Info("Hook", "全局鼠标低级钩子已启动");
        }

        if (_keyboardHook == IntPtr.Zero)
        {
            _keyboardHook = Win32Api.SetWindowsHookEx(Win32Api.WH_KEYBOARD_LL, _keyboardProc, hMod, 0);
            if (_keyboardHook == IntPtr.Zero)
                _log.Error("Hook", $"安装键盘钩子失败 (Win32={Marshal.GetLastWin32Error()})");
            else
                _log.Info("Hook", "全局键盘低级钩子已启动");
        }
    }

    /// <summary>Cleanly tears down and reinstalls low-level hooks (used after sleep/resume or session unlock).</summary>
    public void Reinstall()
    {
        StopHooks();
        Start();
    }

    private unsafe IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && OnMouseEvent != null && lParam != IntPtr.Zero)
        {
            // Zero-allocation direct struct dereference (avoids Marshal.PtrToStructure boxing at 1000Hz!)
            Win32Api.MSLLHOOKSTRUCT data = *(Win32Api.MSLLHOOKSTRUCT*)lParam;
            if (data.dwExtraInfo != Win32Api.InjectedTag)
            {
                try
                {
                    if (OnMouseEvent(wParam.ToInt32(), data))
                        return new IntPtr(1);
                }
                catch (Exception ex)
                {
                    _log.Error("Hook", $"鼠标回调异常: {ex.Message}");
                }
            }
        }
        return Win32Api.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private unsafe IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && OnKeyboardEvent != null && lParam != IntPtr.Zero)
        {
            Win32Api.KBDLLHOOKSTRUCT data = *(Win32Api.KBDLLHOOKSTRUCT*)lParam;
            if (data.dwExtraInfo != Win32Api.InjectedTag)
            {
                try
                {
                    if (OnKeyboardEvent(wParam.ToInt32(), data))
                        return new IntPtr(1);
                }
                catch (Exception ex)
                {
                    _log.Error("Hook", $"键盘回调异常: {ex.Message}");
                }
            }
        }
        return Win32Api.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    private void StopHooks()
    {
        if (_mouseHook != IntPtr.Zero)
        {
            Win32Api.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
        if (_keyboardHook != IntPtr.Zero)
        {
            Win32Api.UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = IntPtr.Zero;
        }
    }

    public void Dispose() => StopHooks();
}
