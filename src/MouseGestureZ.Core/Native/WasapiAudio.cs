using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace MouseGestureZ.Native;

/// <summary>
/// Windows Core Audio (WASAPI) per-application audio session mute controller.
/// Compatible with Windows 10 & Windows 11, including UWP/Store apps (ApplicationFrameHost)
/// and multi-process browsers (Chrome/Edge/Firefox).
/// </summary>
internal static class WasapiAudio
{
    private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IID_IAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int NotImpl1();
        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppDevice);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        int NotImpl1();
        int NotImpl2();
        [PreserveSig]
        int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig]
        int GetCount(out int SessionCount);
        [PreserveSig]
        int GetSession(int SessionCount, out IAudioSessionControl Session);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl
    {
        int NotImpl1();
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        // IAudioSessionControl methods (9 vtable entries)
        int GetState(out int pRetVal);
        int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        int GetGroupingParam(out Guid pRetVal);
        int SetGroupingParam(ref Guid Override, ref Guid EventContext);
        int RegisterAudioSessionNotification(IntPtr NewNotifications);
        int UnregisterAudioSessionNotification(IntPtr NewNotifications);

        // IAudioSessionControl2 methods
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int GetProcessId(out uint pRetVal);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference(bool optOut);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float fLevel, ref Guid EventContext);
        [PreserveSig] int GetMasterVolume(out float pfLevel);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid EventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    public sealed record MuteResult(bool Success, bool HasSession, bool IsMuted, string AppDisplayName, string Message);

    public static MuteResult ToggleWindowMute(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return new MuteResult(false, false, false, "当前应用", "没有活动窗口");

        uint targetPid = GetEffectiveWindowPid(hwnd);
        string exePath = Win32Api.GetProcessImagePath(targetPid);
        string exeName = string.IsNullOrEmpty(exePath) ? string.Empty : Path.GetFileName(exePath);
        string displayName = string.IsNullOrEmpty(exeName) ? "当前应用" : Path.GetFileNameWithoutExtension(exeName);

        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioSessionManager2? mgr = null;
        IAudioSessionEnumerator? sessionEnum = null;

        var exactList = new List<(ISimpleAudioVolume vol, bool muted)>();
        var sameNameList = new List<(ISimpleAudioVolume vol, bool muted)>();

        try
        {
            Type? enumType = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator);
            if (enumType == null)
                return new MuteResult(false, false, false, displayName, "无法初始化音频组件");

            enumerator = (IMMDeviceEnumerator?)Activator.CreateInstance(enumType);
            if (enumerator == null || enumerator.GetDefaultAudioEndpoint(0, 0, out device) != 0 || device == null)
                return new MuteResult(false, false, false, displayName, "未找到默认音频设备");

            Guid iid = IID_IAudioSessionManager2;
            if (device.Activate(ref iid, 0x17, IntPtr.Zero, out object mgrObj) != 0 || mgrObj is not IAudioSessionManager2 manager)
                return new MuteResult(false, false, false, displayName, "无法获取音频会话管理器");
            mgr = manager;

            if (mgr.GetSessionEnumerator(out sessionEnum) != 0 || sessionEnum == null)
                return new MuteResult(false, false, false, displayName, "无法枚举音频会话");

            sessionEnum.GetCount(out int count);
            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl? ctrl = null;
                try
                {
                    if (sessionEnum.GetSession(i, out ctrl) != 0 || ctrl == null) continue;
                    if (ctrl is not IAudioSessionControl2 ctrl2) continue;

                    if (ctrl2.GetProcessId(out uint sessPid) != 0 || sessPid == 0) continue;

                    int matchType = 0;
                    if (sessPid == targetPid)
                    {
                        matchType = 1;
                    }
                    else if (!string.IsNullOrEmpty(exeName))
                    {
                        string sessExe = Path.GetFileName(Win32Api.GetProcessImagePath(sessPid));
                        if (string.Equals(sessExe, exeName, StringComparison.OrdinalIgnoreCase))
                            matchType = 2;
                    }

                    if (matchType > 0 && ctrl is ISimpleAudioVolume vol)
                    {
                        if (vol.GetMute(out bool muted) == 0)
                        {
                            if (matchType == 1) exactList.Add((vol, muted));
                            else sameNameList.Add((vol, muted));
                            ctrl = null; // Ownership transferred
                        }
                    }
                }
                finally
                {
                    if (ctrl != null) Marshal.ReleaseComObject(ctrl);
                }
            }

            var chosen = exactList.Count > 0 ? exactList : sameNameList;
            if (chosen.Count == 0)
                return new MuteResult(false, false, false, displayName, $"{displayName} 当前没有声音会话");

            bool anyUnmuted = false;
            foreach (var item in chosen)
            {
                if (!item.muted) { anyUnmuted = true; break; }
            }

            bool newMute = anyUnmuted;
            Guid ctx = Guid.Empty;
            bool failed = false;
            foreach (var item in chosen)
            {
                if (item.vol.SetMute(newMute, ref ctx) != 0) failed = true;
            }

            if (failed)
                return new MuteResult(false, true, newMute, displayName, "静音操作失败");

            return new MuteResult(true, true, newMute, displayName, newMute ? $"已静音：{displayName}" : $"已恢复：{displayName}");
        }
        catch (Exception ex)
        {
            return new MuteResult(false, false, false, displayName, $"静音失败：{ex.Message}");
        }
        finally
        {
            foreach (var item in exactList) Marshal.ReleaseComObject(item.vol);
            foreach (var item in sameNameList) Marshal.ReleaseComObject(item.vol);
            if (sessionEnum != null) Marshal.ReleaseComObject(sessionEnum);
            if (mgr != null) Marshal.ReleaseComObject(mgr);
            if (device != null) Marshal.ReleaseComObject(device);
            if (enumerator != null) Marshal.ReleaseComObject(enumerator);
        }
    }

    public static uint GetEffectiveWindowPid(IntPtr hwnd)
    {
        Win32Api.GetWindowThreadProcessId(hwnd, out uint pid);
        string exe = Path.GetFileName(Win32Api.GetProcessImagePath(pid));
        if (string.Equals(exe, "ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            uint found = 0;
            Win32Api.EnumChildWindows(hwnd, (child, _) =>
            {
                Win32Api.GetWindowThreadProcessId(child, out uint cPid);
                if (cPid != 0 && cPid != pid)
                {
                    found = cPid;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            if (found != 0) return found;
        }
        return pid;
    }
}
