using System;
using System.Drawing;
using System.Runtime.InteropServices;
using MouseGestureZ.Models;
using MouseGestureZ.Native;

namespace MouseGestureZ.Overlays;

/// <summary>
/// Pure Win32/GDI+ floating gesture HUD supporting both FluentModern and ClassicMgl presets.
/// Zero WPF overhead, exact DPI scaling on 4K/1080p monitors, zero focus steal.
/// </summary>
internal sealed class GdiHudOverlay : LayeredOverlayBase
{
    /// <summary>Everything the picture depends on. VisualSettings is compared by reference: a reload creates a new one.</summary>
    private readonly record struct ContentKey(string Arrows, string Label, bool Matched, uint Dpi, VisualSettings Visual);

    private ContentKey? _shown;
    private int _shownWidth;
    private int _shownHeight;
    private int _shownX;
    private int _shownY;

    public void UpdateHud(int physX, int physY, string arrows, string actionLabel, bool matched, VisualSettings visual)
    {
        if (string.IsNullOrEmpty(arrows)) return;

        uint dpi = Win32Api.GetDpiAtPoint(new Win32Api.POINT { X = physX, Y = physY });
        float scale = Math.Max(1.0f, dpi / 96.0f);

        // The HUD follows the cursor on every frame but its text changes once per direction, so most updates only have to
        // move the window that is already on screen
        var key = new ContentKey(arrows, actionLabel, matched, dpi, visual);
        if (_shown == key)
        {
            var (moveX, moveY) = ComputePosition(physX, physY, _shownWidth, _shownHeight, scale, visual);
            if (moveX == _shownX && moveY == _shownY) return;
            MoveWindow(moveX, moveY);
            _shownX = moveX;
            _shownY = moveY;
            return;
        }

        IntPtr hMon = Win32Api.MonitorFromPoint(new Win32Api.POINT { X = physX, Y = physY }, Win32Api.MONITOR_DEFAULTTONEAREST);
        var mi = new Win32Api.MONITORINFO { cbSize = Marshal.SizeOf<Win32Api.MONITORINFO>() };
        Win32Api.GetMonitorInfo(hMon, ref mi);
        int maxTextWidth = mi.rcWork.Width > 0 ? Math.Clamp((int)(mi.rcWork.Width * 0.55), 240, 1400) : 800;

        bool classic = visual.Preset == VisualPreset.ClassicMgl;
        bool hasBorder = !visual.HudBorderColor.StartsWith("#00", StringComparison.OrdinalIgnoreCase);
        var style = new PillStyle(
            FontName: string.IsNullOrWhiteSpace(visual.HudFontFamily) ? "Microsoft YaHei UI" : visual.HudFontFamily,
            FontPx: (float)Math.Clamp(visual.HudFontSize, 9, 32) * scale,
            Bold: true,
            PadX: (int)Math.Round((classic ? 8 : 13) * scale),
            PadY: (int)Math.Round((classic ? 4 : 7) * scale),
            Radius: (float)(Math.Max(0, visual.HudCornerRadius) * scale),
            Back: ParseHexColor(visual.HudBackgroundColor, visual.HudBackgroundOpacity, Color.FromArgb(30, 30, 30)),
            Border: hasBorder ? ParseHexColor(visual.HudBorderColor, 80, Color.Transparent) : null,
            BorderWidth: Math.Max(1f, scale * 0.75f),
            Text: ParseHexColor(matched ? visual.HudForegroundColor : visual.HudUnmatchedColor, 255, Color.White),
            MinWidth: 24,
            MinHeight: 20,
            MaxTextWidth: maxTextWidth);

        string display = string.IsNullOrWhiteSpace(actionLabel) ? arrows : $"{arrows}  ·  {actionLabel}";
        using var bmp = PillPainter.Render(display, style);
        int bmpW = bmp.Width, bmpH = bmp.Height;
        var (x, y) = ComputePosition(physX, physY, bmpW, bmpH, scale, visual);
        PresentBitmap(bmp, x, y);
        _shown = key;
        _shownWidth = bmpW;
        _shownHeight = bmpH;
        _shownX = x;
        _shownY = y;
    }

    private static (int X, int Y) ComputePosition(int physX, int physY, int bmpW, int bmpH, float scale, VisualSettings visual)
    {
        IntPtr hMon = Win32Api.MonitorFromPoint(new Win32Api.POINT { X = physX, Y = physY }, Win32Api.MONITOR_DEFAULTTONEAREST);
        var mi = new Win32Api.MONITORINFO { cbSize = Marshal.SizeOf<Win32Api.MONITORINFO>() };
        Win32Api.GetMonitorInfo(hMon, ref mi);

        int x, y;
        if (visual.HudPosition == HudPositionMode.ScreenCenter)
        {
            x = mi.rcWork.Left + (mi.rcWork.Width - bmpW) / 2;
            y = mi.rcWork.Top + (mi.rcWork.Height - bmpH) / 2;
        }
        else
        {
            int margin = (int)Math.Round(visual.HudCursorMargin * scale);
            x = physX + margin;
            y = physY + margin;
            if (x + bmpW > mi.rcWork.Right - 8) x = physX - bmpW - margin;
            if (y + bmpH > mi.rcWork.Bottom - 8) y = physY - bmpH - margin;
            x = Math.Max(mi.rcWork.Left + 4, x);
            y = Math.Max(mi.rcWork.Top + 4, y);
        }

        return (x, y);
    }

    public void HideHud()
    {
        HideWindow();
        _shown = null;
    }
}
