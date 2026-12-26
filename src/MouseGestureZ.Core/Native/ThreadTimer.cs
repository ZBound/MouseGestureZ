using System;
using System.Runtime.InteropServices;

namespace MouseGestureZ.Native;

/// <summary>
/// WM_TIMER timer without a window. It ticks exactly like System.Windows.Forms.Timer (same message, same resolution),
/// but that class creates a native window on every Start and destroys it on every Stop. For the gesture engine this
/// meant two window creations inside the mouse hook on each press of the right button, each of them waiting for whoever
/// holds the window manager's lock. Start, Stop and the ticks must all happen on one thread that runs a message loop.
/// </summary>
public sealed class ThreadTimer : IDisposable
{
    private delegate void TimerProc(IntPtr hwnd, uint message, UIntPtr id, uint tick);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern UIntPtr SetTimer(IntPtr hWnd, UIntPtr nIDEvent, uint uElapse, TimerProc lpTimerFunc);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool KillTimer(IntPtr hWnd, UIntPtr uIDEvent);

    private readonly TimerProc _proc; // keeps the callback alive for native code
    private readonly Action _tick;
    private readonly Action<Exception> _onError;
    private UIntPtr _id;

    public ThreadTimer(Action tick, Action<Exception> onError)
    {
        _tick = tick;
        _onError = onError;
        _proc = OnTimer;
    }

    public void Start(int intervalMs)
    {
        Stop();
        _id = SetTimer(IntPtr.Zero, UIntPtr.Zero, (uint)Math.Max(1, intervalMs), _proc);
    }

    public void Stop()
    {
        if (_id == UIntPtr.Zero) return;
        KillTimer(IntPtr.Zero, _id);
        _id = UIntPtr.Zero;
    }

    private void OnTimer(IntPtr hwnd, uint message, UIntPtr id, uint tick)
    {
        if (id != _id) return; // was already in the queue when the timer was stopped
        try { _tick(); }
        catch (Exception ex) { _onError(ex); } // must not unwind into native code
    }

    public void Dispose() => Stop();
}
