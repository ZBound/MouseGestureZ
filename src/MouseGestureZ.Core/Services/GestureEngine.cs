using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MouseGestureZ.Models;
using MouseGestureZ.Native;

namespace MouseGestureZ.Services;

/// <summary>
/// Gesture state machine. All of it (hook callbacks, both timers, ResetState, Dispose) runs on the one thread that owns
/// the low-level hooks. Its events are raised on that thread too, so subscribers must hand real work to another thread:
/// while a handler runs, the cursor stands still for the whole system.
/// </summary>
public sealed class GestureEngine : IDisposable
{

    private readonly ConfigService _configService;
    private readonly WindowTrackerService _windowTracker;
    private readonly ActionExecutor _executor;
    private readonly LogService _log;
    private readonly GestureRecognizer _recognizer = new();
    // Dedicated 10ms (matches original MouseGestureZ TrailInterval=10) trail flush timer
    private const int TrailIntervalMs = 10;
    private readonly ThreadTimer _recogTimer;
    private readonly ThreadTimer _trailTimer;
    private readonly List<Win32Api.POINT> _pendingTrailPts = new(64);

    private bool _isRightGestureActive;
    private bool _executedInCurrentSession;
    private bool _swallowNextLeftUp;
    private long _swallowLeftUpTick;
    private CancellationTokenSource? _rightDownActivateCts;
    private GestureRule? _pendingRockerRule;
    private Win32Api.POINT _pendingRockerPoint;
    private WindowSnapshot? _targetWindow;
    private TargetGroup? _targetGroup;
    private Win32Api.POINT _lastPoint;
    private long _sessionStartTick;
    private int _uiCaptureDepth;

    // The stroke the HUD currently shows; there is nothing to report until it gains a direction
    private string _hudSequence = string.Empty;

    public bool SuspendedForUiCapture
    {
        get => Volatile.Read(ref _uiCaptureDepth) > 0;
        set
        {
            if (value) Interlocked.Increment(ref _uiCaptureDepth);
            else
            {
                int v = Interlocked.Decrement(ref _uiCaptureDepth);
                if (v < 0) Interlocked.Exchange(ref _uiCaptureDepth, 0);
            }
        }
    }

    public Func<Win32Api.POINT, bool, WindowSnapshot>? WindowCaptureOverride { get; set; }
    public Action<IReadOnlyList<ActionStep>, WindowSnapshot>? ExecuteActionsOverride { get; set; }
    public bool SkipLiveEnvironmentChecks { get; set; }

    /// <summary>
    /// The right button is held but has not left the dead zone. After this long the button-up was most likely never
    /// reported to us (UAC prompt, elevated window). Without a limit the next left click would count as "right + left".
    /// </summary>
    public int MaxIdleHoldMs { get; set; } = 10_000;

    /// <summary>Ends a capture whose owner is gone (Settings crashed while a dialog was open).</summary>
    public void ForceEndUiCapture() => Interlocked.Exchange(ref _uiCaptureDepth, 0);

    public event Action<int, int, int, int>? TrailStarted;
    public event Action<IReadOnlyList<Win32Api.POINT>>? TrailPointsBatchAdded;
    public event Action? TrailCleared;

    /// <summary>New HUD content: x, y, arrows, rule name, matched, and whether it follows the cursor from here on.</summary>
    public event Action<int, int, string, string, bool, bool>? HudUpdated;

    public event Action? HudHidden;

    public GestureEngine(
        ConfigService configService,
        WindowTrackerService windowTracker,
        ActionExecutor executor,
        LogService log)
    {
        _configService = configService;
        _windowTracker = windowTracker;
        _executor = executor;
        _log = log;

        void OnTimerError(Exception ex) => _log.Error("Gesture", $"手势计时器异常: {ex}");
        _recogTimer = new ThreadTimer(OnRecognitionTick, OnTimerError);
        _trailTimer = new ThreadTimer(OnTrailTick, OnTimerError);
    }

