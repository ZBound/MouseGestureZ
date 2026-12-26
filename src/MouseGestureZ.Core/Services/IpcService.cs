using System;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MouseGestureZ.Services;

/// <summary>
/// Ultra-lightweight local Named Pipe IPC between MouseGestureZ.exe (daemon) and MouseGestureZ.Settings.exe (UI).
/// Grants the current user SID ReadWrite access so Settings UI works cleanly even when the daemon runs elevated.
/// </summary>
public sealed class DaemonIpcServer : IDisposable
{
    public const string PipeName = "MouseGestureZ_Daemon_IPC_v2";
    public const string DaemonMutexName = "Local\\MouseGestureZ_Daemon_SingleInstance";
    public const string SettingsMutexName = "Local\\MouseGestureZ_Settings_SingleInstance";

    /// <summary>
    /// Whether the process that owns this instance mutex is alive. The kernel removes the mutex with its last handle, so
    /// this stays correct after a crash or a kill.
    /// </summary>
    public static bool IsInstanceRunning(string mutexName)
    {
        try
        {
            if (!Mutex.TryOpenExisting(mutexName, out var m)) return false;
            m.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true; // exists, but belongs to an elevated instance
        }
        catch
        {
            return false;
        }
    }

    private readonly CancellationTokenSource _cts = new();
    private readonly Action<string> _onCommand;
    private readonly string _pipeName;

    public DaemonIpcServer(Action<string> onCommand, string pipeName = PipeName)
    {
        _onCommand = onCommand;
        _pipeName = pipeName;
    }

    public void Start()
    {
        Task.Run(ListenLoopAsync);
    }

    private NamedPipeServerStream CreateServerStream()
    {
        try
        {
            var userSid = WindowsIdentity.GetCurrent().User;
            if (userSid != null)
            {
                var ps = new PipeSecurity();
                ps.AddAccessRule(new PipeAccessRule(userSid, PipeAccessRights.FullControl, AccessControlType.Allow));
                return NamedPipeServerStreamAcl.Create(
                    _pipeName,
                    PipeDirection.In,
                    4,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    0,
                    0,
                    ps);
            }
        }
        catch { }

        return new NamedPipeServerStream(
            _pipeName,
            PipeDirection.In,
            4,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);
    }

    private const int MaxCommandLength = 256;

    private async Task ListenLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await using var server = CreateServerStream();

                await server.WaitForConnectionAsync(_cts.Token);
                string? cmd = await ReadBoundedLineAsync(server, MaxCommandLength, _cts.Token);
                if (!string.IsNullOrWhiteSpace(cmd))
                    _onCommand(cmd.Trim());
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                try { await Task.Delay(100, _cts.Token); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private static async Task<string?> ReadBoundedLineAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        byte[] buf = new byte[maxBytes];
        int total = 0;
        bool sawEnd = false;
        while (total < maxBytes)
        {
            int n = await stream.ReadAsync(buf.AsMemory(total, maxBytes - total), ct);
            if (n == 0)
            {
                sawEnd = true;
                break;
            }
            int nl = Array.IndexOf(buf, (byte)'\n', total, n);
            if (nl >= 0)
            {
                total = nl;
                sawEnd = true;
                break;
            }
            total += n;
        }
        if (!sawEnd || total == 0) return null; // Drop oversized or empty payloads
        return Encoding.UTF8.GetString(buf, 0, total).TrimStart('\uFEFF').TrimEnd('\r');
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }
}

public static class DaemonIpcClient
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public static bool SendCommand(string command, int timeoutMs = 400, string pipeName = DaemonIpcServer.PipeName)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
            client.Connect(timeoutMs);
            using var writer = new StreamWriter(client, Utf8NoBom) { AutoFlush = true };
            writer.WriteLine(command);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
