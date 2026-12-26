using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using MouseGestureZ.Models;
using MouseGestureZ.Native;

namespace MouseGestureZ.Services;

/// <summary>
/// Pure, deterministic port of MouseGestureZ's MG_Recognition() sliding-anchor algorithm.
/// Designed for both live runtime use and unit testing.
/// </summary>
public sealed class GestureRecognizer
{
    private int _startX;
    private int _startY;
    private int _px;
    private int _py;
    private int _plx;
    private int _ply;
    private string _prevDir = string.Empty;
    private double _orangeRad;
    private long _nextTimeoutMs;
    private double _dpiScale = 1.0;

    public string Sequence { get; private set; } = string.Empty;
    public bool HasMovedPastTrailStart { get; private set; }
    public bool TimedOut { get; private set; }
    public int StartX => _startX;
    public int StartY => _startY;

    public void Begin(int x, int y, long nowMs, EngineSettings settings, double dpiScale = 1.0)
    {
        _startX = _px = _plx = x;
        _startY = _py = _ply = y;
        _prevDir = string.Empty;
        Sequence = string.Empty;
        HasMovedPastTrailStart = false;
        TimedOut = false;
        _dpiScale = settings.UseDpiScaling ? Math.Max(1.0, dpiScale) : 1.0;
        _orangeRad = DegToRad(settings.DiagonalAngleDefault);
        _nextTimeoutMs = nowMs + settings.TimeoutMs;
    }

    public readonly record struct UpdateResult(bool DirectionAdded, bool TimedOutNow, bool TrailShouldStart, string Sequence);

    public UpdateResult Update(int nowX, int nowY, long nowMs, EngineSettings settings, int trailStartMovePx, bool alreadyExecuted)
    {
        bool trailShouldStart = false;
        double startDx = nowX - _startX;
        double startDy = nowY - _startY;
        double startDistSq = startDx * startDx + startDy * startDy;

        double scaledTrailStart = trailStartMovePx * _dpiScale;
        if (!HasMovedPastTrailStart && startDistSq >= scaledTrailStart * scaledTrailStart)
        {
            HasMovedPastTrailStart = true;
            trailShouldStart = true;
        }

        double scaledTimeoutThreshold = settings.TimeoutThresholdPx * _dpiScale;
        if (startDistSq < scaledTimeoutThreshold * scaledTimeoutThreshold)
        {
            // Tiny movement around start resets timeout (exact MouseGestureZ.ahk line 805-808)
            _nextTimeoutMs = nowMs + settings.TimeoutMs;
            return new UpdateResult(false, false, trailShouldStart, Sequence);
        }

        if (!TimedOut && settings.TimeoutMs > 0 && nowMs > _nextTimeoutMs && !alreadyExecuted)
        {
            TimedOut = true;
            return new UpdateResult(false, true, trailShouldStart, Sequence);
        }

        if (TimedOut)
            return new UpdateResult(false, false, trailShouldStart, Sequence);

        double dx = nowX - _px;
        double dy = nowY - _py;
        double powX = dx * dx;
        double powY = dy * dy;
        double scaledThreshold = settings.ThresholdPx * _dpiScale;

        if (powX + powY < scaledThreshold * scaledThreshold)
            return new UpdateResult(false, false, trailShouldStart, Sequence);

        string dir;
        if (settings.EightDirections)
        {
            // Exact formula from MouseGestureZ.ahk lines 833-838
            double angle = dy == 0 ? Math.PI / 2.0 : Math.Atan(Math.Abs(dx / dy));
            if (_orangeRad > Math.Abs((Math.PI / 4.0) - angle))
            {
                dir = dx > 0
                    ? (dy > 0 ? "3" : "9")
                    : (dy > 0 ? "1" : "7");
            }
            else
            {
                dir = powX > powY
                    ? (dx > 0 ? "6" : "4")
                    : (dy > 0 ? "2" : "8");
            }
        }
        else
        {
            // Exact 4-dir formula from MouseGestureZ.ahk line 840
            dir = powX > powY
                ? (dx > 0 ? "R" : "L")
                : (dy > 0 ? "D" : "U");
        }

        bool changed;
        if (dir != _prevDir)
        {
            changed = true;
        }
        else
        {
            // Long movement repeat check (MouseGestureZ.ahk lines 849-855)
            if (settings.EightDirections)
            {
                double ldx = nowX - _plx;
                double ldy = nowY - _ply;
                double lth = settings.LongThreshold8Dir * _dpiScale;
                changed = (ldx * ldx + ldy * ldy) >= lth * lth;
            }
            else if (powX > powY)
            {
                changed = Math.Abs(nowX - _plx) >= settings.LongThresholdX * _dpiScale;
            }
            else
            {
                changed = Math.Abs(nowY - _ply) >= settings.LongThresholdY * _dpiScale;
            }
        }

        bool directionAdded = false;
        if (changed)
        {
            Sequence += dir;
            directionAdded = true;
            if (settings.EightDirections && int.TryParse(dir, out int dNum))
            {
                // Odd digits (1,3,7,9) are diagonals in numpad notation
                _orangeRad = DegToRad((dNum & 1) != 0
                    ? settings.DiagonalAngleAfterDiagonal
                    : settings.DiagonalAngleAfterCardinal);
            }
            _plx = _px;
            _ply = _py;
            _prevDir = dir;
        }

        // Sliding anchor reset & timeout refresh (MouseGestureZ.ahk lines 871-873)
        _px = nowX;
        _py = nowY;
        _nextTimeoutMs = nowMs + settings.TimeoutMs;

        return new UpdateResult(directionAdded, false, trailShouldStart, Sequence);
    }