    public bool HandleMouseMessage(int msg, Win32Api.MSLLHOOKSTRUCT data)
    {
        if (SuspendedForUiCapture) return false;
        var cfg = _configService.Current;
        if (!cfg.Engine.Enabled) return false;

        switch (msg)
        {
            case Win32Api.WM_RBUTTONDOWN:
                return HandleRightButtonDown(data.pt, cfg);

            case Win32Api.WM_MOUSEMOVE:
                // Keep WH_MOUSE_LL callback < 0.01ms: only append raw point; rendering runs on 10ms trail timer
                _lastPoint = data.pt;
                if (_isRightGestureActive && _recognizer.HasMovedPastTrailStart && !_recognizer.TimedOut && !_executedInCurrentSession && _pendingRockerRule == null)
                {
                    if (_pendingTrailPts.Count < 128)
                        _pendingTrailPts.Add(data.pt);
                }
                return false;

            case Win32Api.WM_RBUTTONUP:
                return HandleRightButtonUp(data.pt, cfg);

            case Win32Api.WM_LBUTTONDOWN:
                return HandleLeftButtonDown(data.pt, cfg);

            case Win32Api.WM_LBUTTONUP:
                return HandleLeftButtonUp(data.pt, cfg);

            case Win32Api.WM_MOUSEWHEEL:
                return HandleMouseWheel(data, cfg);

            case Win32Api.WM_MBUTTONDOWN:
                return HandleMiddleButtonDown(data.pt, cfg);

            default:
                return false;
        }
    }

    private bool HandleRightButtonDown(Win32Api.POINT pt, AppConfig cfg)
    {
        var win = WindowCaptureOverride != null
            ? WindowCaptureOverride(pt, cfg.Engine.ActiveAsTarget)
            : WindowTrackerService.CaptureAtPoint(pt, cfg.Engine.ActiveAsTarget);

        if (!SkipLiveEnvironmentChecks && win.ProcessId == (uint)Environment.ProcessId)
            return false;

        if (WindowTrackerService.IsIgnored(cfg, win))
            return false;

        if (!SkipLiveEnvironmentChecks && cfg.Engine.AutoIgnoreFullscreenGames && WindowTrackerService.IsFullscreenGameWindow(win))
            return false;

        if (!SkipLiveEnvironmentChecks && cfg.Engine.ExplorerIconPassThrough && WindowTrackerService.IsOverExplorerOrDesktopIcon(pt, win))
            return false;

        if (!SkipLiveEnvironmentChecks && WindowTrackerService.IsOverTaskbar(pt, out _))
            return false;

        _targetWindow = win;
        _targetGroup = WindowTrackerService.FindMatchingGroup(cfg, win);
        _isRightGestureActive = true;
        _executedInCurrentSession = false;
        _swallowNextLeftUp = false;
        _pendingRockerRule = null;
        _pendingTrailPts.Clear();
        _hudSequence = string.Empty;
        _lastPoint = pt;
        _sessionStartTick = Environment.TickCount64;

        double dpiScale = SkipLiveEnvironmentChecks ? 1.0 : Win32Api.GetDpiAtPoint(pt) / 96.0;
        _recognizer.Begin(pt.X, pt.Y, Environment.TickCount64, cfg.Engine, dpiScale);

        CancelPendingRightDownActivation();
        if (!SkipLiveEnvironmentChecks && cfg.Engine.ActivateOnRightDown && !cfg.Engine.ActiveAsTarget && win.Hwnd != IntPtr.Zero)
        {
            bool excluded = cfg.Engine.ActivateExcludeClasses.Any(c =>
                string.Equals(c, win.ClassName, StringComparison.OrdinalIgnoreCase))
                || win.ClassName is "#32768" or "tooltips_class32" or "_q_titlebar" or "Xaml_WindowedPopupClass" or "PopupHost";
            long exStyle = Win32Api.GetWindowLongPtr(win.Hwnd, Win32Api.GWL_EXSTYLE);
            if (!excluded && (exStyle & Win32Api.WS_EX_NOACTIVATE) == 0 && !Win32Api.IsIconic(win.Hwnd) && Win32Api.GetForegroundWindow() != win.Hwnd)
            {
                IntPtr targetHwnd = win.Hwnd;
                var cts = new CancellationTokenSource();
                _rightDownActivateCts = cts;
                var token = cts.Token;
                Task.Run(() => WindowTrackerService.ActivateWindowSafely(targetHwnd, token, _log));
            }
        }

        _recogTimer.Start(Math.Max(5, cfg.Engine.IntervalMs));
        _trailTimer.Start(TrailIntervalMs);
        return true;
    }

