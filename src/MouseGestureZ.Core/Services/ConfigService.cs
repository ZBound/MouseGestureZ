using System;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using MouseGestureZ.Models;

namespace MouseGestureZ.Services;

public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    };

    private readonly LogService _log;

    public string ConfigPath { get; }
    public AppConfig Current { get; private set; }
    public string? LastCorruptBackupPath { get; private set; }

    public event Action<AppConfig>? ConfigChanged;

    public ConfigService(LogService log, string? customPath = null)
    {
        _log = log;
        ConfigPath = customPath ?? Path.Combine(AppContext.BaseDirectory, "config.json");
        Current = LoadInternal();
    }

    private AppConfig LoadInternal()
    {
        LastCorruptBackupPath = null;
        if (File.Exists(ConfigPath))
        {
            try
            {
                string json = File.ReadAllText(ConfigPath);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                if (cfg != null)
                {
                    _log.Info("Config", $"已加载配置: {ConfigPath}");
                    return cfg;
                }
            }
            catch (Exception ex)
            {
                // Preserve corrupt user config before regenerating defaults so data is never silently lost
                try
                {
                    string backup = $"{ConfigPath}.corrupt.{DateTime.Now:yyyyMMdd-HHmmss}";
                    File.Copy(ConfigPath, backup, overwrite: true);
                    LastCorruptBackupPath = backup;
                    _log.Error("Config", $"配置损坏，已备份至 {backup} 后回退默认配置: {ex.Message}");
                }
                catch
                {
                    _log.Error("Config", $"读取配置失败，将回退到默认配置: {ex.Message}");
                }
            }
        }

        var def = DefaultConfigFactory.CreateDefault();
        Save(def, notify: false);
        _log.Info("Config", $"已生成默认配置: {ConfigPath}");
        return def;
    }

    public void Reload(bool notify = true)
    {
        Current = LoadInternal();
        if (notify) ConfigChanged?.Invoke(Current);
    }

    public void Save(AppConfig? config = null, bool notify = true)
    {
        if (config != null) Current = config;
        try
        {
            string? dir = Path.GetDirectoryName(ConfigPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmpPath = ConfigPath + ".tmp";
            string json = JsonSerializer.Serialize(Current, JsonOptions);
            File.WriteAllText(tmpPath, json);
            File.Move(tmpPath, ConfigPath, overwrite: true);
            if (notify) ConfigChanged?.Invoke(Current);
        }
        catch (Exception ex)
        {
            _log.Error("Config", $"保存配置失败: {ex.Message}");
        }
    }

    public void ExportTo(string targetFile)
    {
        string json = JsonSerializer.Serialize(Current, JsonOptions);
        File.WriteAllText(targetFile, json);
        _log.Info("Config", $"已导出配置到: {targetFile}");
    }

    public bool ImportFrom(string sourceFile)
    {
        try
        {
            string json = File.ReadAllText(sourceFile);
            var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
            if (cfg == null) return false;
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
