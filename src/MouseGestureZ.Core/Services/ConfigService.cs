using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using System.Threading;
using MouseGestureZ.Models;

namespace MouseGestureZ.Services;

public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        // config.json is meant to be hand-edited: a trailing comma or a comment is not a reason to reject it
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    };

    private enum ReadResult { Ok, Missing, Corrupt, Unreadable }

    private readonly LogService _log;
    private string? _lastDiskText;
    private bool _backupBeforeNextSave;

    public string ConfigPath { get; }
    public AppConfig Current { get; private set; }
    public string? LastCorruptBackupPath { get; private set; }

    public event Action<AppConfig>? ConfigChanged;

    public ConfigService(LogService log, string? customPath = null)
    {
        _log = log;
        ConfigPath = customPath ?? Path.Combine(AppContext.BaseDirectory, "config.json");
        Current = LoadAtStartup();
    }

    private AppConfig LoadAtStartup()
    {
        var result = TryRead(out var cfg, out string error);
        if (result == ReadResult.Ok) return cfg!;

        var def = DefaultConfigFactory.CreateDefault();
        if (result == ReadResult.Unreadable)
        {
            // The file is there but locked. Run on defaults without touching it, and copy it aside before any later save.
            _backupBeforeNextSave = true;
            _log.Error("Config", $"配置文件暂时无法读取，本次先使用默认配置，不会覆盖原文件: {error}");
            return def;
        }

        if (result == ReadResult.Corrupt)
        {
            // Preserve corrupt user config before regenerating defaults so data is never silently lost
            if (!TryBackup("corrupt"))
            {
                _backupBeforeNextSave = true;
                _log.Error("Config", $"配置损坏且无法备份，本次先使用默认配置，不会覆盖原文件: {error}");
                return def;
            }
            _log.Error("Config", $"配置损坏，已备份至 {LastCorruptBackupPath} 后回退默认配置: {error}");
        }

        Save(def, notify: false);
        _log.Info("Config", $"已生成默认配置: {ConfigPath}");
        return def;
    }

    private ReadResult TryRead(out AppConfig? cfg, out string error)
    {
        cfg = null;
        error = string.Empty;
        string json;
        for (int attempt = 0; ; attempt++)
        {
            if (!File.Exists(ConfigPath)) return ReadResult.Missing;
            try
            {
                using var fs = new FileStream(ConfigPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs, Encoding.UTF8);
                json = sr.ReadToEnd();
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error = ex.Message;
                if (attempt >= 5) return ReadResult.Unreadable;
                Thread.Sleep(30);
            }
        }

        try
        {
            cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
            if (cfg == null)
            {
                error = "文件内容为空";
                return ReadResult.Corrupt;
            }
            cfg.EnsureComplete();
            _lastDiskText = json;
            _log.Info("Config", $"已加载配置: {ConfigPath}");
            return ReadResult.Ok;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return ReadResult.Corrupt;
        }
    }

    private bool TryBackup(string tag)
    {
        try
        {
            string backup = $"{ConfigPath}.{tag}.{DateTime.Now:yyyyMMdd-HHmmss}";
            File.Copy(ConfigPath, backup, overwrite: true);
            LastCorruptBackupPath = backup;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Re-reads config.json. If the file is broken or locked, the running configuration stays in effect and the file is
    /// left exactly as it is, so a typo never costs the user their rules.
    /// </summary>
    public bool Reload(bool notify = true)
    {
        var result = TryRead(out var cfg, out string error);
        switch (result)
        {
            case ReadResult.Ok:
                Current = cfg!;
                break;
            case ReadResult.Missing:
                Save(DefaultConfigFactory.CreateDefault(), notify: false);
                _log.Info("Config", $"已生成默认配置: {ConfigPath}");
                break;
            default:
                // Whatever is on disk now is not what we hold: keep a copy before a later save replaces it
                _backupBeforeNextSave = true;
                _lastDiskText = null;
                _log.Error("Config", $"重新加载失败，继续使用当前配置: {error}");
                return false;
        }
        if (notify) ConfigChanged?.Invoke(Current);
        return true;
    }

    private const string ConfigSaveMutexName = "Local\\MouseGestureZ_Config_SaveLock";

    public bool Save(AppConfig? config = null, bool notify = true)
    {
        if (config != null) Current = config;
        Current.EnsureComplete();
        string tmpPath = $"{ConfigPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        Mutex? saveLock = null;
        bool lockHeld = false;
        try
        {
            string json = JsonSerializer.Serialize(Current, JsonOptions);
            // Leaving a text box without editing it also ends up here: do not rewrite the file and reload the daemon for that
            if (json == _lastDiskText && File.Exists(ConfigPath)) return true;

            try
            {
                saveLock = new Mutex(false, ConfigSaveMutexName);
                try { lockHeld = saveLock.WaitOne(1500); }
                catch (AbandonedMutexException) { lockHeld = true; }
            }
            catch { }

            string? dir = Path.GetDirectoryName(ConfigPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            if (_backupBeforeNextSave && File.Exists(ConfigPath) && !TryBackup("bak"))
                throw new IOException("无法备份现有配置文件");
            _backupBeforeNextSave = false;

            File.WriteAllText(tmpPath, json);
            ReplaceConfigFile(tmpPath);
            _lastDiskText = json;
        }
        catch (Exception ex)
        {
            try { File.Delete(tmpPath); } catch { }
            _log.Error("Config", $"保存配置失败: {ex.Message}");
            return false;
        }
        finally
        {
            if (lockHeld && saveLock != null)
            {
                try { saveLock.ReleaseMutex(); } catch { }
            }
            saveLock?.Dispose();
        }
        if (notify) ConfigChanged?.Invoke(Current);
        return true;
    }

    private void ReplaceConfigFile(string tmpPath)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(tmpPath, ConfigPath, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < 5 && ex is (IOException or UnauthorizedAccessException))
            {
                // The other process is reading the previous version right now
                Thread.Sleep(25);
            }
        }
    }

    public void ExportTo(string targetFile)
    {
        string json = JsonSerializer.Serialize(Current, JsonOptions);
        File.WriteAllText(targetFile, json);
        _log.Info("Config", $"已导出配置到: {targetFile}");
    }

    /// <summary>
    /// Parses an import candidate and lists any rules that execute external commands or launch/restart processes,
    /// so the UI can ask the user for explicit confirmation before trusting a third-party config file.
    /// </summary>
    public static bool InspectImportFile(string sourceFile, out List<string> sensitiveActions)
    {
        sensitiveActions = new List<string>();
        try
        {
            string json = File.ReadAllText(sourceFile);
            var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
            if (cfg == null) return false;
            cfg.EnsureComplete();

            static void Collect(IEnumerable<(string RuleName, List<ActionStep> Actions)> rules, List<string> output)
            {
                foreach (var (name, actions) in rules)
                {
                    foreach (var step in actions)
                    {
                        if (step.Type is ActionType.RunCommand or ActionType.ProcessRestart or ActionType.LaunchOrActivateApp)
                            output.Add($"[{name}] {ActionExecutor.DescribeAction(step)}");
                    }
                }
            }

            Collect(cfg.Gestures.Select(g => (g.Name, g.Actions)), sensitiveActions);
            Collect(cfg.Hotkeys.Select(h => (h.Name, h.Actions)), sensitiveActions);
            Collect(cfg.EdgeTriggers.Select(e => (e.Name, e.Actions)), sensitiveActions);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool ImportFrom(string sourceFile)
    {
        try
        {
            string json = File.ReadAllText(sourceFile);
            var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
            if (cfg == null) return false;
            cfg.EnsureComplete();
            Save(cfg, notify: true);
            _log.Info("Config", $"已导入配置: {sourceFile}");
            return true;
        }
        catch (Exception ex)
        {
            _log.Error("Config", $"导入配置失败: {ex.Message}");
            return false;
        }
    }
}