    private void OnTrailTick()
    {
        if (!_isRightGestureActive || _pendingRockerRule != null || _executedInCurrentSession)
        {
            _pendingTrailPts.Clear();
            return;
        }

        if (_pendingTrailPts.Count > 0 && _configService.Current.Visual.ShowTrail)
        {
            TrailPointsBatchAdded?.Invoke(_pendingTrailPts);
            _pendingTrailPts.Clear();
        }
    }

    private void OnRecognitionTick()
    {
        if (!_isRightGestureActive)
        {
            _recogTimer.Stop();
            _trailTimer.Stop();
            return;
        }

        if (!_recognizer.HasMovedPastTrailStart && !_executedInCurrentSession && _pendingRockerRule == null
            && Environment.TickCount64 - _sessionStartTick > MaxIdleHoldMs)
        {
            _log.Info("Gesture", "右键长时间按住未移动，已结束本次手势");
            ResetState();
            return;
        }

        if (!Win32Api.GetCursorPos(out var pt)) pt = _lastPoint;
        ProcessRecognitionStep(pt, buttonReleased: false);
    }

    private void ProcessRecognitionStep(Win32Api.POINT pt, bool buttonReleased)
    {
        var cfg = _configService.Current;
        // Once the button is up the stroke is complete and can no longer time out. Turning it into a native right-drag at
        // this point would press the right button again with no release left to follow, and run the gesture as well.
        bool timeoutDisabled = _executedInCurrentSession || buttonReleased;
        var res = _recognizer.Update(pt.X, pt.Y, Environment.TickCount64, cfg.Engine, cfg.Visual.TrailStartMovePx, timeoutDisabled);

        if (res.TrailShouldStart && cfg.Visual.ShowTrail && !_executedInCurrentSession && _pendingRockerRule == null)
        {
            _pendingTrailPts.Clear();
            TrailStarted?.Invoke(_recognizer.StartX, _recognizer.StartY, pt.X, pt.Y);
        }

        if (res.TimedOutNow)
        {
            _recogTimer.Stop();
            _trailTimer.Stop();
            _pendingTrailPts.Clear();
            TrailCleared?.Invoke();
            HudHidden?.Invoke();

            if (cfg.Engine.TimeoutAction == TimeoutBehavior.NativeRightDrag)
            {
                _log.Info("Gesture", "手势停顿超时，自动转为原生右键拖拽");
                // Synchronous: we are in a timer tick on the hook thread, so the real button-up cannot overtake this press
                if (!SkipLiveEnvironmentChecks)
                    ActionExecutor.EmulateNativeRightDownAndMove(_recognizer.StartX, _recognizer.StartY);
            }
            else
            {
                _log.Info("Gesture", "手势停顿超时，静默取消");
            }
            return;
        }

        if (cfg.Visual.ShowHud && !_executedInCurrentSession && _pendingRockerRule == null && !string.IsNullOrEmpty(_recognizer.Sequence))
        {
            UpdateHudForCurrentSequence(pt.X, pt.Y);
        }
    }

