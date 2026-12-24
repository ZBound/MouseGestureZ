using System;
using System.Collections.Generic;
using MouseGestureZ.Models;
using MouseGestureZ.Native;

namespace MouseGestureZ.Overlays;

/// <summary>
/// Hands trail and HUD updates from the input thread to the UI thread. The input thread never waits, and at most one
/// drawing request is ever queued: if the UI thread falls behind, new points join the next batch and only the latest HUD
/// state is drawn. Posting every update separately would let a slow machine pile up a backlog that keeps drawing after
/// the gesture is over.
/// </summary>
internal sealed class OverlayPresenter
{
    private readonly record struct TrailStart(int StartX, int StartY, int CurX, int CurY);
    private readonly record struct HudState(int X, int Y, string Arrows, string Label, bool Matched);

    private readonly GdiTrailOverlay _trail;
    private readonly GdiHudOverlay _hud;
    private readonly Func<VisualSettings> _visual;
    private readonly Action<Action> _postToUi;
    private readonly Action _present;

    private readonly object _lock = new();
    private readonly List<Win32Api.POINT> _points = new(128);
    private TrailStart? _start;
    private HudState? _hudState;
    private bool _clearTrail;
    private bool _hideHud;
    private bool _queued;

    public OverlayPresenter(GdiTrailOverlay trail, GdiHudOverlay hud, Func<VisualSettings> visual, Action<Action> postToUi)
    {
        _trail = trail;
        _hud = hud;
        _visual = visual;
        _postToUi = postToUi;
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

    public void ShowHud(int x, int y, string arrows, string label, bool matched)
    {
        lock (_lock)
        {
            _hudState = new HudState(x, y, arrows, label, matched);
            QueuePresent();
        }
    }

    public void HideHud()
    {
        lock (_lock)
        {
            _hudState = null;
            _hideHud = true;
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
        HudState? hud;
        bool clearTrail, hideHud;
        Win32Api.POINT[] points;
        lock (_lock)
        {
            _queued = false;
            (start, hud, clearTrail, hideHud) = (_start, _hudState, _clearTrail, _hideHud);
            points = _points.Count > 0 ? _points.ToArray() : Array.Empty<Win32Api.POINT>();
            _start = null;
            _hudState = null;
            _clearTrail = _hideHud = false;
            _points.Clear();
        }

        // Within one pass, clear and hide belong to the previous gesture and come first
        if (clearTrail) _trail.ClearAndHide();
        if (hideHud) _hud.HideHud();
        if (start is { } s) _trail.BeginTrail(s.StartX, s.StartY, s.CurX, s.CurY, _visual());
        if (points.Length > 0) _trail.AddPointsBatch(points);
        if (hud is { } h) _hud.UpdateHud(h.X, h.Y, h.Arrows, h.Label, h.Matched, _visual());
    }
}
