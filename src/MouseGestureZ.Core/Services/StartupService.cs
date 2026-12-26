using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using Microsoft.Win32;

namespace MouseGestureZ.Services;

public sealed class StartupService
{
    private const string TaskName = "MouseGestureZ_AutoStart";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "MouseGestureZ";

    private readonly LogService _log;

    public StartupService(LogService log)
    {
        _log = log;
    }

    public static bool IsRunningAsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static string GetExecutablePath()
    {
        string daemonBeside = Path.Combine(AppContext.BaseDirectory, "MouseGestureZ.exe");
        if (File.Exists(daemonBeside)) return daemonBeside;
        return Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty;
    }

    /// <summary>What Windows will really do at the next logon. Starts schtasks.exe, so keep it off UI threads.</summary>
    public (bool Enabled, bool Elevated) GetAutoStartState()
    {
        if (IsScheduledTaskPresent()) return (true, true);
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            return (key?.GetValue(RunValueName) != null, false);
        }
        catch
        {
            return (false, false);
        }
    }

    /// <summary>
    /// Switches auto-start off, to the current user's Run key, or to an elevated scheduled task. Creating or deleting the
    /// task needs administrator rights; without them the user gets a UAC prompt. May block on that prompt, so do not call
    /// it on a UI thread.
    /// </summary>
    public (bool Success, string Message) SetAutoStart(bool enable, bool runAsAdmin)
    {
        string exePath = GetExecutablePath();
        if (string.IsNullOrEmpty(exePath))
            return (false, "无法获取当前可执行文件路径");

        if (enable && runAsAdmin)
        {
            // The Run entry goes last: if the user declines UAC, whatever auto-start they had keeps working
            switch (CreateElevatedScheduledTask(exePath))
            {
                case SchTasksResult.Ok:
                    RemoveRunRegistry();
                    _log.Info("Startup", "已创建计划任务（管理员静默开机自启）");
                    return (true, "已启用管理员静默开机自启（无 UAC 弹窗）");
                case SchTasksResult.Declined:
                    return (false, "已取消管理员授权，自启设置没有改动");
                default:
                    return (false, "创建计划任务失败，请查看运行日志");
            }
        }

        if (IsScheduledTaskPresent())
        {
            var result = RemoveScheduledTask();
            if (result != SchTasksResult.Ok)
                return (false, result == SchTasksResult.Declined
                    ? "已取消管理员授权，管理员自启任务仍然有效"
                    : "无法删除管理员自启任务，请查看运行日志");
        }

        if (!enable)
        {
            RemoveRunRegistry();
            _log.Info("Startup", "已关闭开机自启");
            return (true, "已关闭开机自启");
        }

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, true);
            key.SetValue(RunValueName, $"\"{exePath}\" --minimized");
            _log.Info("Startup", "已启用普通用户开机自启（注册表）");
            return (true, "已启用普通用户开机自启");
        }
        catch (Exception ex)
        {
            _log.Error("Startup", $"写入自启注册表失败: {ex.Message}");
            return (false, $"写入注册表失败: {ex.Message}");
        }
    }

    public bool RestartAsAdministrator(string arguments = "")
    {
        try
        {
            string exePath = GetExecutablePath();
            var psi = new ProcessStartInfo(exePath, arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory
            };
            Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            _log.Warn("Startup", $"取消或无法以管理员身份重启: {ex.Message}");
            return false;
        }
    }

    private enum SchTasksResult { Ok, Declined, Failed }

    private static bool IsScheduledTaskPresent()
    {
        var (code, _) = RunSchTasks($"/Query /TN \"{TaskName}\"");
        return code == 0;
    }

    private SchTasksResult RunPrivilegedSchTasks(string args)
    {
        if (IsRunningAsAdministrator())
        {
            var (code, output) = RunSchTasks(args);
            if (code != 0) _log.Error("Startup", $"schtasks 执行失败 ({code}): {output}");
            return code == 0 ? SchTasksResult.Ok : SchTasksResult.Failed;
        }

        try
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", args)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            });
            if (p == null || !p.WaitForExit(20000)) return SchTasksResult.Failed;
            if (p.ExitCode != 0) _log.Error("Startup", $"schtasks 执行失败 ({p.ExitCode})");
            return p.ExitCode == 0 ? SchTasksResult.Ok : SchTasksResult.Failed;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED: UAC declined
        {
            return SchTasksResult.Declined;
        }
        catch (Exception ex)
        {
            _log.Error("Startup", $"无法以管理员身份运行 schtasks: {ex.Message}");
            return SchTasksResult.Failed;
        }
    }

    private SchTasksResult CreateElevatedScheduledTask(string exePath)
    {
        string user = WindowsIdentity.GetCurrent().Name;
        string workDir = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory;
        string xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Principals>
                <Principal id="Author">
                  <UserId>{System.Security.SecurityElement.Escape(user)}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{System.Security.SecurityElement.Escape(user)}</UserId>
                </LogonTrigger>
              </Triggers>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <AllowHardTerminate>false</AllowHardTerminate>
                <Priority>4</Priority>
                <Enabled>true</Enabled>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{System.Security.SecurityElement.Escape(exePath)}</Command>
                  <Arguments>--minimized</Arguments>
                  <WorkingDirectory>{System.Security.SecurityElement.Escape(workDir)}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;

        string xmlPath = Path.Combine(Path.GetTempPath(), $"mgl_task_{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(xmlPath, xml, System.Text.Encoding.Unicode);
            return RunPrivilegedSchTasks($"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F");
        }
        finally
        {
            try { File.Delete(xmlPath); } catch { }
        }
    }

    private SchTasksResult RemoveScheduledTask() => RunPrivilegedSchTasks($"/Delete /TN \"{TaskName}\" /F");

    private static void RemoveRunRegistry()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
            key?.DeleteValue(RunValueName, false);
        }
        catch { }
    }

    private static (int ExitCode, string Output) RunSchTasks(string args)
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            if (p == null) return (-1, string.Empty);
            string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(5000);
            return (p.ExitCode, output.Trim());
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
