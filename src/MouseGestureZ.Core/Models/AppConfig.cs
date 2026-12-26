using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace MouseGestureZ.Models;

public sealed class AppConfig
{
    public int SchemaVersion { get; set; } = 1;
    public EngineSettings Engine { get; set; } = new();
    public VisualSettings Visual { get; set; } = new();
    public TaskbarSettings Taskbar { get; set; } = new();
    public StartupSettings Startup { get; set; } = new();
    public List<TargetRule> IgnoreTargets { get; set; } = new();
    public List<TargetGroup> TargetGroups { get; set; } = new();
    public List<GestureRule> Gestures { get; set; } = new();
    public List<HotkeyRule> Hotkeys { get; set; } = new();
    public List<EdgeTriggerRule> EdgeTriggers { get; set; } = new();

    /// <summary>
    /// A hand-edited file may contain explicit nulls ("Gestures": null). Fill them in once after loading, so that the
    /// mouse hook never has to deal with them.
    /// </summary>
    public void EnsureComplete()
    {
        Engine ??= new();
        Engine.ActivateExcludeClasses ??= new();
        Visual ??= new();
        Taskbar ??= new();
        Startup ??= new();
        IgnoreTargets = WithoutNulls(IgnoreTargets);
        TargetGroups = WithoutNulls(TargetGroups);
        Gestures = WithoutNulls(Gestures);
        Hotkeys = WithoutNulls(Hotkeys);
        EdgeTriggers = WithoutNulls(EdgeTriggers);
        foreach (var g in TargetGroups) g.Rules = WithoutNulls(g.Rules);
        foreach (var g in Gestures) g.Actions = WithoutNulls(g.Actions);
        foreach (var h in Hotkeys) h.Actions = WithoutNulls(h.Actions);
        foreach (var t in EdgeTriggers) t.Actions = WithoutNulls(t.Actions);

        // Clamp numeric bounds so hand-edited or imported config.json can never crash timers or renderers
        Engine.IntervalMs = Math.Clamp(Engine.IntervalMs, 5, 100);
        Engine.ThresholdPx = Math.Clamp(Engine.ThresholdPx, 10, 400);
        Engine.LongThresholdX = Math.Clamp(Engine.LongThresholdX, 100, 3000);
        Engine.LongThresholdY = Math.Clamp(Engine.LongThresholdY, 100, 3000);
        Engine.LongThreshold8Dir = Math.Clamp(Engine.LongThreshold8Dir, 100, 3000);
        Engine.TimeoutThresholdPx = Math.Clamp(Engine.TimeoutThresholdPx, 0, 100);
        Engine.TimeoutMs = Math.Clamp(Engine.TimeoutMs, 0, 10000);
        Engine.DiagonalAngleDefault = Math.Clamp(Engine.DiagonalAngleDefault, 5.0, 40.0);
        Engine.DiagonalAngleAfterCardinal = Math.Clamp(Engine.DiagonalAngleAfterCardinal, 5.0, 40.0);
        Engine.DiagonalAngleAfterDiagonal = Math.Clamp(Engine.DiagonalAngleAfterDiagonal, 5.0, 40.0);
        Engine.EdgeMarginPx = Math.Clamp(Engine.EdgeMarginPx, 1, 20);
        Engine.CornerSizePx = Math.Clamp(Engine.CornerSizePx, 4, 100);

        Visual.TrailWidth = double.IsFinite(Visual.TrailWidth) ? Math.Clamp(Visual.TrailWidth, 1.0, 20.0) : 3.5;
        Visual.TrailStartMovePx = Math.Clamp(Visual.TrailStartMovePx, 0, 100);
        Visual.HudCursorMargin = Math.Clamp(Visual.HudCursorMargin, 0, 100);
        Visual.HudCornerRadius = double.IsFinite(Visual.HudCornerRadius) ? Math.Clamp(Visual.HudCornerRadius, 0.0, 24.0) : 10.0;
        Visual.HudFontSize = double.IsFinite(Visual.HudFontSize) ? Math.Clamp(Visual.HudFontSize, 9.0, 32.0) : 13.0;
        Visual.OsdDurationMs = Math.Clamp(Visual.OsdDurationMs, 400, 10000);
    }

