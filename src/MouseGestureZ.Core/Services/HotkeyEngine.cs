using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MouseGestureZ.Models;
using MouseGestureZ.Native;

namespace MouseGestureZ.Services;

public sealed class HotkeyEngine
{
    private sealed record CompiledHotkey(HotkeyRule Rule, bool Ctrl, bool Alt, bool Shift, bool Win, uint Vk);

    private readonly ConfigService _configService;
    private readonly ActionExecutor _executor;
    private readonly LogService _log;
    private volatile Dictionary<uint, List<CompiledHotkey>> _lookup = new();
    private int _uiCaptureDepth;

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

    public HotkeyEngine(ConfigService configService, ActionExecutor executor, LogService log)
    {
        _configService = configService;
        _executor = executor;
        _log = log;
        RebuildLookup(_configService.Current);
        _configService.ConfigChanged += RebuildLookup;
    }

    public void RebuildLookup(AppConfig cfg)
    {
        var map = new Dictionary<uint, List<CompiledHotkey>>();
        foreach (var rule in cfg.Hotkeys)
        {
            if (!rule.Enabled) continue;
            if (!TryParseKeyCombo(rule.KeyCombo, out bool c, out bool a, out bool s, out bool w, out uint vk))
                continue;
            if (!map.TryGetValue(vk, out var list))
            {
                list = new List<CompiledHotkey>(2);
                map[vk] = list;
            }
            list.Add(new CompiledHotkey(rule, c, a, s, w, vk));
        }
        _lookup = map;
    }

    public bool HandleKeyboardMessage(int msg, Win32Api.KBDLLHOOKSTRUCT data)
    {
        if (SuspendedForUiCapture) return false;
        if (msg != Win32Api.WM_KEYDOWN && msg != Win32Api.WM_SYSKEYDOWN)
            return false;

        var cfg = _configService.Current;
        if (!cfg.Engine.Enabled) return false;

        uint vk = data.vkCode;
        if (IsModifierVk(vk)) return false;

        // O(1) precompiled lookup — zero string parsing on keypress!
        if (!_lookup.TryGetValue(vk, out var entries) || entries.Count == 0)
            return false;

        bool ctrl = IsKeyDown(0xA2) || IsKeyDown(0xA3) || IsKeyDown(0x11);
        bool alt = IsKeyDown(0xA4) || IsKeyDown(0xA5) || IsKeyDown(0x12);
        bool shift = IsKeyDown(0xA0) || IsKeyDown(0xA1) || IsKeyDown(0x10);
        bool win = IsKeyDown(0x5B) || IsKeyDown(0x5C);

        List<HotkeyRule>? candidates = null;
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            if (e.Ctrl == ctrl && e.Alt == alt && e.Shift == shift && e.Win == win)
            {
                candidates ??= new List<HotkeyRule>(2);
                candidates.Add(e.Rule);
            }
        }

        if (candidates == null || candidates.Count == 0)
            return false;

        var fgWin = WindowTrackerService.CaptureForeground();
        var group = WindowTrackerService.FindMatchingGroup(cfg, fgWin);
        var matched = SelectBestCandidate(candidates, group?.Id);

        if (matched == null)
            return false;

