using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using MouseGestureZ.Models;
using MouseGestureZ.Native;
using MouseGestureZ.Overlays;
using MouseGestureZ.Services;
using Xunit;

namespace MouseGestureZ.Tests;

public class EngineTests
{
    private static LogService CreateTestLog() =>
        new(Path.Combine(Path.GetTempPath(), $"mgl_test_log_{Guid.NewGuid():N}.log"));

    [Fact]
    public void Recognizer_4Dir_MatchesExactMglSlidingAnchorFeel()
    {
        var settings = new EngineSettings();
        settings.ApplyClassicMglFeel();
        var rec = new GestureRecognizer();

        rec.Begin(500, 500, 1000, settings);
        // Move 59px right -> below 60px threshold, no direction yet
        var r1 = rec.Update(559, 500, 1020, settings, 10, false);
        Assert.False(r1.DirectionAdded);
        Assert.True(r1.TrailShouldStart);
        Assert.Equal("", r1.Sequence);

        // Move 60px right -> R
        var r2 = rec.Update(560, 500, 1040, settings, 10, false);
        Assert.True(r2.DirectionAdded);
        Assert.Equal("R", r2.Sequence);

        // Continue moving right another 100px (< LongThresholdX 800) -> deduplicated
        var r3 = rec.Update(660, 500, 1060, settings, 10, false);
        Assert.False(r3.DirectionAdded);
        Assert.Equal("R", r3.Sequence);

        // Turn up 60px from sliding anchor (660, 500) -> RU
        var r4 = rec.Update(660, 440, 1080, settings, 10, false);
        Assert.True(r4.DirectionAdded);
        Assert.Equal("RU", r4.Sequence);
    }

    [Fact]
    public void Recognizer_LongMovement_RepeatsDirectionAfterLongThreshold()
    {
        var settings = new EngineSettings();
        settings.ApplyClassicMglFeel();
        var rec = new GestureRecognizer();

        rec.Begin(100, 100, 0, settings);
        rec.Update(160, 100, 20, settings, 10, false); // R, plx=100, px=160
        var rMid = rec.Update(800, 100, 40, settings, 10, false); // |800-100|=700 < 800
        Assert.Equal("R", rMid.Sequence);

        var rLong = rec.Update(900, 100, 60, settings, 10, false); // |900-100|=800 >= 800
        Assert.True(rLong.DirectionAdded);
        Assert.Equal("RR", rLong.Sequence);
    }

    [Fact]
    public void Recognizer_Timeout_ResetsWithinDeadzoneAndTriggersAfterPause()
    {
        var settings = new EngineSettings();
        settings.ApplyClassicMglFeel();
        var rec = new GestureRecognizer();

        rec.Begin(300, 300, 1000, settings);
        // Stay within 12px deadzone for 5000ms -> should NOT time out
        var rDead = rec.Update(308, 305, 6000, settings, 10, false);
        Assert.False(rDead.TimedOutNow);
        Assert.False(rec.TimedOut);

        // Move 20px away (>= 12px), wait 1001ms -> times out
        rec.Update(320, 300, 6020, settings, 10, false);
        var rTimeout = rec.Update(320, 300, 7021, settings, 10, false);
        Assert.True(rTimeout.TimedOutNow);
        Assert.True(rec.TimedOut);
    }

    [Fact]
    public void Recognizer_8Dir_DetectsDiagonalsAndCardinals()
    {
        var settings = new EngineSettings { EightDirections = true, ThresholdPx = 60 };
        var rec = new GestureRecognizer();

        rec.Begin(500, 500, 0, settings);
        // Move (+50, -50) => dist ~70.7 >= 60, angle 45 deg => 9 (Up-Right)
        var r1 = rec.Update(550, 450, 20, settings, 10, false);
        Assert.True(r1.DirectionAdded);
        Assert.Equal("9", r1.Sequence);

        // Move (-50, -50) from (550,450) => 7 (Up-Left)
        var r2 = rec.Update(500, 400, 40, settings, 10, false);
        Assert.True(r2.DirectionAdded);
        Assert.Equal("97", r2.Sequence);
        Assert.Equal("↗ ↖", GestureRecognizer.FormatSequenceArrows(r2.Sequence));
    }

