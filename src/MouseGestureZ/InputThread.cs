using System;
using System.Threading;
using System.Windows.Forms;
using MouseGestureZ.Native;
using MouseGestureZ.Services;

namespace MouseGestureZ;

/// <summary>
/// Dedicated thread for the low-level hooks and the gesture state machine. Windows calls the hooks on the thread that
/// installed them and holds every mouse and keyboard event until they return, so this thread must never draw, touch the
/// disk or start processes. All of that stays on the UI thread and cannot make the cursor stutter any more.
/// </summary>
internal sealed class InputThread : IDisposable
{
    private readonly Thread _thread;
    private readonly Action _onStart;
    private readonly Action _onStop;
    private readonly LogService _log;
    private readonly ManualResetEventSlim _ready = new(false);
    private Control? _invoker;

    public InputThread(Action onStart, Action onStop, LogService log)
    {
        _onStart = onStart;
        _onStop = onStop;
        _log = log;
        // MTA: a waiting STA thread pumps messages, which could re-enter the hook in the middle of a decision
        _thread = new Thread(Run, maxStackSize: 512 * 1024) { IsBackground = true, Name = "MGZ-Input", Priority = ThreadPriority.Highest };
        _thread.SetApartmentState(ApartmentState.MTA);
    }

    public void Start()
    {
        _thread.Start();
        _ready.Wait(5000);
    }

    /// <summary>Runs the action on the input thread, after the events that are already queued there.</summary>
    public void Post(Action action)
    {
        var invoker = _invoker;
        if (invoker == null || invoker.IsDisposed || !invoker.IsHandleCreated) return;
        try { invoker.BeginInvoke(action); }
        catch (InvalidOperationException) { } // shutting down
    }

    private void Run()
    {
        // Both settings are per thread in WinForms
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => _log.Error("Input", $"输入线程异常: {e.Exception}");
        Win32Api.DisablePowerThrottlingForCurrentThread();

        _invoker = new Control();
        _ = _invoker.Handle;
        try
        {
            _onStart();
            _ready.Set();
            Application.Run();
        }
        catch (Exception ex)
        {
            _log.Error("Input", $"输入线程意外退出: {ex}");
        }
        finally
        {
            _ready.Set();
            _onStop(); // hooks have to be removed by the thread that installed them
            _invoker.Dispose();
        }
    }

    public void Dispose()
    {
        Post(Application.ExitThread);
        _thread.Join(2000);
    }
}
