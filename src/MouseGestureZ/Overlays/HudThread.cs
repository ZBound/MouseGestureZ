using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using MouseGestureZ.Models;
using MouseGestureZ.Native;
using MouseGestureZ.Services;

namespace MouseGestureZ.Overlays;

/// <summary>
/// Owns the gesture HUD and, while it follows the cursor, moves it once per screen refresh. Two things used to make it
/// stutter: it was moved by a WM_TIMER, which only fires on the 15.6 ms system tick (a 20 ms timer really ticks about
/// every 31 ms, never in step with the screen), and it had to wait for the full-screen trail drawn on the same thread.
/// While no HUD is shown this thread sleeps.
/// </summary>
internal sealed class HudThread : IDisposable
{
    private readonly record struct HudState(int X, int Y, string Arrows, string Label, bool Matched, bool FollowCursor);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public Win32Api.POINT pt; public uint lPrivate; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();
    [DllImport("user32.dll")]
    private static extern uint MsgWaitForMultipleObjectsEx(uint count, IntPtr[] handles, uint milliseconds, uint wakeMask, uint flags);
    [DllImport("user32.dll", EntryPoint = "PeekMessageW")]
    private static extern bool PeekMessage(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")]
    private static extern IntPtr DispatchMessage(ref MSG msg);

    private const uint INFINITE = 0xFFFFFFFF, QS_ALLINPUT = 0x04FF, MWMO_INPUTAVAILABLE = 0x0004, PM_REMOVE = 0x0001;
    private const double ShortestFrameMs = 2; // 500 Hz
    private const int FallbackFrameMs = 8;

    private readonly Func<VisualSettings> _visual;
    private readonly LogService _log;
    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private readonly object _lock = new();
    private HudState? _next;
    private bool _changed;
    private bool _raise;
    private volatile bool _disposed;

    public HudThread(Func<VisualSettings> visual, LogService log)
    {
        _visual = visual;
        _log = log;
        _thread = new Thread(Run, maxStackSize: 512 * 1024) { IsBackground = true, Name = "MGZ-Hud", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    /// <summary>Callable from any thread and never waits for drawing. Only the latest state is ever drawn.</summary>
    public void Show(int x, int y, string arrows, string label, bool matched, bool followCursor) =>
        Post(new HudState(x, y, arrows, label, matched, followCursor));

    public void Hide() => Post(null);

    /// <summary>Keeps the HUD above a trail window that has just been shown.</summary>
    public void BringToFront()
    {
        lock (_lock) _raise = true;
        _wake.Set();
    }

    private void Post(HudState? state)
    {
        lock (_lock)
        {
            _next = state;
            _changed = true;
        }
        _wake.Set();
    }

    private void Run()
    {
        try
        {
            using var hud = new GdiHudOverlay();
            var wake = new[] { _wake.SafeWaitHandle.DangerousGetHandle() };
            HudState? state = null;
            int lastCursorX = int.MinValue, lastCursorY = int.MinValue;
            while (!_disposed)
            {
                bool following = state is { FollowCursor: true } && _visual().HudPosition == HudPositionMode.FollowCursor;
                if (following) WaitForNextFrame();
                else MsgWaitForMultipleObjectsEx(1, wake, INFINITE, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
                while (PeekMessage(out var msg, IntPtr.Zero, 0, 0, PM_REMOVE)) DispatchMessage(ref msg);

                bool changed, raise;
                lock (_lock)
                {
                    (changed, raise) = (_changed, _raise);
                    if (changed) state = _next;
                    _changed = _raise = false;
                }

                try
                {
                    if (changed || following) Draw(hud, state, changed, ref lastCursorX, ref lastCursorY);
                    if (raise && state != null) hud.BringToFront();
                }
                catch (Exception ex)
                {
                    _log.Error("Hud", $"绘制手势提示框失败: {ex}");
                    state = null; // try again with the next gesture, not with the next frame
                    lastCursorX = lastCursorY = int.MinValue;
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error("Hud", $"提示框线程意外退出: {ex}");
        }
    }

    private void Draw(GdiHudOverlay hud, HudState? state, bool changed, ref int lastCursorX, ref int lastCursorY)
    {
        if (state is not { } s)
        {
            hud.HideHud();
            lastCursorX = lastCursorY = int.MinValue;
            return;
        }
        var visual = _visual();
        var at = new Win32Api.POINT { X = s.X, Y = s.Y };
        // Where the cursor is now, not where it was when the input thread looked: otherwise the HUD would jump back a bit
        if (s.FollowCursor && Win32Api.GetCursorPos(out var now)) at = now;
        // Skip redundant per-frame DPI/monitor lookups when the cursor has not moved
        if (!changed && at.X == lastCursorX && at.Y == lastCursorY) return;
        lastCursorX = at.X;
        lastCursorY = at.Y;
        hud.UpdateHud(at.X, at.Y, s.Arrows, s.Label, s.Matched, visual);
    }

    private static void WaitForNextFrame()
    {
        long start = Stopwatch.GetTimestamp();
        // Returns when the desktop compositor has put a frame on screen. Where it does not wait (remote sessions, a
        // failing driver) this loop would spin, so fall back to a plain delay.
        int result = DwmFlush();
        if (result != 0 || Stopwatch.GetElapsedTime(start).TotalMilliseconds < ShortestFrameMs)
            Thread.Sleep(FallbackFrameMs);
    }

    public void Dispose()
    {
        _disposed = true;
        _wake.Set();
        if (_thread.Join(1000)) _wake.Dispose();
    }
}
