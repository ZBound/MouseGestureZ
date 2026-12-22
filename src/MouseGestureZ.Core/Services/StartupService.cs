using System;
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

    public bool IsAutoStartEnabled()
    {
        if (IsScheduledTaskPresent()) return true;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            return key?.GetValue(RunValueName) != null;
        }
        catch
        {
            return false;
        }
    }

    public (bool Success, string Message) SetAutoStart(bool enable, bool runAsAdmin)
    {
        string exePath = GetExecutablePath();
        if (string.IsNullOrEmpty(exePath))
            return (false, "无法获取当前可执行文件路径");

        if (!enable)
        {
            RemoveScheduledTask();
            RemoveRunRegistry();
            _log.Info("Startup", "已关闭开机自启");
            return (true, "已关闭开机自启");
        }

        if (runAsAdmin)
        {
            if (!IsRunningAsAdministrator())
            {
                return (false, "设置“管理员静默自启”需要先以管理员身份运行本程序");
            }

            RemoveRunRegistry();
            bool ok = CreateElevatedScheduledTask(exePath);
            if (ok)
            {
                _log.Info("Startup", "已创建计划任务（管理员静默开机自启）");
                return (true, "已启用管理员静默开机自启（无 UAC 弹窗）");
            }
            return (false, "创建计划任务失败，请查看运行日志");
        }
        else
        {
            RemoveScheduledTask();
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
                key?.SetValue(RunValueName, $"\"{exePath}\" --minimized");
                _log.Info("Startup", "已启用普通用户开机自启（注册表）");
                return (true, "已启用普通用户开机自启");
            }
            catch (Exception ex)
            {
                _log.Error("Startup", $"写入自启注册表失败: {ex.Message}");
                return (false, $"写入注册表失败: {ex.Message}");
            }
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

    private bool IsScheduledTaskPresent()
    {
        var (code, _) = RunSchTasks($"/Query /TN \"{TaskName}\"");
        return code == 0;
    }

    private bool CreateElevatedScheduledTask(string exePath)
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
            var (code, output) = RunSchTasks($"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F");
            if (code != 0) _log.Error("Startup", $"schtasks 创建失败 ({code}): {output}");
            return code == 0;
        }
        finally
        {
            try { File.Delete(xmlPath); } catch { }
        }
    }

    private void RemoveScheduledTask()
    {
        RunSchTasks($"/Delete /TN \"{TaskName}\" /F");
    }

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