    private bool HandleLeftButtonDown(Win32Api.POINT pt, AppConfig cfg)
    {
        if (!_isRightGestureActive || _recognizer.TimedOut) return false;

        var rule = FindGestureRule(cfg, GestureTriggerKind.RightPlusLeftClick, "LB", _targetGroup?.Id);
        if (rule == null) return false;

        _swallowNextLeftUp = true;
        _swallowLeftUpTick = Environment.TickCount64;
        _recogTimer.Stop();
        _trailTimer.Stop();
        _pendingTrailPts.Clear();
        TrailCleared?.Invoke();

        if (cfg.Visual.ShowHud)
            HudUpdated?.Invoke(pt.X, pt.Y, "右+左键", rule.Name, true, false);

        if (cfg.Engine.RockerLeftTrigger == RockerTriggerMode.OnLeftDown)
        {
            _executedInCurrentSession = true;
            _pendingRockerRule = null;
            FireRockerRule(rule, pt, cfg);
        }
        else
        {
            // Default exact original MouseGestureZ RB_LB__ feel: arm on Left Down (HUD shows confirmation), fire on Left Up
            _pendingRockerRule = rule;
            _pendingRockerPoint = pt;
        }
        return true;
    }

    private bool HandleLeftButtonUp(Win32Api.POINT pt, AppConfig cfg)
    {
        if (!_swallowNextLeftUp) return false;
        _swallowNextLeftUp = false;

        // Guard against stale swallow flag if an earlier WM_LBUTTONUP was eaten by UAC/focus switch
        if (_pendingRockerRule == null && Environment.TickCount64 - _swallowLeftUpTick > 3000)
            return false;

        if (_pendingRockerRule != null)
        {
            var rule = _pendingRockerRule;
            _pendingRockerRule = null;
            _executedInCurrentSession = true;
            if (!_isRightGestureActive) HudHidden?.Invoke();
            FireRockerRule(rule, pt, cfg);
        }
        return true;
    }

    private void FireRockerRule(GestureRule rule, Win32Api.POINT pt, AppConfig cfg)
    {
        var win = _targetWindow ?? (WindowCaptureOverride != null
            ? WindowCaptureOverride(pt, cfg.Engine.ActiveAsTarget)
            : WindowTrackerService.CaptureAtPoint(pt, cfg.Engine.ActiveAsTarget));
        _log.Info("Gesture", $"触发组合手势 [右+左键] -> {rule.Name} (目标: {win.ProcessName}, 分组: {_targetGroup?.Name ?? "默认"})");
        DispatchActions(rule.Actions, win);
    }

    private void DispatchActions(IReadOnlyList<ActionStep> actions, WindowSnapshot win)
    {
        // Cancel any in-flight right-down activation before minimizing/closing/switching so they never race on mpv
        if (actions.Count > 0 && actions[0].Type is ActionType.MinimizeWindow or ActionType.CloseWindow or ActionType.ActivatePrevWindow)
            CancelPendingRightDownActivation();

        if (ExecuteActionsOverride != null)
            ExecuteActionsOverride(actions, win);
        else
            Task.Run(() => _executor.ExecuteChainAsync(actions, win));
    }

    private void CancelPendingRightDownActivation()
    {
        var prev = Interlocked.Exchange(ref _rightDownActivateCts, null);
        if (prev != null)
        {
            try { prev.Cancel(); } catch { }
            prev.Dispose();
        }
    }

