using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MouseGestureZ.Services;

public sealed record LogEntry(DateTime Timestamp, string Level, string Category, string Message)
{
    public string Formatted => $"[{Timestamp:HH:mm:ss.fff}] [{Level}] [{Category}] {Message}";
}

/// <summary>
/// Pure Win32/Core thread-safe rolling log service backed by an optional shared log file
/// so MouseGestureZ.Settings.exe can display live logs from the background MouseGestureZ.exe daemon.
/// </summary>
public sealed class LogService
{
    private const int MaxEntries = 400;
    private readonly object _sync = new();
    private readonly List<LogEntry> _entries = new(MaxEntries);

    public string LogFilePath { get; }

    public LogService(string? logFilePath = null)
    {
        LogFilePath = logFilePath ?? Path.Combine(Path.GetTempPath(), "MouseGestureZ.log");
    }

    public void Info(string category, string message) => Add("INFO", category, message);
    public void Warn(string category, string message) => Add("WARN", category, message);
    public void Error(string category, string message) => Add("ERR", category, message);

    private void Add(string level, string category, string message)
    {
        var entry = new LogEntry(DateTime.Now, level, category, message);
        lock (_sync)
        {
            if (_entries.Count >= MaxEntries) _entries.RemoveAt(0);
            _entries.Add(entry);
            try
            {
                if (File.Exists(LogFilePath) && new FileInfo(LogFilePath).Length > 128 * 1024)
                {
                    // Trim to latest half to keep disk usage negligible
                    var lines = File.ReadAllLines(LogFilePath);
                    int skip = Math.Max(0, lines.Length - 200);
                    File.WriteAllLines(LogFilePath, lines[skip..]);
                }
                File.AppendAllText(LogFilePath, entry.Formatted + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }
    }

    public string[] ReadLogFileLines()
    {
        try
        {
            if (!File.Exists(LogFilePath)) return Array.Empty<string>();
            using var fs = new FileStream(LogFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            var list = new List<string>();
            while (!sr.EndOfStream)
            {
                string? line = sr.ReadLine();
                if (line != null) list.Add(line);
            }
            return list.ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _entries.Clear();
            try { File.WriteAllText(LogFilePath, string.Empty, Encoding.UTF8); } catch { }
        }
    }
}