    public static string FormatSequenceArrows(string pattern, GestureTriggerKind kind = GestureTriggerKind.RightDragDirections)
    {
        if (kind == GestureTriggerKind.RightPlusLeftClick) return "右+左键";
        if (kind == GestureTriggerKind.RightPlusWheelUp) return "右+滚轮↑";
        if (kind == GestureTriggerKind.RightPlusWheelDown) return "右+滚轮↓";
        if (string.IsNullOrEmpty(pattern)) return string.Empty;

        var parts = new List<string>(pattern.Length);
        foreach (char c in pattern)
        {
            parts.Add(c switch
            {
                'L' or '4' => "←",
                'R' or '6' => "→",
                'U' or '8' => "↑",
                'D' or '2' => "↓",
                '7' => "↖",
                '9' => "↗",
                '1' => "↙",
                '3' => "↘",
                _ => c.ToString()
            });
        }
        return string.Join(" ", parts);
    }

    /// <summary>
    /// 4-direction mode writes a stroke as L/R/U/D and 8-direction mode as numpad digits (4/6/8/2). Both describe the
    /// same stroke, so rules recorded in one mode have to keep working in the other.
    /// </summary>
    public static bool PatternEquals(string? a, string? b)
    {
        var x = (a ?? string.Empty).AsSpan().Trim();
        var y = (b ?? string.Empty).AsSpan().Trim();
        if (x.Length != y.Length) return false;
        for (int i = 0; i < x.Length; i++)
        {
            if (Canonical(x[i]) != Canonical(y[i])) return false;
        }
        return true;

        static char Canonical(char c) => char.ToUpperInvariant(c) switch
        {
            'L' => '4',
            'R' => '6',
            'U' => '8',
            'D' => '2',
            var other => other
        };
    }

    /// <summary>True if every character is a direction the recognizer can produce.</summary>
    public static bool IsValidDirectionPattern(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return false;
        foreach (char c in pattern.Trim())
        {
            if (char.ToUpperInvariant(c) is not ('L' or 'R' or 'U' or 'D' or (>= '1' and <= '4') or (>= '6' and <= '9')))
                return false;
        }
        return true;
    }

    public static ScreenEdgeZone? DetectScreenEdge(Win32Api.POINT pt, int edgeMarginPx, int cornerSizePx)
    {
        IntPtr hMon = Win32Api.MonitorFromPoint(pt, Win32Api.MONITOR_DEFAULTTONEAREST);
        if (hMon == IntPtr.Zero) return null;
        var mi = new Win32Api.MONITORINFO { cbSize = Marshal.SizeOf<Win32Api.MONITORINFO>() };
        if (!Win32Api.GetMonitorInfo(hMon, ref mi)) return null;
        return DetectScreenEdgeInRect(pt.X, pt.Y, mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom, edgeMarginPx, cornerSizePx);
    }

    public static ScreenEdgeZone? DetectScreenEdgeInRect(int x, int y, int left, int top, int right, int bottom, int edgeMarginPx, int cornerSizePx)
    {
        int m = Math.Max(1, edgeMarginPx);
        int c = Math.Max(m, cornerSizePx);

        bool nearLeft = x <= left + m;
        bool nearRight = x >= right - 1 - m;
        bool nearTop = y <= top + m;
        bool nearBottom = y >= bottom - 1 - m;

        if (!nearLeft && !nearRight && !nearTop && !nearBottom)
            return null;

        bool inTopCorner = y <= top + c;
        bool inBottomCorner = y >= bottom - 1 - c;
        bool inLeftCorner = x <= left + c;
        bool inRightCorner = x >= right - 1 - c;

        if ((nearLeft && inTopCorner) || (nearTop && inLeftCorner)) return ScreenEdgeZone.TopLeft;
        if ((nearRight && inTopCorner) || (nearTop && inRightCorner)) return ScreenEdgeZone.TopRight;
        if ((nearLeft && inBottomCorner) || (nearBottom && inLeftCorner)) return ScreenEdgeZone.BottomLeft;
        if ((nearRight && inBottomCorner) || (nearBottom && inRightCorner)) return ScreenEdgeZone.BottomRight;

        if (nearLeft) return ScreenEdgeZone.Left;
        if (nearRight) return ScreenEdgeZone.Right;
        if (nearTop) return ScreenEdgeZone.Top;
        if (nearBottom) return ScreenEdgeZone.Bottom;
        return null;
    }

    private static double DegToRad(double deg) => deg * Math.PI / 180.0;
}