    private bool HandleRightButtonUp(Win32Api.POINT pt, AppConfig cfg)
    {
        if (!_isRightGestureActive) return false;

        _recogTimer.Stop();
        _trailTimer.Stop();
        _pendingTrailPts.Clear();
        bool wasTimedOut = _recognizer.TimedOut;

        // Safety fallback for OnLeftUp mode: if user releases Right Button a few ms before releasing Left Button, still fire cleanly!
        if (_pendingRockerRule != null)
        {
            var rule = _pendingRockerRule;
            var rPt = _pendingRockerPoint;
            _pendingRockerRule = null;
            _executedInCurrentSession = true;
            _isRightGestureActive = false;
            TrailCleared?.Invoke();
            HudHidden?.Invoke();
            FireRockerRule(rule, rPt, cfg);
            return true;
        }

        if (!wasTimedOut && !_executedInCurrentSession)
        {
            ProcessRecognitionStep(pt, buttonReleased: true);
        }

        _isRightGestureActive = false;
        TrailCleared?.Invoke();
        HudHidden?.Invoke();

        if (wasTimedOut)
        {
            return cfg.Engine.TimeoutAction != TimeoutBehavior.NativeRightDrag;
        }

        var win = _targetWindow ?? WindowTrackerService.CaptureAtPoint(pt, cfg.Engine.ActiveAsTarget);
        string seq = _recognizer.Sequence;

        if (!_executedInCurrentSession && !string.IsNullOrEmpty(seq))
        {
            var rule = FindGestureRule(cfg, GestureTriggerKind.RightDragDirections, seq, _targetGroup?.Id);
            if (rule != null)
            {
                _executedInCurrentSession = true;
                _log.Info("Gesture", $"触发手势 [{GestureRecognizer.FormatSequenceArrows(seq)}] -> {rule.Name} (目标: {win.ProcessName})");
                DispatchActions(rule.Actions, win);
                return true;
            }
        }

        if (!_executedInCurrentSession)
        {
            bool shouldEmulateRightClick = !cfg.Engine.PreventContextMenuOnUnmatched
                || (!_recognizer.HasMovedPastTrailStart && string.IsNullOrEmpty(seq));
            if (shouldEmulateRightClick && !SkipLiveEnvironmentChecks)
            {
                int sx = _recognizer.StartX, sy = _recognizer.StartY;
                int ex = pt.X, ey = pt.Y;
                Task.Run(() => ActionExecutor.EmulateNativeRightClick(sx, sy, ex, ey));
            }
        }

        return true;
    }

    private bool HandleMouseWheel(Win32Api.MSLLHOOKSTRUCT data, AppConfig cfg)
    {
        short delta = unchecked((short)((data.mouseData >> 16) & 0xFFFF));
        if (delta == 0) return false;
        bool wheelUp = delta > 0;

        if (_isRightGestureActive && !_recognizer.TimedOut)
        {
            var kind = wheelUp ? GestureTriggerKind.RightPlusWheelUp : GestureTriggerKind.RightPlusWheelDown;
            string pat = wheelUp ? "WU" : "WD";
            var rule = FindGestureRule(cfg, kind, pat, _targetGroup?.Id);
            if (rule != null)
            {
                _executedInCurrentSession = true;
                _trailTimer.Stop();
                _pendingTrailPts.Clear();
                TrailCleared?.Invoke();
                var win = _targetWindow ?? WindowTrackerService.CaptureForeground();
                if (cfg.Visual.ShowHud)
                    HudUpdated?.Invoke(data.pt.X, data.pt.Y, GestureRecognizer.FormatSequenceArrows(pat, kind), rule.Name, true, false);
                _log.Info("Gesture", $"触发滚轮组合手势 [{pat}] -> {rule.Name}");
                DispatchActions(rule.Actions, win);
                return true;
            }
            return false;
        }

        if (cfg.Taskbar.WheelVolumeControl && WindowTrackerService.IsOverTaskbar(data.pt, out _))
        {
            Task.Run(() => ActionExecutor.SendVolumeKey(wheelUp ? ActionType.SystemVolumeUp : ActionType.SystemVolumeDown));
            return true;
        }

        var edge = GestureRecognizer.DetectScreenEdge(data.pt, cfg.Engine.EdgeMarginPx, cfg.Engine.CornerSizePx);
        if (edge != null)
        {
            var evKind = wheelUp ? EdgeEventKind.WheelUp : EdgeEventKind.WheelDown;
            var edgeRule = cfg.EdgeTriggers.FirstOrDefault(r => r.Enabled && r.Zone == edge.Value && r.Event == evKind);
            if (edgeRule != null)
            {
                var win = WindowTrackerService.CaptureForeground();
                _log.Info("Edge", $"触发边缘动作 [{edge.Value}/{evKind}] -> {edgeRule.Name}");
                Task.Run(() => _executor.ExecuteChainAsync(edgeRule.Actions, win));
                return true;
            }
        }

        return false;
    }