    [Fact]
    public void Recognizer_DpiScalingToggle_WorksAsExpected()
    {
        var rec = new GestureRecognizer();
        var physSettings = new EngineSettings { ThresholdPx = 60, UseDpiScaling = false };
        rec.Begin(0, 0, 0, physSettings, dpiScale: 1.75);
        Assert.Equal("R", rec.Update(60, 0, 20, physSettings, 10, false).Sequence);

        var dpiSettings = new EngineSettings { ThresholdPx = 60, UseDpiScaling = true };
        rec.Begin(0, 0, 0, dpiSettings, dpiScale: 1.75); // effective threshold = 105px
        Assert.Equal("", rec.Update(60, 0, 20, dpiSettings, 10, false).Sequence);
        Assert.Equal("R", rec.Update(106, 0, 40, dpiSettings, 10, false).Sequence);
    }

    [Fact]
    public void DetectScreenEdge_IdentifiesEdgesAndCorners()
    {
        Assert.Equal(ScreenEdgeZone.TopLeft, GestureRecognizer.DetectScreenEdgeInRect(0, 10, 0, 0, 1920, 1080, 2, 24));
        Assert.Equal(ScreenEdgeZone.Left, GestureRecognizer.DetectScreenEdgeInRect(1, 500, 0, 0, 1920, 1080, 2, 24));
        Assert.Equal(ScreenEdgeZone.Right, GestureRecognizer.DetectScreenEdgeInRect(1919, 500, 0, 0, 1920, 1080, 2, 24));
        Assert.Equal(ScreenEdgeZone.BottomRight, GestureRecognizer.DetectScreenEdgeInRect(1918, 1070, 0, 0, 1920, 1080, 2, 24));
        Assert.Null(GestureRecognizer.DetectScreenEdgeInRect(500, 500, 0, 0, 1920, 1080, 2, 24));
    }

    [Fact]
    public void DefaultConfig_PrioritizesTargetGroupOverDefault()
    {
        var cfg = DefaultConfigFactory.CreateDefault();

        var browserRule = GestureEngine.FindGestureRule(cfg, GestureTriggerKind.RightPlusLeftClick, "LB", DefaultConfigFactory.GroupBrowserId);
        Assert.NotNull(browserRule);
        Assert.Equal(ActionType.SendKeys, browserRule!.Actions[0].Type);
        Assert.Equal("Ctrl+W", browserRule.Actions[0].Param1);

        var defaultRule = GestureEngine.FindGestureRule(cfg, GestureTriggerKind.RightPlusLeftClick, "LB", null);
        Assert.NotNull(defaultRule);
        Assert.Equal(ActionType.CloseWindow, defaultRule!.Actions[0].Type);
    }

    [Fact]
    public void HotkeyParser_ParsesMigratedCombos()
    {
        Assert.True(HotkeyEngine.TryParseKeyCombo("Ctrl+Win+Z", out bool c, out bool a, out bool s, out bool w, out uint vk));
        Assert.True(c && w && !a && !s && vk == 'Z');

        Assert.True(HotkeyEngine.TryParseKeyCombo("Ctrl+Shift+X", out c, out a, out s, out w, out vk));
        Assert.True(c && s && !a && !w && vk == 'X');

        Assert.True(HotkeyEngine.TryParseKeyCombo("Alt+Q", out c, out a, out s, out w, out vk));
        Assert.True(a && !c && !s && !w && vk == 'Q');
    }

    [Fact]
    public void TemplateExpansion_And_VersionCompare_WorkCorrectly()
    {
        var snap = new WindowSnapshot(new IntPtr(12345), new IntPtr(12345), 99, "mpv.exe", @"E:\app2\mpv.exe", "mpv", "mpv", "Test Video");
        string expanded = ActionExecutor.ExpandTemplate("{exe}|{title}|{hwnd}|{processPath}|{clipboard}", snap, "CLIP");
        Assert.Equal(@"mpv.exe|Test Video|12345|E:\app2\mpv.exe|CLIP", expanded);

        Assert.True(ActionExecutor.CompareVersionStrings("2.10.1", "2.9.9") > 0);
        Assert.Equal(0, ActionExecutor.CompareVersionStrings("1.2", "1.2.0"));
    }

