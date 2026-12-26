using System;
using System.Collections.Generic;
using MouseGestureZ.Models;
using MouseGestureZ.Native;

namespace MouseGestureZ.Overlays;

/// <summary>
/// Hands trail updates from the input thread to the UI thread. The input thread never waits, and at most one drawing
/// request is ever queued: if the UI thread falls behind, new points join the next batch. Posting every update separately
/// would let a slow machine pile up a backlog that keeps drawing after the gesture is over.
/// </summary>
internal sealed class TrailPresenter
{
    private readonly record struct TrailStart(int StartX, int StartY, int CurX, int CurY);

    private readonly GdiTrailOverlay _trail;
    private readonly Func<VisualSettings> _visual;
    private readonly Action<Action> _postToUi;
    private readonly Action _trailShown;
    private readonly Action _present;

    private readonly object _lock = new();
    private readonly List<Win32Api.POINT> _points = new(128);
    private TrailStart? _start;
    private bool _clearTrail;
    private bool _queued;

    public TrailPresenter(GdiTrailOverlay trail, Func<VisualSettings> visual, Action<Action> postToUi, Action trailShown)
    {
        _trail = trail;
        _visual = visual;
        _postToUi = postToUi;
        _trailShown = trailShown;
        _present = Present;
    }

    public void BeginTrail(int startX, int startY, int curX, int curY)
    {
        lock (_lock)
        {
            _points.Clear();
            _start = new TrailStart(startX, startY, curX, curY);
            QueuePresent();
        }
    }

    public void AddPoints(IReadOnlyList<Win32Api.POINT> points)
    {
        lock (_lock)
        {
            _points.AddRange(points); // copied: the engine reuses its list
            QueuePresent();
        }
    }

    public void ClearTrail()
    {
        lock (_lock)
        {
            _points.Clear();
            _start = null; // a stroke that never reached the screen does not have to be drawn any more
            _clearTrail = true;
            QueuePresent();
        }
    }

    private void QueuePresent()
    {
        if (_queued) return;
        _queued = true;
        _postToUi(_present);
    }

    private void Present()
    {
        TrailStart? start;
        bool clearTrail;
        Win32Api.POINT[] points;
        lock (_lock)
        {
            _queued = false;
            (start, clearTrail) = (_start, _clearTrail);
            points = _points.Count > 0 ? _points.ToArray() : Array.Empty<Win32Api.POINT>();
            _start = null;
            _clearTrail = false;
            _points.Clear();
        }

        // Within one pass, clearing belongs to the previous gesture and comes first
        if (clearTrail) _trail.ClearAndHide();
        if (start is { } s)
        {
            _trail.BeginTrail(s.StartX, s.StartY, s.CurX, s.CurY, _visual());
            _trailShown();
        }
        if (points.Length > 0) _trail.AddPointsBatch(points);
    }
}
