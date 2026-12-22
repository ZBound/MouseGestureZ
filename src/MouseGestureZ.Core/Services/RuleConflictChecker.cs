using System;
using MouseGestureZ.Models;

namespace MouseGestureZ.Services;

public static class RuleConflictChecker
{
    public static GestureRule? FindGestureConflict(AppConfig cfg, GestureRule candidate)
    {
        string normPattern = (candidate.Pattern ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(normPattern)) return null;
        string normGroup = candidate.TargetGroupId ?? string.Empty;

        foreach (var existing in cfg.Gestures)
        {
            if (string.Equals(existing.Id, candidate.Id, StringComparison.OrdinalIgnoreCase))
                continue;
            if (existing.TriggerKind != candidate.TriggerKind)
                continue;
            if (!string.Equals(existing.TargetGroupId ?? string.Empty, normGroup, StringComparison.OrdinalIgnoreCase))
                continue;
            if (string.Equals(existing.Pattern?.Trim(), normPattern, StringComparison.OrdinalIgnoreCase))
                return existing;
        }
        return null;
    }

    public static HotkeyRule? FindHotkeyConflict(AppConfig cfg, HotkeyRule candidate)
    {
        if (!HotkeyEngine.TryParseKeyCombo(candidate.KeyCombo, out bool c1, out bool a1, out bool s1, out bool w1, out uint vk1))
            return null;
        string normGroup = candidate.TargetGroupId ?? string.Empty;

        foreach (var existing in cfg.Hotkeys)
        {
            if (string.Equals(existing.Id, candidate.Id, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.Equals(existing.TargetGroupId ?? string.Empty, normGroup, StringComparison.OrdinalIgnoreCase))
                continue;
            if (HotkeyEngine.TryParseKeyCombo(existing.KeyCombo, out bool c2, out bool a2, out bool s2, out bool w2, out uint vk2)
                && c1 == c2 && a1 == a2 && s1 == s2 && w1 == w2 && vk1 == vk2)
            {
                return existing;
            }
        }
        return null;
    }
}