    [Fact]
    public void ConfigService_RoundTripAndDualPresetsWork()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"mgl_cfg_test_{Guid.NewGuid():N}.json");
        try
        {
            var svc = new ConfigService(CreateTestLog(), tmp);
            Assert.True(File.Exists(tmp));
            Assert.Equal(VisualPreset.FluentModern, svc.Current.Visual.Preset);
            Assert.Equal(RockerTriggerMode.OnLeftUp, svc.Current.Engine.RockerLeftTrigger);

            svc.Current.Visual.ApplyPreset(VisualPreset.ClassicMgl);
            Assert.Equal("#0000FF", svc.Current.Visual.TrailColor);
            Assert.Equal(14, svc.Current.Visual.HudCursorMargin);
            svc.Save();

            var svc2 = new ConfigService(CreateTestLog(), tmp);
            Assert.Equal(VisualPreset.ClassicMgl, svc2.Current.Visual.Preset);
            Assert.Equal("#0000FF", svc2.Current.Visual.TrailColor);
        }
        finally
        {
            try { File.Delete(tmp); } catch { }
        }
    }

    [Fact]
    public void ConfigService_CorruptJson_BacksUpOriginalAndFallsBackToDefaults()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"mgl_corrupt_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string cfgPath = Path.Combine(dir, "config.json");
        const string brokenContent = "{ \"Engine\": { invalid json !!!";

        try
        {
            File.WriteAllText(cfgPath, brokenContent);
            var svc = new ConfigService(CreateTestLog(), cfgPath);

            Assert.NotNull(svc.LastCorruptBackupPath);
            Assert.True(File.Exists(svc.LastCorruptBackupPath!));
            Assert.Equal(brokenContent, File.ReadAllText(svc.LastCorruptBackupPath!));
            Assert.NotEmpty(svc.Current.Gestures);
            Assert.Equal(VisualPreset.FluentModern, svc.Current.Visual.Preset);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void TrailRenderer_Format32bppPArgb_ProducesSmoothAntiAliasedAlphaEdges()
    {
        const int w = 160, h = 160;
        IntPtr buffer = Marshal.AllocHGlobal(w * h * 4);
        try
        {
            // Zero-fill backing buffer (matches CreateDIBSection initial zeroed pixels)
            byte[] zeros = new byte[w * h * 4];
            Marshal.Copy(zeros, 0, buffer, zeros.Length);

            using (var bmp = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, buffer))
            using (var g = Graphics.FromImage(bmp))
            using (var pen = new Pen(Color.FromArgb(255, 0, 120, 212), 6f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            })
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                GdiTrailOverlay.DrawQuadraticBezier(g, pen, new PointF(20, 130), new PointF(70, 25), new PointF(140, 120));
                g.Flush(FlushIntention.Sync);
            }

            byte[] pixels = new byte[w * h * 4];
            Marshal.Copy(buffer, pixels, 0, pixels.Length);

            int opaqueCoreCount = 0;
            var distinctEdgeAlphas = new HashSet<byte>();

            for (int i = 0; i < pixels.Length; i += 4)
            {
                byte b = pixels[i];
                byte g = pixels[i + 1];
                byte r = pixels[i + 2];
                byte a = pixels[i + 3];

                // Premultiplied alpha invariant required by UpdateLayeredWindow AC_SRC_ALPHA
                Assert.True(r <= a && g <= a && b <= a, $"Premultiplied alpha violation at byte {i}: BGRA=({b},{g},{r},{a})");

                if (a == 255) opaqueCoreCount++;
                else if (a > 0) distinctEdgeAlphas.Add(a);
            }

            Assert.True(opaqueCoreCount > 200, $"Expected >200 core stroke pixels, got {opaqueCoreCount}");
            Assert.True(distinctEdgeAlphas.Count >= 16, $"Expected smooth multi-level AA edge alpha gradient (>=16 levels), got {distinctEdgeAlphas.Count}");
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [Fact]
    public void GestureEngine_RockerOnLeftUp_ArmsOnDownAndFiresOnUp()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"mgl_eng_{Guid.NewGuid():N}.json");
        try
        {
            var log = CreateTestLog();
            var cfgSvc = new ConfigService(log, tmp);
            cfgSvc.Current.Engine.RockerLeftTrigger = RockerTriggerMode.OnLeftUp;
            using var tracker = new WindowTrackerService(log);
            var executor = new ActionExecutor(tracker, cfgSvc, log);
            using var engine = new GestureEngine(cfgSvc, tracker, executor, log)
            {
                SkipLiveEnvironmentChecks = true,
                WindowCaptureOverride = (_, _) => new WindowSnapshot(new IntPtr(10), new IntPtr(10), 100, "chrome.exe", "", "Chrome_WidgetWin_1", "Chrome_WidgetWin_1", "Tab")
            };

            var executed = new List<ActionType>();
            string lastHud = "";
            engine.ExecuteActionsOverride = (steps, _) => executed.Add(steps[0].Type);
            engine.HudUpdated += (_, _, arrows, name, _, _) => lastHud = $"{arrows}|{name}";

            var pt = new Win32Api.MSLLHOOKSTRUCT { pt = new Win32Api.POINT { X = 400, Y = 400 } };
            Assert.True(engine.HandleMouseMessage(Win32Api.WM_RBUTTONDOWN, pt));
            Assert.True(engine.HandleMouseMessage(Win32Api.WM_LBUTTONDOWN, pt));

            // OnLeftUp mode: HUD shows confirmation on LeftDown, but action MUST NOT fire yet
            Assert.Contains("右+左键", lastHud);
            Assert.Empty(executed);

            // Releasing Left triggers the action once
            Assert.True(engine.HandleMouseMessage(Win32Api.WM_LBUTTONUP, pt));
            Assert.Single(executed);
            Assert.Equal(ActionType.SendKeys, executed[0]);

            // Releasing Right finishes cleanly without firing a second time
            Assert.True(engine.HandleMouseMessage(Win32Api.WM_RBUTTONUP, pt));
            Assert.Single(executed);
        }
        finally
        {
            try { File.Delete(tmp); } catch { }
        }
    }

    [Fact]
    public void GestureEngine_RockerOnLeftUp_EarlyRightUpStillFires()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"mgl_eng_early_{Guid.NewGuid():N}.json");
        try
        {
            var log = CreateTestLog();
            var cfgSvc = new ConfigService(log, tmp);
            cfgSvc.Current.Engine.RockerLeftTrigger = RockerTriggerMode.OnLeftUp;
            using var tracker = new WindowTrackerService(log);
            var executor = new ActionExecutor(tracker, cfgSvc, log);
            using var engine = new GestureEngine(cfgSvc, tracker, executor, log)
            {
                SkipLiveEnvironmentChecks = true,
                WindowCaptureOverride = (_, _) => new WindowSnapshot(new IntPtr(20), new IntPtr(20), 200, "notepad.exe", "", "Notepad", "Notepad", "Doc")
            };

            var executed = new List<ActionType>();
            engine.ExecuteActionsOverride = (steps, _) => executed.Add(steps[0].Type);

            var pt = new Win32Api.MSLLHOOKSTRUCT { pt = new Win32Api.POINT { X = 400, Y = 400 } };
            Assert.True(engine.HandleMouseMessage(Win32Api.WM_RBUTTONDOWN, pt));
            Assert.True(engine.HandleMouseMessage(Win32Api.WM_LBUTTONDOWN, pt));
            Assert.Empty(executed);

            // User releases Right slightly BEFORE Left -> safety fallback still fires CloseWindow!
            Assert.True(engine.HandleMouseMessage(Win32Api.WM_RBUTTONUP, pt));
            Assert.Single(executed);
            Assert.Equal(ActionType.CloseWindow, executed[0]);

            // Subsequent LeftUp is swallowed and does NOT double-fire
            Assert.True(engine.HandleMouseMessage(Win32Api.WM_LBUTTONUP, pt));
            Assert.Single(executed);
        }
        finally
        {
            try { File.Delete(tmp); } catch { }
        }
    }

    [Fact]
    public void GestureEngine_RockerOnLeftDown_FiresImmediatelyAndResetStateClearsSession()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"mgl_eng_down_{Guid.NewGuid():N}.json");
        try
        {
            var log = CreateTestLog();
            var cfgSvc = new ConfigService(log, tmp);
            cfgSvc.Current.Engine.RockerLeftTrigger = RockerTriggerMode.OnLeftDown;
            using var tracker = new WindowTrackerService(log);
            var executor = new ActionExecutor(tracker, cfgSvc, log);
            using var engine = new GestureEngine(cfgSvc, tracker, executor, log)
            {
                SkipLiveEnvironmentChecks = true,
                WindowCaptureOverride = (_, _) => new WindowSnapshot(new IntPtr(20), new IntPtr(20), 200, "notepad.exe", "", "Notepad", "Notepad", "Doc")
            };

            var executed = new List<ActionType>();
            int clearedCount = 0;
            engine.ExecuteActionsOverride = (steps, _) => executed.Add(steps[0].Type);
            engine.TrailCleared += () => clearedCount++;

            var pt = new Win32Api.MSLLHOOKSTRUCT { pt = new Win32Api.POINT { X = 400, Y = 400 } };
            Assert.True(engine.HandleMouseMessage(Win32Api.WM_RBUTTONDOWN, pt));
            Assert.True(engine.HandleMouseMessage(Win32Api.WM_LBUTTONDOWN, pt));
            Assert.Single(executed);
            Assert.True(engine.HandleMouseMessage(Win32Api.WM_LBUTTONUP, pt));
            Assert.True(engine.HandleMouseMessage(Win32Api.WM_RBUTTONUP, pt));
            Assert.Single(executed);

            // ResetState recovery test (sleep/unlock mid-gesture)
            Assert.True(engine.HandleMouseMessage(Win32Api.WM_RBUTTONDOWN, pt));
            int prevCleared = clearedCount;
            engine.ResetState();
            Assert.Equal(prevCleared + 1, clearedCount);
            Assert.False(engine.HandleMouseMessage(Win32Api.WM_RBUTTONUP, pt));
        }
        finally
        {
            try { File.Delete(tmp); } catch { }
        }
    }

    [Fact]
    public void HotkeyEngine_SelectBestCandidateAndRefCountSuspension()
    {
        var globalRule = new HotkeyRule { Name = "Global", KeyCombo = "Alt+Q", TargetGroupId = null };
        var browserRule = new HotkeyRule { Name = "Browser", KeyCombo = "Alt+Q", TargetGroupId = "grp-browser" };

        Assert.Same(browserRule, HotkeyEngine.SelectBestCandidate(new[] { globalRule, browserRule }, "grp-browser"));
        Assert.Same(globalRule, HotkeyEngine.SelectBestCandidate(new[] { globalRule, browserRule }, "grp-other"));
        Assert.Null(HotkeyEngine.SelectBestCandidate(new[] { browserRule }, null));

        string tmp = Path.Combine(Path.GetTempPath(), $"mgl_hk_{Guid.NewGuid():N}.json");
        try
        {
            var log = CreateTestLog();
            var cfgSvc = new ConfigService(log, tmp);
            using var tracker = new WindowTrackerService(log);
            var hk = new HotkeyEngine(cfgSvc, new ActionExecutor(tracker, cfgSvc, log), log);

            Assert.False(hk.SuspendedForUiCapture);
            hk.SuspendedForUiCapture = true;
            hk.SuspendedForUiCapture = true;
            Assert.True(hk.SuspendedForUiCapture);
            hk.SuspendedForUiCapture = false;
            Assert.True(hk.SuspendedForUiCapture); // still 1 nested capture open
            hk.SuspendedForUiCapture = false;
            Assert.False(hk.SuspendedForUiCapture);
            hk.SuspendedForUiCapture = false; // underflow clamped to 0
            Assert.False(hk.SuspendedForUiCapture);
        }
        finally
        {
            try { File.Delete(tmp); } catch { }
        }
    }

    [Fact]
    public void RuleConflictChecker_DetectsDuplicateGestureAndNormalizedHotkey()
    {
        var cfg = DefaultConfigFactory.CreateDefault();

        // Duplicate right+left in Browser group -> detected
        var dupBrowserGesture = new GestureRule
        {
            Name = "Dup",
            TriggerKind = GestureTriggerKind.RightPlusLeftClick,
            Pattern = "lb",
            TargetGroupId = DefaultConfigFactory.GroupBrowserId
        };
        Assert.NotNull(RuleConflictChecker.FindGestureConflict(cfg, dupBrowserGesture));

        // Same rule editing itself -> NOT a conflict
        var selfEdit = cfg.Gestures[0];
        Assert.Null(RuleConflictChecker.FindGestureConflict(cfg, selfEdit));

        // Different group -> NOT a conflict
        var otherGroupGesture = new GestureRule
        {
            Name = "Other",
            TriggerKind = GestureTriggerKind.RightDragDirections,
            Pattern = "RU",
            TargetGroupId = DefaultConfigFactory.GroupBrowserId
        };
        Assert.Null(RuleConflictChecker.FindGestureConflict(cfg, otherGroupGesture));

        // Reordered hotkey modifiers ("Win+Ctrl+Z" vs existing "Ctrl+Win+Z") -> detected!
        var dupHotkey = new HotkeyRule
        {
            Name = "DupHK",
            KeyCombo = "Win+Ctrl+Z",
            TargetGroupId = DefaultConfigFactory.GroupBrowserId
        };
        Assert.NotNull(RuleConflictChecker.FindHotkeyConflict(cfg, dupHotkey));
    }

    [Fact]
    public void DaemonIpc_RoundTrip_DeliversCommandsOnIsolatedPipe()
    {
        string pipeName = $"MouseGestureZ_TestPipe_{Guid.NewGuid():N}";
        var received = new List<string>();
        using var allDone = new CountdownEvent(3);

        using var server = new DaemonIpcServer(cmd =>
        {
            lock (received) received.Add(cmd);
            allDone.Signal();
        }, pipeName);
        server.Start();

        // Brief wait for pipe listener to bind
        Thread.Sleep(50);

        Assert.True(DaemonIpcClient.SendCommand("RELOAD", 1000, pipeName));
        Assert.True(DaemonIpcClient.SendCommand("CAPTURE_START", 1000, pipeName));
        Assert.True(DaemonIpcClient.SendCommand("CAPTURE_END", 1000, pipeName));

        Assert.True(allDone.Wait(2000), "Timed out waiting for IPC commands");
        Assert.Equal(new[] { "RELOAD", "CAPTURE_START", "CAPTURE_END" }, received);
    }

    [Fact]
    public void FullscreenGameDetection_DoesNotBlock64GramMediaViewerOrDesktopApps()
    {
        // Exact observed 64Gram media viewer window properties: Qt6121QWindowIcon, borderless WS_POPUP, WS_EX_NOREDIRECTIONBITMAP, full monitor
        Assert.False(WindowTrackerService.EvaluateBorderlessFullscreenGame(
            className: "Qt6121QWindowIcon",
            processName: "64Gram.exe",
            style: 0x86080000L,
            exStyle: Win32Api.WS_EX_NOREDIRECTIONBITMAP,
            coversEntireMonitor: true,
            hasOwner: false,
            isD3dExclusiveForeground: false,
            isCursorClipped: false,
            hasGameRuntimeModule: false));

        // Similar desktop apps with borderless fullscreen media viewers / players / lightboxes
        string[][] nonGames =
        {
            new[] { "Qt5152QWindowIcon", "Telegram.exe" },
            new[] { "ImagePreviewWnd", "WeChat.exe" },
            new[] { "Qt660QWindowIcon", "Weixin.exe" },
            new[] { "PotPlayer64", "PotPlayerMini64.exe" },
            new[] { "MediaPlayerClassicW", "mpc-be64.exe" },
            new[] { "gdkWindowToplevel", "tsukimi.exe" },
            new[] { "dopus.viewpicframe", "dopus.exe" },
            new[] { "Chrome_WidgetWin_1", "QQ.exe" },
            new[] { "HwndWrapper[QuickLook;;1]", "QuickLook.exe" },
            new[] { "mpv", "mpv.exe" }
        };

        foreach (var pair in nonGames)
        {
            Assert.False(WindowTrackerService.EvaluateBorderlessFullscreenGame(
                pair[0], pair[1], 0x80000000L, 0, true, false, false, false, false),
                $"Should NOT block non-game app {pair[1]} ({pair[0]})");
        }

        // Even an unknown custom borderless viewer without game runtime modules or cursor clip must NOT be blocked
        Assert.False(WindowTrackerService.EvaluateBorderlessFullscreenGame(
            "CustomImageLightbox", "SomeViewer.exe", 0x80000000L, 0, true, false, false, false, false));

        // Translucent or owned popup overlay must NOT be blocked even with unknown class
        Assert.False(WindowTrackerService.EvaluateBorderlessFullscreenGame(
            "UnknownOverlay", "Overlay.exe", 0x80000000L, Win32Api.WS_EX_LAYERED, true, false, false, false, true));
        Assert.False(WindowTrackerService.EvaluateBorderlessFullscreenGame(
            "UnknownModal", "Modal.exe", 0x80000000L, 0, true, true, false, false, true));

        // Real fullscreen games MUST still be detected
        Assert.True(WindowTrackerService.EvaluateBorderlessFullscreenGame(
            "UnityWndClass", "SomeGame.exe", 0x80000000L, 0, true, false, false, false, false));
        Assert.True(WindowTrackerService.EvaluateBorderlessFullscreenGame(
            "CustomEngineWindow", "EldenGame.exe", 0x80000000L, 0, true, false, false, false, true));
        Assert.True(WindowTrackerService.EvaluateBorderlessFullscreenGame(
            "CustomFpsWindow", "Shooter.exe", 0x80000000L, 0, true, false, false, true, false));
        Assert.True(WindowTrackerService.EvaluateBorderlessFullscreenGame(
            "D3DExclusiveGame", "OldGame.exe", 0x80000000L, 0, false, false, true, false, false));

        // Game runtime module helper check
        Assert.True(WindowTrackerService.HasGameRuntimeModule(new[] { "kernel32.dll", "d3d12.dll" }));
        Assert.True(WindowTrackerService.HasGameRuntimeModule(new[] { "ntdll.dll", "oo2core_9_win64.dll" }));
        Assert.False(WindowTrackerService.HasGameRuntimeModule(new[] { "kernel32.dll", "d3d11.dll", "Qt6Gui.dll" }));
    }

    [Fact]
    public void WindowCollapseGuard_DetectsMpvTopLeftShrinkAndIgnoresNormalSizes()
    {
        var savedMpv = new Win32Api.RECT { Left = 412, Top = 115, Right = 412 + 1429, Bottom = 115 + 804 };

        // Exact observed mpv collapse at 175% DPI: (0,0) 236x64
        var collapsed175 = new Win32Api.RECT { Left = 0, Top = 0, Right = 236, Bottom = 64 };
        Assert.True(WindowTrackerService.IsCollapsedRestoreRect(collapsed175, savedMpv));

        // 100% DPI iconic minimum collapse: (0,0) 160x39
        var collapsed100 = new Win32Api.RECT { Left = 0, Top = 0, Right = 160, Bottom = 39 };
        Assert.True(WindowTrackerService.IsCollapsedRestoreRect(collapsed100, savedMpv));

        // Normal restored mpv window -> NOT collapsed
        var normalRestored = new Win32Api.RECT { Left = 412, Top = 115, Right = 412 + 1429, Bottom = 115 + 804 };
        Assert.False(WindowTrackerService.IsCollapsedRestoreRect(normalRestored, savedMpv));

        // Intentionally resized smaller player (e.g. 640x360) -> NOT collapsed
        var resizedNormal = new Win32Api.RECT { Left = 100, Top = 100, Right = 740, Bottom = 460 };
        Assert.False(WindowTrackerService.IsCollapsedRestoreRect(resizedNormal, savedMpv));

        // A genuinely tiny widget window (260x100) was already tiny before minimize -> NOT collapsed
        var tinyWidget = new Win32Api.RECT { Left = 50, Top = 50, Right = 310, Bottom = 150 };
        Assert.False(WindowTrackerService.IsCollapsedRestoreRect(collapsed175, tinyWidget));
    }

    [Fact]
    public void AppConfig_EnsureComplete_ClampsInvalidNumericValues()
    {
        var cfg = new AppConfig();
        cfg.Engine.IntervalMs = 0;
        cfg.Engine.ThresholdPx = -50;
        cfg.Engine.LongThresholdX = 99999;
        cfg.Engine.TimeoutMs = -10;
        cfg.Engine.EdgeMarginPx = 0;
        cfg.Engine.CornerSizePx = 999;
        cfg.Visual.TrailWidth = double.NaN;
        cfg.Visual.HudFontSize = 2;
        cfg.Visual.HudCornerRadius = 99;
        cfg.Visual.OsdDurationMs = 5;

        cfg.EnsureComplete();

        Assert.Equal(5, cfg.Engine.IntervalMs);
        Assert.Equal(10, cfg.Engine.ThresholdPx);
        Assert.Equal(3000, cfg.Engine.LongThresholdX);
        Assert.Equal(0, cfg.Engine.TimeoutMs);
        Assert.Equal(1, cfg.Engine.EdgeMarginPx);
        Assert.Equal(100, cfg.Engine.CornerSizePx);
        Assert.Equal(3.5, cfg.Visual.TrailWidth);
        Assert.Equal(9.0, cfg.Visual.HudFontSize);
        Assert.Equal(24.0, cfg.Visual.HudCornerRadius);
        Assert.Equal(400, cfg.Visual.OsdDurationMs);
    }

    [Fact]
    public void SecurityGuards_ProtectedProcess_UntrustedExeTemplate_And_ImportInspection()
    {
        Assert.True(ActionExecutor.IsProtectedSystemProcess("dwm.exe"));
        Assert.True(ActionExecutor.IsProtectedSystemProcess("EXPLORER.EXE"));
        Assert.True(ActionExecutor.IsProtectedSystemProcess("csrss.exe"));
        Assert.False(ActionExecutor.IsProtectedSystemProcess("notepad.exe"));

        Assert.True(CommandTemplate.ContainsUntrustedVariable("{title}.exe"));
        Assert.True(CommandTemplate.ContainsUntrustedVariable("C:\\Tools\\{clipboard}"));
        Assert.False(CommandTemplate.ContainsUntrustedVariable("powershell.exe"));
        Assert.False(CommandTemplate.ContainsUntrustedVariable("{processPath}"));

        string tmp = Path.Combine(Path.GetTempPath(), $"mgz_import_sec_{Guid.NewGuid():N}.json");
        try
        {
            var cfg = DefaultConfigFactory.CreateDefault();
            cfg.Gestures.Add(new GestureRule
            {
                Name = "RunPS",
                Pattern = "DR",
                Actions = new() { new ActionStep { Type = ActionType.RunCommand, Param1 = "powershell.exe", Param2 = "-Command whoami" } }
            });
            var svc = new ConfigService(CreateTestLog(), tmp);
            svc.Save(cfg, notify: false);

            Assert.True(ConfigService.InspectImportFile(tmp, out var sensitive));
            Assert.Contains(sensitive, s => s.Contains("RunPS") && s.Contains("powershell.exe"));
        }
        finally
        {
            try { File.Delete(tmp); } catch { }
        }
    }

    [Fact]
    public void DaemonIpc_BoundedRead_DropsOversizedPayloadAndStaysResponsive()
    {
        string pipeName = $"MouseGestureZ_BoundedPipe_{Guid.NewGuid():N}";
        var received = new List<string>();
        using var gotValid = new ManualResetEventSlim(false);

        using var server = new DaemonIpcServer(cmd =>
        {
            lock (received) received.Add(cmd);
            if (cmd == "RELOAD") gotValid.Set();
        }, pipeName);
        server.Start();
        Thread.Sleep(50);

        // Oversized 4KB payload must be dropped without crashing or hanging the listener
        string huge = new string('A', 4096);
        DaemonIpcClient.SendCommand(huge, 1000, pipeName);

        // Next valid command must still be received cleanly
        bool sent = DaemonIpcClient.SendCommand("RELOAD", 1000, pipeName);
        Assert.True(sent, "SendCommand(RELOAD) failed");
        Assert.True(gotValid.Wait(2000), $"Timed out. Received count={received.Count}, items=[{string.Join(",", received.Select(s => $"{s.Length}:{BitConverter.ToString(System.Text.Encoding.UTF8.GetBytes(s))}"))}]");
        lock (received)
        {
            Assert.Single(received);
            Assert.Equal("RELOAD", received[0]);
        }
    }
}