        _log.Info("Hotkey", $"触发快捷键 [{matched.KeyCombo}] -> {matched.Name} (前台: {fgWin.ProcessName})");
        var ruleToRun = matched;
        Task.Run(() => _executor.ExecuteChainAsync(ruleToRun.Actions, fgWin));
        return true;
    }

    public static HotkeyRule? SelectBestCandidate(IReadOnlyList<HotkeyRule> candidates, string? targetGroupId)
    {
        if (!string.IsNullOrEmpty(targetGroupId))
        {
            var specific = candidates.FirstOrDefault(r =>
                string.Equals(r.TargetGroupId, targetGroupId, StringComparison.OrdinalIgnoreCase));
            if (specific != null) return specific;
        }
        return candidates.FirstOrDefault(r => string.IsNullOrEmpty(r.TargetGroupId));
    }

    private static bool IsKeyDown(int vk) => (Win32Api.GetAsyncKeyState(vk) & 0x8000) != 0;

    private static bool IsModifierVk(uint vk) =>
        vk is 0x10 or 0x11 or 0x12 or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x5B or 0x5C;

    public static bool TryParseKeyCombo(string combo, out bool ctrl, out bool alt, out bool shift, out bool win, out uint vk)
    {
        ctrl = alt = shift = win = false;
        vk = 0;
        if (string.IsNullOrWhiteSpace(combo)) return false;

        var parts = combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var raw in parts)
        {
            string p = raw.ToUpperInvariant();
            switch (p)
            {
                case "CTRL" or "CONTROL": ctrl = true; break;
                case "ALT" or "MENU": alt = true; break;
                case "SHIFT": shift = true; break;
                case "WIN" or "LWIN" or "RWIN" or "META": win = true; break;
                default:
                    if (!TryMapKeyNameToVk(p, out vk)) return false;
                    break;
            }
        }
        return vk != 0;
    }

    public static bool TryMapKeyNameToVk(string key, out uint vk)
    {
        vk = 0;
        if (string.IsNullOrWhiteSpace(key)) return false;
        string k = key.Trim().ToUpperInvariant();

        if (k.Length == 1)
        {
            char c = k[0];
            if (c is >= 'A' and <= 'Z') { vk = c; return true; }
            if (c is >= '0' and <= '9') { vk = c; return true; }
        }

        if (k.StartsWith('F') && int.TryParse(k[1..], out int fNum) && fNum is >= 1 and <= 24)
        {
            vk = (uint)(0x70 + fNum - 1);
            return true;
        }

        vk = k switch
        {
            "LEFT" => 0x25,
            "UP" => 0x26,
            "RIGHT" => 0x27,
            "DOWN" => 0x28,
            "HOME" => 0x24,
            "END" => 0x23,
            "PAGEUP" or "PGUP" => 0x21,
            "PAGEDOWN" or "PGDN" => 0x22,
            "INSERT" or "INS" => 0x2D,
            "DELETE" or "DEL" => 0x2E,
            "BACKSPACE" or "BS" or "BACK" => 0x08,
            "TAB" => 0x09,
            "ENTER" or "RETURN" => 0x0D,
            "ESC" or "ESCAPE" => 0x1B,
            "SPACE" => 0x20,
            "PRINTSCREEN" or "PRTSC" => 0x2C,
            "PAUSE" => 0x13,
            "OEMMINUS" or "-" or "MINUS" => 0xBD,
            "OEMPLUS" or "=" or "PLUS" => 0xBB,
            "OEMOPENBRACKETS" or "[" => 0xDB,
            "OEMCLOSEBRACKETS" or "]" => 0xDD,
            "OEM1" or ";" => 0xBA,
            "OEMQUOTES" or "'" => 0xDE,
            "OEMCOMMA" or "," => 0xBC,
            "OEMPERIOD" or "." => 0xBE,
            "OEMQUESTION" or "/" => 0xBF,
            "OEMPIPE" or "\\" => 0xDC,
            "OEMTILDE" or "`" => 0xC0,
            "VOLUME_MUTE" => 0xAD,
            "VOLUME_DOWN" => 0xAE,
            "VOLUME_UP" => 0xAF,
            "MEDIA_NEXT" => 0xB0,
            "MEDIA_PREV" => 0xB1,
            "MEDIA_STOP" => 0xB2,
            "MEDIA_PLAY_PAUSE" => 0xB3,
            _ => 0
        };
        return vk != 0;
    }

    public static string FormatVkName(uint vk)
    {
        if (vk is >= 'A' and <= 'Z') return ((char)vk).ToString();
        if (vk is >= '0' and <= '9') return ((char)vk).ToString();
        if (vk is >= 0x70 and <= 0x87) return $"F{vk - 0x70 + 1}";
        return vk switch
        {
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0x24 => "Home",
            0x23 => "End",
            0x21 => "PageUp",
            0x22 => "PageDown",
            0x2D => "Insert",
            0x2E => "Delete",
            0x08 => "Backspace",
            0x09 => "Tab",
            0x0D => "Enter",
            0x1B => "Esc",
            0x20 => "Space",
            0xBD => "-",
            0xBB => "=",
            0xDB => "[",
            0xDD => "]",
            0xBA => ";",
            0xDE => "'",
            0xBC => ",",
            0xBE => ".",
            0xBF => "/",
            0xDC => "\\",
            0xC0 => "`",
            _ => $"0x{vk:X2}"
        };
    }
}
