using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace MouseGestureZ.Services;

/// <summary>
/// Thread-safe rolling log file shared by both processes, so MouseGestureZ.Settings.exe can display live logs from the
/// background MouseGestureZ.exe daemon. Callers only queue a line: the disk write happens on the thread pool, because
/// most lines are logged from inside the mouse hook, where waiting for a virus scanner means a frozen cursor.
/// </summary>
public sealed class LogService
{
    public const int MaxFileBytes = 128 * 1024;
    public const int LinesKeptAfterTrim = 200;

    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private readonly ConcurrentQueue<string> _queue = new();
    private readonly object _fileLock = new();
    private int _draining;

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
        _queue.Enqueue($"[{DateTime.Now:HH:mm:ss.fff}] [{level}] [{category}] {message}");
        if (Interlocked.CompareExchange(ref _draining, 1, 0) == 0)
            ThreadPool.UnsafeQueueUserWorkItem(static s => ((LogService)s!).Drain(), this);
    }

    private void Drain()
    {
        do
        {
            var sb = new StringBuilder();
            while (_queue.TryDequeue(out string? line)) sb.AppendLine(line);
            if (sb.Length > 0) WriteBatch(sb.ToString());
            Volatile.Write(ref _draining, 0);
        }
        while (!_queue.IsEmpty && Interlocked.CompareExchange(ref _draining, 1, 0) == 0);
    }

    private void WriteBatch(string text)
    {
        lock (_fileLock)
        {
            // The other process may be reading or trimming at this moment: share the file and retry briefly
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    if (File.Exists(LogFilePath) && new FileInfo(LogFilePath).Length > MaxFileBytes)
                    {
                        var lines = File.ReadAllLines(LogFilePath);
                        File.WriteAllLines(LogFilePath, lines[Math.Max(0, lines.Length - LinesKeptAfterTrim)..], Utf8NoBom);
                    }
                    using var fs = new FileStream(LogFilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                    byte[] bytes = Utf8NoBom.GetBytes(text);
                    fs.Write(bytes, 0, bytes.Length);
                    return;
                }
                catch (IOException) { Thread.Sleep(20); }
                catch { return; }
            }
        }
    }

    /// <summary>Waits for queued lines to reach the disk (process exit, crash handlers, tests).</summary>
    public void Flush(int timeoutMs = 500) =>
        SpinWait.SpinUntil(() => _queue.IsEmpty && Volatile.Read(ref _draining) == 0, timeoutMs);

    public string[] ReadLogFileLines()
    {
        try
        {
            if (!File.Exists(LogFilePath)) return Array.Empty<string>();
            using var fs = new FileStream(LogFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            var list = new List<string>();
            while (sr.ReadLine() is { } line) list.Add(line);
            return list.ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    public void Clear()
    {
        lock (_fileLock)
        {
            try { File.WriteAllText(LogFilePath, string.Empty, Utf8NoBom); } catch { }
        }
    }
}
