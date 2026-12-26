using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using MouseGestureZ.Native;

namespace MouseGestureZ.Services;

/// <summary>
/// Launches external applications at standard (medium) user integrity when the daemon runs elevated,
/// preventing accidental admin inheritance (which breaks drag-and-drop via UIPI and widens privilege boundaries).
/// </summary>
public static class ProcessLauncher
{
    private const uint TOKEN_DUPLICATE = 0x0002;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint TOKEN_ASSIGN_PRIMARY = 0x0001;
    private const uint TOKEN_ADJUST_DEFAULT = 0x0080;
    private const uint TOKEN_ADJUST_SESSIONID = 0x0100;
    private const uint MAXIMUM_ALLOWED = 0x02000000;
    private const int SecurityImpersonation = 2;
    private const int TokenPrimary = 1;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const uint CREATE_NO_WINDOW = 0x08000000;
    private const uint STARTF_USESHOWWINDOW = 0x00000001;
    private const short SW_HIDE = 0;
    private const short SW_SHOWNORMAL = 1;
    private const int TokenElevation = 20;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFOW
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize;
        public int dwXCountChars, dwYCountChars;
        public int dwFillAttribute;
        public uint dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public uint dwProcessId;
        public uint dwThreadId;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateTokenEx(
        IntPtr hExistingToken, uint dwDesiredAccess, IntPtr lpTokenAttributes,
        int ImpersonationLevel, int TokenType, out IntPtr phNewToken);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessWithTokenW(
        IntPtr hToken, uint dwLogonFlags, string? lpApplicationName, string? lpCommandLine,
        uint dwCreationFlags, IntPtr lpEnvironment, string? lpCurrentDirectory,
        ref STARTUPINFOW lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(
        IntPtr TokenHandle, int TokenInformationClass, out uint TokenInformation,
        uint TokenInformationLength, out uint ReturnLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint SearchPathW(
        string? lpPath, string lpFileName, string? lpExtension,
        uint nBufferLength, StringBuilder lpBuffer, out IntPtr lpFilePart);

    public static bool IsProcessElevated(uint pid)
    {
        if (pid == 0) return false;
        IntPtr hProc = Win32Api.OpenProcess(Win32Api.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero) return false;
        try
        {
            if (!OpenProcessToken(hProc, TOKEN_QUERY, out IntPtr hTok)) return false;
            try
            {
                return GetTokenInformation(hTok, TokenElevation, out uint elevated, sizeof(uint), out _) && elevated != 0;
            }
            finally
            {
                Win32Api.CloseHandle(hTok);
            }
        }
        finally
        {
            Win32Api.CloseHandle(hProc);
        }
    }

    /// <summary>
    /// Starts a process, automatically dropping to the desktop shell's standard-user token when the current
    /// process is elevated. Falls back to normal Process.Start if not elevated or if token launch is unsupported.
    /// </summary>
    public static void Start(
        string fileName,
        string arguments,
        string? workingDirectory,
        bool hidden,
        bool useShellExecute,
        IReadOnlyDictionary<string, string>? extraEnv = null,
        bool preserveElevation = false)
    {
        if (StartupService.IsRunningAsAdministrator() && !preserveElevation)
        {
            if (TryStartDeElevated(fileName, arguments, workingDirectory, hidden, useShellExecute, extraEnv))
                return;
        }

        var psi = new ProcessStartInfo(fileName, arguments)
        {
            UseShellExecute = useShellExecute && (extraEnv == null || extraEnv.Count == 0),
            CreateNoWindow = hidden,
            WindowStyle = hidden ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal
        };
        if (!string.IsNullOrEmpty(workingDirectory))
            psi.WorkingDirectory = workingDirectory;

        if (!psi.UseShellExecute && extraEnv != null)
        {
            foreach (var (k, v) in extraEnv)
                psi.Environment[k] = v;
        }

        Process.Start(psi);
    }

    private static bool TryStartDeElevated(
        string fileName,
        string arguments,
        string? workingDirectory,
        bool hidden,
        bool useShellExecute,
        IReadOnlyDictionary<string, string>? extraEnv)
    {
        string? resolvedExe = ResolveExecutablePath(fileName);
        string appName;
        string cmdLine;

        if (resolvedExe != null)
        {
            appName = resolvedExe;
            cmdLine = string.IsNullOrWhiteSpace(arguments)
                ? $"\"{resolvedExe}\""
                : $"\"{resolvedExe}\" {arguments}";
        }
        else if (useShellExecute && string.IsNullOrWhiteSpace(arguments) && !fileName.Contains('"'))
        {
            // Non-executable target (folder, document, URL): delegate to standard-user explorer.exe
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            if (!File.Exists(explorer)) return false;
            appName = explorer;
            cmdLine = $"\"{explorer}\" \"{fileName}\"";
        }
        else
        {
            return false;
        }

        IntPtr shellWnd = Win32Api.GetShellWindow();
        if (shellWnd == IntPtr.Zero) return false;
        Win32Api.GetWindowThreadProcessId(shellWnd, out uint shellPid);
        if (shellPid == 0) return false;

        IntPtr hShellProc = Win32Api.OpenProcess(Win32Api.PROCESS_QUERY_INFORMATION, false, shellPid);
        if (hShellProc == IntPtr.Zero) return false;

        IntPtr hShellToken = IntPtr.Zero;
        IntPtr hPrimaryToken = IntPtr.Zero;
        IntPtr envBlock = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(hShellProc, TOKEN_DUPLICATE, out hShellToken))
                return false;

            const uint dupRights = TOKEN_ASSIGN_PRIMARY | TOKEN_DUPLICATE | TOKEN_QUERY | TOKEN_ADJUST_DEFAULT | TOKEN_ADJUST_SESSIONID;
            if (!DuplicateTokenEx(hShellToken, dupRights, IntPtr.Zero, SecurityImpersonation, TokenPrimary, out hPrimaryToken))
            {
                if (!DuplicateTokenEx(hShellToken, MAXIMUM_ALLOWED, IntPtr.Zero, SecurityImpersonation, TokenPrimary, out hPrimaryToken))
                    return false;
            }

            uint flags = 0;
            if (hidden) flags |= CREATE_NO_WINDOW;
            if (extraEnv != null && extraEnv.Count > 0)
            {
                envBlock = BuildUnicodeEnvironmentBlock(extraEnv);
                flags |= CREATE_UNICODE_ENVIRONMENT;
            }

            var si = new STARTUPINFOW
            {
                cb = Marshal.SizeOf<STARTUPINFOW>(),
                dwFlags = STARTF_USESHOWWINDOW,
                wShowWindow = hidden ? SW_HIDE : SW_SHOWNORMAL
            };

            string? cwd = !string.IsNullOrEmpty(workingDirectory) && Directory.Exists(workingDirectory)
                ? workingDirectory
                : Path.GetDirectoryName(appName);

            bool ok = CreateProcessWithTokenW(
                hPrimaryToken, 0, appName, cmdLine, flags, envBlock, cwd, ref si, out var pi);
            if (!ok) return false;

            if (pi.hThread != IntPtr.Zero) Win32Api.CloseHandle(pi.hThread);
            if (pi.hProcess != IntPtr.Zero) Win32Api.CloseHandle(pi.hProcess);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (envBlock != IntPtr.Zero) Marshal.FreeHGlobal(envBlock);
            if (hPrimaryToken != IntPtr.Zero) Win32Api.CloseHandle(hPrimaryToken);
            if (hShellToken != IntPtr.Zero) Win32Api.CloseHandle(hShellToken);
            Win32Api.CloseHandle(hShellProc);
        }
    }

