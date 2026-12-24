using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using MouseGestureZ.Models;
using MouseGestureZ.Native;
using MouseGestureZ.Services;
using Xunit;

namespace MouseGestureZ.Tests;

/// <summary>Regression tests for lost configuration, stuck input state and anything that can hold up the mouse hook.</summary>
public class StabilityTests : IDisposable
{
    private readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"mgz_stab_{Guid.NewGuid():N}")).FullName;
    private readonly LogService _log;

    public StabilityTests() => _log = new LogService(Path.Combine(_dir, "test.log"));

    public void Dispose()
    {
        _log.Flush();
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private ConfigService NewConfig(string name = "config.json") => new(_log, Path.Combine(_dir, name));

    private static Win32Api.MSLLHOOKSTRUCT At(int x, int y) => new() { pt = new Win32Api.POINT { X = x, Y = y } };

    private GestureEngine NewEngine(ConfigService cfg, List<ActionType> executed)
    {
        var tracker = new WindowTrackerService(_log);
        return new GestureEngine(cfg, tracker, new ActionExecutor(tracker, cfg, _log), _log)
        {
            SkipLiveEnvironmentChecks = true,
            WindowCaptureOverride = (_, _) => new WindowSnapshot(new IntPtr(20), new IntPtr(20), 200, "notepad.exe", "", "Notepad", "Notepad", "Doc"),
            ExecuteActionsOverride = (steps, _) => executed.Add(steps[0].Type)
        };
    }

    private int LogCount(string text)
    {
        _log.Flush();
        return _log.ReadLogFileLines().Count(l => l.Contains(text));
    }

    // ---- 8 directions ----

    [Theory]
    [InlineData("6", "g_forward")]
    [InlineData("4", "g_back")]
    [InlineData("8", "g_home")]
    [InlineData("2", "g_end")]
    [InlineData("68", "g_prev_win")]
    [InlineData("62", "g_minimize")]
    public void EightDirectionStrokes_StillFindRulesRecordedInFourDirectionMode(string stroke, string expectedRule)
    {
        var cfg = DefaultConfigFactory.CreateDefault();
        var rule = GestureEngine.FindGestureRule(cfg, GestureTriggerKind.RightDragDirections, stroke, null);
        Assert.NotNull(rule);
        Assert.Equal(expectedRule, rule!.Id);
    }

    [Fact]
    public void PatternRules_CompareAndValidate()
    {
        Assert.True(GestureRecognizer.PatternEquals("RU", "68"));
        Assert.True(GestureRecognizer.PatternEquals(" ru ", "RU"));
        Assert.False(GestureRecognizer.PatternEquals("RU", "69"));
        Assert.False(GestureRecognizer.PatternEquals("R", "RU"));
        Assert.True(GestureRecognizer.IsValidDirectionPattern("LRUD"));
        Assert.True(GestureRecognizer.IsValidDirectionPattern("1379"));
        Assert.False(GestureRecognizer.IsValidDirectionPattern("LB"));
        Assert.False(GestureRecognizer.IsValidDirectionPattern("5"));
        Assert.False(GestureRecognizer.IsValidDirectionPattern(""));

        var cfg = DefaultConfigFactory.CreateDefault();
        var candidate = new GestureRule { TriggerKind = GestureTriggerKind.RightDragDirections, Pattern = "6" };
        Assert.Equal("g_forward", RuleConflictChecker.FindGestureConflict(cfg, candidate)?.Id);
    }

    // ---- configuration is never lost ----

    [Fact]
    public void Reload_BrokenFile_KeepsRunningConfigAndLeavesFileAlone()
    {
        var svc = NewConfig();
        svc.Current.Gestures.Clear();
        svc.Current.Gestures.Add(new GestureRule { Name = "mine", Pattern = "L" });
        svc.Save();

        string broken = File.ReadAllText(svc.ConfigPath)[..200];
        File.WriteAllText(svc.ConfigPath, broken);

        Assert.False(svc.Reload());
        Assert.Equal("mine", Assert.Single(svc.Current.Gestures).Name);
        Assert.Equal(broken, File.ReadAllText(svc.ConfigPath));

        // Saving later replaces the broken file, but only after a copy of it was made
        Assert.True(svc.Save());
        Assert.NotNull(svc.LastCorruptBackupPath);
        Assert.Equal(broken, File.ReadAllText(svc.LastCorruptBackupPath!));
    }

    [Fact]
    public void Reload_AcceptsTrailingCommaAndComments()
    {
        var svc = NewConfig();
        svc.Current.Gestures.Clear();
        svc.Current.Gestures.Add(new GestureRule { Name = "mine", Pattern = "L" });
        svc.Save();
        string json = File.ReadAllText(svc.ConfigPath).TrimEnd().TrimEnd('}');
        File.WriteAllText(svc.ConfigPath, "// edited by hand\n" + json + ",\n}");

        Assert.True(svc.Reload());
        Assert.Equal("mine", Assert.Single(svc.Current.Gestures).Name);
    }

    [Fact]
    public void Reload_LockedFile_KeepsRunningConfig()
    {
        var svc = NewConfig();
        svc.Current.Gestures.Clear();
        svc.Current.Gestures.Add(new GestureRule { Name = "mine", Pattern = "L" });
        svc.Save();

        using (new FileStream(svc.ConfigPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.False(svc.Reload());

        Assert.Equal("mine", Assert.Single(svc.Current.Gestures).Name);
        Assert.True(svc.Reload());
        Assert.Equal("mine", Assert.Single(svc.Current.Gestures).Name);
    }

    [Fact]
    public void Load_ExplicitNulls_AreReplacedByEmptyValues()
    {
        string path = Path.Combine(_dir, "nulls.json");
        File.WriteAllText(path, "{ \"Engine\": null, \"Gestures\": null, \"Hotkeys\": [ null, { \"Name\": \"x\", \"Actions\": null } ] }");
        var svc = new ConfigService(_log, path);
        Assert.NotNull(svc.Current.Engine);
        Assert.Empty(svc.Current.Gestures);
        Assert.Empty(Assert.Single(svc.Current.Hotkeys).Actions);
    }

    [Fact]
    public void Save_WithoutChanges_DoesNotNotifyTheDaemonAgain()
    {
        var svc = NewConfig();
        int notified = 0;
        svc.ConfigChanged += _ => notified++;
        svc.Save();
        Assert.Equal(0, notified);
        svc.Current.Visual.TrailWidth = 5;
        svc.Save();
        svc.Save();
        Assert.Equal(1, notified);
    }

    // ---- input state cannot get stuck ----

    [Fact]
    public void LostRightButtonUp_DoesNotTurnTheNextLeftClickIntoCloseWindow()
    {
        var executed = new List<ActionType>();
        using var engine = NewEngine(NewConfig(), executed);
        engine.MaxIdleHoldMs = 60;

        // Press where the cursor already is, so the engine's timer sees a hand that does not move
        Win32Api.GetCursorPos(out var p);
        Assert.True(engine.HandleMouseMessage(Win32Api.WM_RBUTTONDOWN, At(p.X, p.Y)));
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 400)
        {
            Application.DoEvents();
            Thread.Sleep(5);
        }

        Assert.False(engine.HandleMouseMessage(Win32Api.WM_LBUTTONDOWN, At(p.X, p.Y)));
        Assert.False(engine.HandleMouseMessage(Win32Api.WM_LBUTTONUP, At(p.X, p.Y)));
        Assert.Empty(executed);
    }

    [Fact]
    public void ReleasingExactlyAtTheTimeout_CompletesTheGestureInsteadOfPressingTheButtonAgain()
    {
        var executed = new List<ActionType>();
        var cfg = NewConfig();
        cfg.Current.Engine.TimeoutMs = 30;
        using var engine = NewEngine(cfg, executed);

        engine.HandleMouseMessage(Win32Api.WM_RBUTTONDOWN, At(400, 400));
        Thread.Sleep(80); // the timeout has passed, but no timer tick has noticed it yet
        Assert.True(engine.HandleMouseMessage(Win32Api.WM_RBUTTONUP, At(600, 400)));

        Assert.Equal(ActionType.SendKeys, Assert.Single(executed));
        Assert.Equal(0, LogCount("手势停顿超时"));
    }

    [Fact]
    public void HeldToggleHotkey_FiresOnceAndTheKeyNeverLeaksToTheApp()
    {
        var cfg = NewConfig();
        cfg.Current.Hotkeys.Clear();
        cfg.Current.Hotkeys.Add(new HotkeyRule { Name = "toggle", KeyCombo = "F13", Actions = new() { new ActionStep { Type = ActionType.Delay, Param1 = "1" } } });
        using var tracker = new WindowTrackerService(_log);
        var hk = new HotkeyEngine(cfg, new ActionExecutor(tracker, cfg, _log), _log);
        var f13 = new Win32Api.KBDLLHOOKSTRUCT { vkCode = 0x7C };

        for (int i = 0; i < 30; i++) Assert.True(hk.HandleKeyboardMessage(Win32Api.WM_KEYDOWN, f13));
        Assert.True(hk.HandleKeyboardMessage(Win32Api.WM_KEYUP, f13));
        Assert.Equal(1, LogCount("触发快捷键"));

        // Next press fires again; an unrelated key-up passes through
        Assert.True(hk.HandleKeyboardMessage(Win32Api.WM_KEYDOWN, f13));
        Assert.True(hk.HandleKeyboardMessage(Win32Api.WM_KEYUP, f13));
        Assert.Equal(2, LogCount("触发快捷键"));
        Assert.False(hk.HandleKeyboardMessage(Win32Api.WM_KEYUP, new Win32Api.KBDLLHOOKSTRUCT { vkCode = 'A' }));
    }

    [Fact]
    public void OnlyStepwiseActionsRepeatWhileAHotkeyIsHeld()
    {
        static bool Repeats(ActionType type, string p = "") =>
            HotkeyEngine.RepeatsWhileHeld(new HotkeyRule { Actions = new() { new ActionStep { Type = type, Param1 = p } } });

        Assert.True(Repeats(ActionType.SystemVolumeUp));
        Assert.True(Repeats(ActionType.SendKeys, "Ctrl+Z"));
        Assert.True(Repeats(ActionType.AdjustWindowOpacity, "-10"));
        Assert.False(Repeats(ActionType.AdjustWindowOpacity, "80"));
        Assert.False(Repeats(ActionType.ToggleAppMute));
        Assert.False(Repeats(ActionType.ToggleTopMost));
        Assert.False(Repeats(ActionType.ProcessToggleSuspend));
    }

    [Fact]
    public void AbandonedUiCapture_CanBeEnded()
    {
        var executed = new List<ActionType>();
        using var engine = NewEngine(NewConfig(), executed);
        engine.SuspendedForUiCapture = true;
        engine.SuspendedForUiCapture = true;
        engine.ForceEndUiCapture();
        Assert.False(engine.SuspendedForUiCapture);
    }

    // ---- nothing holds up the mouse hook ----

    [Fact]
    public void TimeBoxedProbe_NeverWaitsPastItsDeadline()
    {
        var probe = new TimeBoxedProbe("test-probe");
        Assert.True(probe.TryRun(() => true, 1000, out bool quick));
        Assert.True(quick);

        using var release = new ManualResetEventSlim(false);
        var sw = Stopwatch.StartNew();
        Assert.False(probe.TryRun(() => release.Wait(10_000), 40, out _));
        Assert.False(probe.TryRun(() => true, 1000, out _)); // still stuck: refuse at once instead of queueing
        Assert.True(sw.ElapsedMilliseconds < 500, $"waited {sw.ElapsedMilliseconds} ms");

        release.Set();
        Assert.True(SpinWait.SpinUntil(() => probe.TryRun(() => true, 1000, out bool ok) && ok, 3000));
        Assert.True(probe.TryRun(() => throw new InvalidOperationException(), 1000, out bool failed));
        Assert.False(failed);
    }

    [Fact]
    public void Logging_DoesNotTouchTheDiskOnTheCallingThread_AndKeepsOrder()
    {
        for (int i = 0; i < 500; i++) _log.Info("T", $"line {i}");
        _log.Flush(3000);
        var lines = _log.ReadLogFileLines().Where(l => l.Contains("[T]")).ToArray();
        Assert.Equal(500, lines.Length);
        Assert.Contains("line 0", lines[0]);
        Assert.Contains("line 499", lines[499]);
    }

    // ---- right-click replay ----

    [Fact]
    public void RightClickReplay_LeavesTheCursorWhereItIsNow()
    {
        var steps = ActionExecutor.BuildRightClickReplay(100, 100, 103, 101, 180, 140);
        Assert.Equal(new[]
        {
            ActionExecutor.MouseStep.MoveTo(100, 100),
            ActionExecutor.MouseStep.Button(Win32Api.MOUSEEVENTF_RIGHTDOWN),
            ActionExecutor.MouseStep.MoveTo(103, 101),
            ActionExecutor.MouseStep.Button(Win32Api.MOUSEEVENTF_RIGHTUP),
            ActionExecutor.MouseStep.MoveTo(180, 140)
        }, steps);

        // A click without any movement needs no cursor moves at all
        Assert.Equal(2, ActionExecutor.BuildRightClickReplay(100, 100, 100, 100, 100, 100).Count);
    }

    [Fact]
    public void AbsoluteCoordinates_RoundTripToTheSamePixel()
    {
        foreach (var (origin, size) in new[] { (0, 1366), (0, 1920), (0, 2560), (0, 3840), (-1920, 5760), (-2560, 6400), (0, 7680) })
        {
            for (int px = origin; px < origin + size; px++)
            {
                int abs = ActionExecutor.ToAbsolute(px, origin, size);
                Assert.True(abs is >= 0 and <= 65535);
                Assert.Equal(px, origin + (int)((long)abs * size / 65536));
            }
        }
    }

    // ---- guards and settings ----

    [Fact]
    public void DesktopAndTaskbarAreNotTreatedAsApplicationWindows()
    {
        Assert.True(WindowTrackerService.IsShellSurface("Progman"));
        Assert.True(WindowTrackerService.IsShellSurface("WorkerW"));
        Assert.True(WindowTrackerService.IsShellSurface("Shell_TrayWnd"));
        Assert.False(WindowTrackerService.IsShellSurface("CabinetWClass"));
        Assert.False(WindowTrackerService.IsShellSurface("Notepad"));
    }

    [Fact]
    public void VisualPreset_IsRecognizedUntilSomethingIsCustomized()
    {
        var v = new VisualSettings();
        v.ApplyPreset(VisualPreset.FluentModern);
        Assert.Equal(VisualPreset.FluentModern, v.MatchingPreset());
        v.ApplyPreset(VisualPreset.ClassicMgl);
        Assert.Equal(VisualPreset.ClassicMgl, v.MatchingPreset());
        v.TrailWidth += 0.5;
        Assert.Null(v.MatchingPreset());
    }
}
