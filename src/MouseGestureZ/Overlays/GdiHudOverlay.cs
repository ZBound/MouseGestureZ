using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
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
    private readonly record struct ContentKey(string Text, bool Matched, uint Dpi, VisualSettings Visual);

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

        string display = string.IsNullOrWhiteSpace(actionLabel) ? arrows : $"{arrows}  ·  {actionLabel}";

        // The HUD follows the cursor many times a second but its text changes once per direction, so most updates only
        // have to move the window that is already on screen
        var key = new ContentKey(display, matched, dpi, visual);
        if (_shown == key)
        {
            var (moveX, moveY) = ComputePosition(physX, physY, _shownWidth, _shownHeight, scale, visual);
            if (moveX == _shownX && moveY == _shownY) return;
            MoveWindow(moveX, moveY);
            _shownX = moveX;
            _shownY = moveY;
            return;
        }

        string fontName = string.IsNullOrWhiteSpace(visual.HudFontFamily) ? "Microsoft YaHei UI" : visual.HudFontFamily;
        float fontSizePx = (float)Math.Clamp(visual.HudFontSize, 9, 32) * scale;

        int padX = (int)Math.Round((visual.Preset == VisualPreset.ClassicMgl ? 8 : 13) * scale);
        int padY = (int)Math.Round((visual.Preset == VisualPreset.ClassicMgl ? 4 : 7) * scale);
        float radius = (float)(Math.Max(0, visual.HudCornerRadius) * scale);

        using var font = new Font(fontName, fontSizePx, FontStyle.Bold, GraphicsUnit.Pixel);
        SizeF textSize;
        using (var tmpBmp = new Bitmap(1, 1, PixelFormat.Format32bppPArgb))
        using (var gMeasure = Graphics.FromImage(tmpBmp))
        {
            gMeasure.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            textSize = gMeasure.MeasureString(display, font);
        }

        int bmpW = Math.Max(24, (int)Math.Ceiling(textSize.Width) + padX * 2 + 4);
        int bmpH = Math.Max(20, (int)Math.Ceiling(textSize.Height) + padY * 2 + 4);

        using var bmp = new Bitmap(bmpW, bmpH, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);

            var rect = new RectangleF(1, 1, bmpW - 3, bmpH - 3);
            using var path = CreateRoundedRectPath(rect, radius);

            var bgColor = ParseHexColor(visual.HudBackgroundColor, visual.HudBackgroundOpacity, Color.FromArgb(30, 30, 30));
            using var bgBrush = new SolidBrush(bgColor);
            g.FillPath(bgBrush, path);

            var bdColor = ParseHexColor(visual.HudBorderColor, 80, Color.Transparent);
            if (!visual.HudBorderColor.StartsWith("#00", StringComparison.OrdinalIgnoreCase) && bdColor.A > 0)
            {
                using var bdPen = new Pen(bdColor, Math.Max(1f, scale * 0.75f));
                g.DrawPath(bdPen, path);
            }

            var fgColor = ParseHexColor(matched ? visual.HudForegroundColor : visual.HudUnmatchedColor, 255, Color.White);
            using var fgBrush = new SolidBrush(fgColor);
            g.DrawString(display, font, fgBrush, padX + 1, padY + 1);
        }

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
