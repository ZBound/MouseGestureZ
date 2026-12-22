using System.Collections.Generic;

namespace MouseGestureZ.Models;

public static class DefaultConfigFactory
{
    public const string GroupBrowserId = "browser";
    public const string GroupDopusId = "dopus";
    public const string GroupExplorerId = "explorer";

    public static AppConfig CreateDefault()
    {
        var cfg = new AppConfig();
        cfg.Engine.ApplyClassicMglFeel();
        cfg.Visual.ApplyPreset(VisualPreset.FluentModern);

        // Migrated from original MouseGestureZ.ini [忽略目标]
        string[] ignoreClasses =
        {
            "sgaWindow", "UnityWndClass", "BGI - Main window", "AliceRunWindowClass",
            "Sys40WindowClass", "STEINS;GATE 0", "GLFW30", "TVPMainWindow",
            "Valve001", "SDL_app", "UnrealWindow",
            "Window_Magpie_967EB565-6F73-4E94-AE53-00CC42592A22"
        };
        foreach (var cls in ignoreClasses)
        {
            cfg.IgnoreTargets.Add(new TargetRule
            {
                Kind = TargetMatchKind.WindowClass,
                Value = cls,
                Note = "原 MouseGestureZ 忽略规则"
            });
        }

        // Migrated Target Groups (browser list merged from MouseGestureZ.ini + 浏览器恢复与游戏盒子.ahk)
        var browserGroup = new TargetGroup { Id = GroupBrowserId, Name = "浏览器" };
        string[] browserExes =
        {
            "chrome.exe", "msedge.exe", "firefox.exe", "DocBox.exe", "iexplore.exe",
            "brave.exe", "vivaldi.exe", "opera.exe", "opera_gx.exe", "arc.exe",
            "zen.exe", "360se.exe", "360chrome.exe", "360chromex.exe",
            "qqbrowser.exe", "sogouexplorer.exe", "liebao.exe", "maxthon.exe"
        };
        foreach (var exe in browserExes)
            browserGroup.Rules.Add(new TargetRule { Kind = TargetMatchKind.ProcessName, Value = exe });
        browserGroup.Rules.Add(new TargetRule { Kind = TargetMatchKind.WindowClass, Value = "Chrome_WidgetWin_1" });
        cfg.TargetGroups.Add(browserGroup);

        cfg.TargetGroups.Add(new TargetGroup
        {
            Id = GroupDopusId,
            Name = "Directory Opus",
            Rules = new List<TargetRule>
            {
                new() { Kind = TargetMatchKind.WindowClass, Value = "dopus.lister" }
            }
        });

        cfg.TargetGroups.Add(new TargetGroup
        {
            Id = GroupExplorerId,
            Name = "资源管理器",
            Rules = new List<TargetRule>
            {
                new() { Kind = TargetMatchKind.WindowClass, Value = "CabinetWClass" },
                new() { Kind = TargetMatchKind.WindowClass, Value = "ExploreWClass" },
                new() { Kind = TargetMatchKind.WindowClass, Value = "Progman" },
                new() { Kind = TargetMatchKind.WindowClass, Value = "WorkerW" }
            }
        });

        // Migrated Gestures from MouseGestureZ.ini
        cfg.Gestures.AddRange(new[]
        {
            new GestureRule
            {
                Id = "g_close_tab", Name = "关闭标签页 (Ctrl+W)",
                TriggerKind = GestureTriggerKind.RightPlusLeftClick, Pattern = "LB",
                TargetGroupId = GroupBrowserId,
                Actions = new() { new ActionStep { Type = ActionType.SendKeys, Param1 = "Ctrl+W" } }
            },
            new GestureRule
            {
                Id = "g_close_win", Name = "关闭窗口",
                TriggerKind = GestureTriggerKind.RightPlusLeftClick, Pattern = "LB",
                TargetGroupId = null,
                Actions = new() { new ActionStep { Type = ActionType.CloseWindow } }
            },
            new GestureRule
            {
                Id = "g_back", Name = "后退",
                TriggerKind = GestureTriggerKind.RightDragDirections, Pattern = "L",
                Actions = new() { new ActionStep { Type = ActionType.SendKeys, Param1 = "Alt+Left" } }
            },
            new GestureRule
            {
                Id = "g_forward", Name = "前进",
                TriggerKind = GestureTriggerKind.RightDragDirections, Pattern = "R",
                Actions = new() { new ActionStep { Type = ActionType.SendKeys, Param1 = "Alt+Right" } }
            },
            new GestureRule
            {
                Id = "g_home", Name = "跳至文首",
                TriggerKind = GestureTriggerKind.RightDragDirections, Pattern = "U",
                Actions = new() { new ActionStep { Type = ActionType.SendKeys, Param1 = "Ctrl+Home" } }
            },
            new GestureRule
            {
                Id = "g_end", Name = "跳至文末",
                TriggerKind = GestureTriggerKind.RightDragDirections, Pattern = "D",
                Actions = new() { new ActionStep { Type = ActionType.SendKeys, Param1 = "Ctrl+End" } }
            },
            new GestureRule
            {
                Id = "g_prev_win", Name = "激活前一个窗口",
                TriggerKind = GestureTriggerKind.RightDragDirections, Pattern = "RU",
                Actions = new() { new ActionStep { Type = ActionType.ActivatePrevWindow } }
            },
            new GestureRule
            {
                Id = "g_minimize", Name = "最小化",
                TriggerKind = GestureTriggerKind.RightDragDirections, Pattern = "RD",
                Actions = new() { new ActionStep { Type = ActionType.MinimizeWindow } }
            },
            new GestureRule
            {
                Id = "g_screenshot", Name = "按 Ctrl+Alt+A",
                TriggerKind = GestureTriggerKind.RightDragDirections, Pattern = "UR",
                Actions = new() { new ActionStep { Type = ActionType.SendKeys, Param1 = "Ctrl+Alt+A" } }
            },
            new GestureRule
            {
                Id = "g_refresh_browser", Name = "刷新 (F5)",
                TriggerKind = GestureTriggerKind.RightDragDirections, Pattern = "DU",
                TargetGroupId = GroupBrowserId,
                Actions = new() { new ActionStep { Type = ActionType.SendKeys, Param1 = "F5" } }
            },
            new GestureRule
            {
                Id = "g_refresh_dopus", Name = "刷新 (F5)",
                TriggerKind = GestureTriggerKind.RightDragDirections, Pattern = "DU",
                TargetGroupId = GroupDopusId,
                Actions = new() { new ActionStep { Type = ActionType.SendKeys, Param1 = "F5" } }
            },
            // Optional right+wheel examples (disabled by default so original behavior isn't altered unless user enables)
            new GestureRule
            {
                Id = "g_wheel_prev_tab", Name = "右键+滚轮上：上一标签页", Enabled = false,
                TriggerKind = GestureTriggerKind.RightPlusWheelUp, Pattern = "WU",
                TargetGroupId = GroupBrowserId,
                Actions = new() { new ActionStep { Type = ActionType.SendKeys, Param1 = "Ctrl+PageUp" } }
            },
            new GestureRule
            {
                Id = "g_wheel_next_tab", Name = "右键+滚轮下：下一标签页", Enabled = false,
                TriggerKind = GestureTriggerKind.RightPlusWheelDown, Pattern = "WD",
                TargetGroupId = GroupBrowserId,
                Actions = new() { new ActionStep { Type = ActionType.SendKeys, Param1 = "Ctrl+PageDown" } }
            }
        });

        // Migrated Hotkeys from 浏览器恢复与游戏盒子.ahk + Shift+Ctrl+X 置顶
        cfg.Hotkeys.AddRange(new[]
        {
            new HotkeyRule
            {
                Id = "hk_restore_tab", Name = "浏览器恢复刚关闭的网页", Enabled = true,
                KeyCombo = "Ctrl+Win+Z", TargetGroupId = GroupBrowserId,
                Actions = new() { new ActionStep { Type = ActionType.SendKeys, Param1 = "Ctrl+Shift+T" } }
            },
            new HotkeyRule
            {
                Id = "hk_gamingbox", Name = "打开 / 唤出小米游戏盒子", Enabled = true,
                KeyCombo = "Ctrl+G", TargetGroupId = null,
                Actions = new() { new ActionStep { Type = ActionType.LaunchGamingBox } }
            },
            new HotkeyRule
            {
                Id = "hk_app_mute", Name = "静音 / 恢复当前前台应用", Enabled = true,
                KeyCombo = "Alt+Q", TargetGroupId = null,
                Actions = new() { new ActionStep { Type = ActionType.ToggleAppMute } }
            },
            new HotkeyRule
            {
                Id = "hk_topmost", Name = "切换当前窗口置顶", Enabled = true,
                KeyCombo = "Ctrl+Shift+X", TargetGroupId = null,
                Actions = new() { new ActionStep { Type = ActionType.ToggleTopMost } }
            }
        });

        // Screen edge trigger templates (disabled by default, ready to toggle on)
        cfg.EdgeTriggers.AddRange(new[]
        {
            new EdgeTriggerRule
            {
                Id = "edge_left_wu", Name = "屏幕左边缘滚轮上：音量加", Enabled = false,
                Zone = ScreenEdgeZone.Left, Event = EdgeEventKind.WheelUp,
                Actions = new() { new ActionStep { Type = ActionType.SystemVolumeUp } }
            },
            new EdgeTriggerRule
            {
                Id = "edge_left_wd", Name = "屏幕左边缘滚轮下：音量减", Enabled = false,
                Zone = ScreenEdgeZone.Left, Event = EdgeEventKind.WheelDown,
                Actions = new() { new ActionStep { Type = ActionType.SystemVolumeDown } }
            },
            new EdgeTriggerRule
            {
                Id = "edge_top_mc", Name = "屏幕上边缘中键：切换前一个窗口", Enabled = false,
                Zone = ScreenEdgeZone.Top, Event = EdgeEventKind.MiddleClick,
                Actions = new() { new ActionStep { Type = ActionType.ActivatePrevWindow } }
            }
        });

        return cfg;
    }
}