    private static string? ResolveExecutablePath(string fileName)
    {
        string cleaned = fileName.Trim().Trim('"');
        if (string.IsNullOrEmpty(cleaned)) return null;

        try
        {
            if (Path.IsPathRooted(cleaned) && File.Exists(cleaned))
            {
                string ext = Path.GetExtension(cleaned);
                if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)
                    || ext.Equals(".com", StringComparison.OrdinalIgnoreCase))
                    return cleaned;
                return null;
            }

            var sb = new StringBuilder(1024);
            uint len = SearchPathW(null, cleaned, ".exe", (uint)sb.Capacity, sb, out _);
            if (len > 0 && len < sb.Capacity)
            {
                string found = sb.ToString(0, (int)len);
                if (found.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    || found.EndsWith(".com", StringComparison.OrdinalIgnoreCase))
                    return found;
            }
        }
        catch { }
        return null;
    }

    private static IntPtr BuildUnicodeEnvironmentBlock(IReadOnlyDictionary<string, string> extraEnv)
    {
        var merged = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string k && entry.Value is string v)
                merged[k] = v;
        }
        foreach (var (k, v) in extraEnv)
            merged[k] = v ?? string.Empty;

        var sb = new StringBuilder();
        foreach (var (k, v) in merged)
        {
            sb.Append(k).Append('=').Append(v.Replace("\0", string.Empty)).Append('\0');
        }
        sb.Append('\0');

        byte[] bytes = Encoding.Unicode.GetBytes(sb.ToString());
        IntPtr ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return ptr;
    }
}