    private bool HandleMiddleButtonDown(Win32Api.POINT pt, AppConfig cfg)
    {
        if (_isRightGestureActive) return false;

        if (cfg.Taskbar.MiddleClickEmptyMute && WindowTrackerService.IsOverTaskbar(pt, out bool isEmpty) && isEmpty)
        {
            _log.Info("Taskbar", "任务栏空白区中键：切换系统静音");
            Task.Run(() => ActionExecutor.SendVolumeKey(ActionType.SystemVolumeMute));
            return true;
        }

        var edge = GestureRecognizer.DetectScreenEdge(pt, cfg.Engine.EdgeMarginPx, cfg.Engine.CornerSizePx);
        if (edge != null)
        {
            var edgeRule = cfg.EdgeTriggers.FirstOrDefault(r => r.Enabled && r.Zone == edge.Value && r.Event == EdgeEventKind.MiddleClick);
            if (edgeRule != null)
            {
                var win = WindowTrackerService.CaptureForeground();
                _log.Info("Edge", $"触发边缘动作 [{edge.Value}/MiddleClick] -> {edgeRule.Name}");
                Task.Run(() => _executor.ExecuteChainAsync(edgeRule.Actions, win));
                return true;
            }
        }

        return false;
    }

    private void UpdateHudForCurrentSequence(int x, int y)
    {
        string seq = _recognizer.Sequence;
        if (string.IsNullOrEmpty(seq)) return;

        if (string.Equals(seq, _hudSequence, StringComparison.Ordinal)) return;

        _hudSequence = seq;
        var rule = FindGestureRule(_configService.Current, GestureTriggerKind.RightDragDirections, seq, _targetGroup?.Id);
        HudUpdated?.Invoke(x, y, GestureRecognizer.FormatSequenceArrows(seq), rule?.Name ?? string.Empty, rule != null, true);
    }

    public static GestureRule? FindGestureRule(AppConfig cfg, GestureTriggerKind kind, string pattern, string? targetGroupId)
    {
        if (!string.IsNullOrEmpty(targetGroupId))
        {
            var specific = cfg.Gestures.FirstOrDefault(g =>
                g.Enabled
                && g.TriggerKind == kind
                && string.Equals(g.TargetGroupId, targetGroupId, StringComparison.OrdinalIgnoreCase)
                && GestureRecognizer.PatternEquals(g.Pattern, pattern));
            if (specific != null) return specific;
        }

        return cfg.Gestures.FirstOrDefault(g =>
            g.Enabled
            && g.TriggerKind == kind
            && string.IsNullOrEmpty(g.TargetGroupId)
            && GestureRecognizer.PatternEquals(g.Pattern, pattern));
    }

    /// <summary>Resets any in-flight gesture state (e.g., on screen lock, sleep resume, or UAC transition).</summary>
    public void ResetState()
    {
        CancelPendingRightDownActivation();
        _recogTimer.Stop();
        _trailTimer.Stop();
        _pendingTrailPts.Clear();
        _isRightGestureActive = false;
        _executedInCurrentSession = false;
        _swallowNextLeftUp = false;
        _pendingRockerRule = null;
        _hudSequence = string.Empty;
        TrailCleared?.Invoke();
        HudHidden?.Invoke();
    }

    public void Dispose()
    {
        CancelPendingRightDownActivation();
        _recogTimer.Dispose();
        _trailTimer.Dispose();
    }
}