    private static List<T> WithoutNulls<T>(List<T>? list) where T : class
    {
        if (list == null) return new();
        list.RemoveAll(x => x == null);
        return list;
    }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TimeoutBehavior
{
    NativeRightDrag,
    CancelSilently
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RockerTriggerMode
{
    /// <summary>Exact original MouseGestureZ RB_LB__ feel: show HUD preview on Left Down, confirm &amp; execute on Left Up (with early Right-Up safety).</summary>
    OnLeftUp,
    /// <summary>Instant rapid-fire: execute immediately on Left Down.</summary>
    OnLeftDown
}

public sealed class EngineSettings
{
    public bool Enabled { get; set; } = true;
    public bool EightDirections { get; set; } = false;
    public bool ActiveAsTarget { get; set; } = false;
    public bool ActivateOnRightDown { get; set; } = true;
    public List<string> ActivateExcludeClasses { get; set; } = new() { "Chrome_WidgetWin_2" };

    /// <summary>False = physical pixels (exact MGL AHK match on 4K 175% DPI); True = scale by monitor DPI.</summary>
    public bool UseDpiScaling { get; set; } = false;

    public int IntervalMs { get; set; } = 20;
    public int ThresholdPx { get; set; } = 60;
    public int LongThresholdX { get; set; } = 800;
    public int LongThresholdY { get; set; } = 600;
    public int LongThreshold8Dir { get; set; } = 700;
    public int TimeoutThresholdPx { get; set; } = 12;
    public int TimeoutMs { get; set; } = 1000;
    public TimeoutBehavior TimeoutAction { get; set; } = TimeoutBehavior.NativeRightDrag;
    public RockerTriggerMode RockerLeftTrigger { get; set; } = RockerTriggerMode.OnLeftUp;

    /// <summary>False = exact MGL PrvntCtxtMenu=0 (emulate right-click if no gesture matched); True = suppress menu after drag.</summary>
    public bool PreventContextMenuOnUnmatched { get; set; } = false;

    /// <summary>8-direction diagonal half-angle in degrees (default 22.5° = MGL ORange3).</summary>
    public double DiagonalAngleDefault { get; set; } = 22.5;
    public double DiagonalAngleAfterCardinal { get; set; } = 22.5;
    public double DiagonalAngleAfterDiagonal { get; set; } = 22.5;

    public bool AutoIgnoreFullscreenGames { get; set; } = true;
    public bool ExplorerIconPassThrough { get; set; } = true;
    public int EdgeMarginPx { get; set; } = 2;
    public int CornerSizePx { get; set; } = 24;

    public void ApplyClassicMglFeel()
    {
        EightDirections = false;
        ActiveAsTarget = false;
        ActivateOnRightDown = true;
        UseDpiScaling = false;
        IntervalMs = 20;
        ThresholdPx = 60;
        LongThresholdX = 800;
        LongThresholdY = 600;
        LongThreshold8Dir = 700;
        TimeoutThresholdPx = 12;
        TimeoutMs = 1000;
        TimeoutAction = TimeoutBehavior.NativeRightDrag;
        RockerLeftTrigger = RockerTriggerMode.OnLeftUp;
        PreventContextMenuOnUnmatched = false;
        DiagonalAngleDefault = 22.5;
        DiagonalAngleAfterCardinal = 22.5;
        DiagonalAngleAfterDiagonal = 22.5;
        ExplorerIconPassThrough = true;
    }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VisualPreset
{
    FluentModern,
    ClassicMgl
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum HudPositionMode
{
    FollowCursor,
    ScreenCenter
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AppThemeMode
{
    System,
    Light,
    Dark
}

public sealed class VisualSettings
{
    public AppThemeMode Theme { get; set; } = AppThemeMode.System;
    public VisualPreset Preset { get; set; } = VisualPreset.FluentModern;

    public bool ShowTrail { get; set; } = true;
    public string TrailColor { get; set; } = "#0078D4";
    public byte TrailOpacity { get; set; } = 220;
    public double TrailWidth { get; set; } = 3.5;
    public int TrailStartMovePx { get; set; } = 10;

    public bool ShowHud { get; set; } = true;
    public HudPositionMode HudPosition { get; set; } = HudPositionMode.FollowCursor;
    public int HudCursorMargin { get; set; } = 16;
    public string HudBackgroundColor { get; set; } = "#1E1E1E";
    public byte HudBackgroundOpacity { get; set; } = 215;
    public string HudForegroundColor { get; set; } = "#FFFFFF";
    public string HudUnmatchedColor { get; set; } = "#9E9E9E";
    public string HudBorderColor { get; set; } = "#40FFFFFF";
    public double HudCornerRadius { get; set; } = 10;
    public string HudFontFamily { get; set; } = "Microsoft YaHei UI";
    public double HudFontSize { get; set; } = 13;

    public bool ShowOsdToast { get; set; } = true;
    public int OsdDurationMs { get; set; } = 1400;

    /// <summary>The preset these settings are still identical to, or null once any value has been customized.</summary>
    public VisualPreset? MatchingPreset()
    {
        foreach (var preset in Enum.GetValues<VisualPreset>())
        {
            var p = new VisualSettings();
            p.ApplyPreset(preset);
            if (SameColor(TrailColor, p.TrailColor) && TrailOpacity == p.TrailOpacity
                && Math.Abs(TrailWidth - p.TrailWidth) < 0.01 && TrailStartMovePx == p.TrailStartMovePx
                && HudPosition == p.HudPosition && HudCursorMargin == p.HudCursorMargin
                && SameColor(HudBackgroundColor, p.HudBackgroundColor) && HudBackgroundOpacity == p.HudBackgroundOpacity
                && SameColor(HudForegroundColor, p.HudForegroundColor) && SameColor(HudUnmatchedColor, p.HudUnmatchedColor)
                && SameColor(HudBorderColor, p.HudBorderColor) && Math.Abs(HudCornerRadius - p.HudCornerRadius) < 0.01
                && string.Equals(HudFontFamily, p.HudFontFamily, StringComparison.OrdinalIgnoreCase)
                && Math.Abs(HudFontSize - p.HudFontSize) < 0.01)
            {
                return preset;
            }
        }
        return null;

        static bool SameColor(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    public void ApplyPreset(VisualPreset preset)
    {
        Preset = preset;
        if (preset == VisualPreset.ClassicMgl)
        {
            ShowTrail = true;
            TrailColor = "#0000FF";
            TrailOpacity = 255;
            TrailWidth = 3.0;
            TrailStartMovePx = 10;
            ShowHud = true;
            HudPosition = HudPositionMode.FollowCursor;
            HudCursorMargin = 14;
            HudBackgroundColor = "#000000";
            HudBackgroundOpacity = 220;
            HudForegroundColor = "#FFFFFF";
            HudUnmatchedColor = "#7F7F7F";
            HudBorderColor = "#00000000";
            HudCornerRadius = 3;
            HudFontFamily = "Microsoft YaHei";
            HudFontSize = 12;
        }
        else
        {
            ShowTrail = true;
            TrailColor = "#0078D4";
            TrailOpacity = 220;
            TrailWidth = 3.5;
            TrailStartMovePx = 10;
            ShowHud = true;
            HudPosition = HudPositionMode.FollowCursor;
            HudCursorMargin = 16;
            HudBackgroundColor = "#202020";
            HudBackgroundOpacity = 215;
            HudForegroundColor = "#FFFFFF";
            HudUnmatchedColor = "#A0A0A0";
            HudBorderColor = "#45FFFFFF";
            HudCornerRadius = 10;
            HudFontFamily = "Microsoft YaHei UI";
            HudFontSize = 13;
        }
    }
}

public sealed class TaskbarSettings
{
    public bool WheelVolumeControl { get; set; } = true;
    public bool MiddleClickEmptyMute { get; set; } = true;
}

public sealed class StartupSettings
{
    public bool StartMinimizedToTray { get; set; } = true;
    public bool RunAsAdminOnStartup { get; set; } = true;
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TargetMatchKind
{
    ProcessName,
    WindowClass,
    WindowTitleRegex
}

public sealed class TargetRule
{
    public TargetMatchKind Kind { get; set; } = TargetMatchKind.ProcessName;
    public string Value { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
}

public sealed class TargetGroup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = string.Empty;
    public List<TargetRule> Rules { get; set; } = new();
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GestureTriggerKind
{
    RightDragDirections,
    RightPlusLeftClick,
    RightPlusWheelUp,
    RightPlusWheelDown
}

public sealed class GestureRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public GestureTriggerKind TriggerKind { get; set; } = GestureTriggerKind.RightDragDirections;

    /// <summary>For RightDragDirections: e.g. "RU", "RD", "L", "R", "U", "D", "DU", or 8-dir "1"-"9".</summary>
    public string Pattern { get; set; } = string.Empty;

    /// <summary>Null or empty means Default (all non-ignored apps).</summary>
    public string? TargetGroupId { get; set; }

    public List<ActionStep> Actions { get; set; } = new();
}

public sealed class HotkeyRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;

    /// <summary>Human-readable combo, e.g. "Ctrl+Win+Z", "Ctrl+G", "Alt+Q", "Ctrl+Shift+X".</summary>
    public string KeyCombo { get; set; } = string.Empty;

    /// <summary>Null or empty means Global.</summary>
    public string? TargetGroupId { get; set; }

    public List<ActionStep> Actions { get; set; } = new();
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ScreenEdgeZone
{
    Left,
    Right,
    Top,
    Bottom,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum EdgeEventKind
{
    WheelUp,
    WheelDown,
    MiddleClick
}

public sealed class EdgeTriggerRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; } = false;
    public ScreenEdgeZone Zone { get; set; } = ScreenEdgeZone.Left;
    public EdgeEventKind Event { get; set; } = EdgeEventKind.WheelUp;
    public List<ActionStep> Actions { get; set; } = new();
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ActionType
{
    SendKeys,
    ActivatePrevWindow,
    MinimizeWindow,
    MaximizeOrRestoreWindow,
    CloseWindow,
    ToggleTopMost,
    AdjustWindowOpacity,
    CenterResetWindow,
    CopyWindowPath,
    ToggleAppMute,
    SystemVolumeUp,
    SystemVolumeDown,
    SystemVolumeMute,
    LaunchOrActivateApp,
    LaunchGamingBox,
    ProcessToggleSuspend,
    ProcessRestart,
    RunCommand,
    ShowOsdToast,
    Delay
}

public sealed class ActionStep
{
    public ActionType Type { get; set; } = ActionType.SendKeys;

    /// <summary>
    /// Primary parameter depending on ActionType:
    /// - SendKeys: e.g. "Ctrl+W", "Alt+Left", "Ctrl+Shift+T", "F5", "Ctrl+Alt+A"
    /// - LaunchOrActivateApp: executable path or window title pattern
    /// - RunCommand: executable / "powershell" / "cmd"
    /// - AdjustWindowOpacity: delta in percent (e.g. "+10", "-10", "reset")
    /// - CenterResetWindow: optional "WxH" or "80%" (empty = 75% screen centered)
    /// - ShowOsdToast: message text (supports {exe}, {title}, {hwnd}, {processPath}, {clipboard})
    /// - Delay: milliseconds as string
    /// </summary>
    public string Param1 { get; set; } = string.Empty;

    /// <summary>
    /// Secondary parameter:
    /// - RunCommand: arguments (supports {exe}, {title}, {hwnd}, {processPath}, {clipboard})
    /// - LaunchOrActivateApp: optional arguments or window match title/exe
    /// </summary>
    public string Param2 { get; set; } = string.Empty;

    /// <summary>Extra boolean flag (e.g. RunCommand hidden/silent execution).</summary>
    public bool Flag { get; set; } = true;
}
