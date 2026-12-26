using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MouseGestureZ.Native;

namespace MouseGestureZ.Overlays;

internal sealed class GdiOsdToast : LayeredOverlayBase
{
    private readonly System.Windows.Forms.Timer _hideTimer;

    public GdiOsdToast()
    {
        _hideTimer = new System.Windows.Forms.Timer();
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            HideWindow();
        };
    }

    public void ShowToast(string message, int durationMs = 1400)
    {
        if (string.IsNullOrWhiteSpace(message)) return;

        // {clipboard} and {title} can expand to anything: a page of text would become a bitmap millions of pixels wide
        message = ToSingleLine(message);

        Win32Api.GetCursorPos(out var pt);
        IntPtr hMon = Win32Api.MonitorFromPoint(pt, Win32Api.MONITOR_DEFAULTTONEAREST);
        var mi = new Win32Api.MONITORINFO { cbSize = Marshal.SizeOf<Win32Api.MONITORINFO>() };
        Win32Api.GetMonitorInfo(hMon, ref mi);

        uint dpi = Win32Api.GetDpiAtPoint(pt);
        float scale = Math.Max(1.0f, dpi / 96.0f);
        using var bmp = PillPainter.Render(message, new PillStyle(
            FontName: "Microsoft YaHei UI",
            FontPx: 14f * scale,
            Bold: false,
            PadX: (int)Math.Round(18 * scale),
            PadY: (int)Math.Round(10 * scale),
            Radius: 12f * scale,
            Back: Color.FromArgb(228, 30, 30, 30),
            Border: Color.FromArgb(75, 255, 255, 255),
            BorderWidth: Math.Max(1f, scale * 0.75f),
            Text: Color.White,
            MinWidth: 60,
            MinHeight: 32,
            MaxTextWidth: Math.Max(200, (int)(mi.rcWork.Width * 0.7))));

        int x = mi.rcWork.Left + (mi.rcWork.Width - bmp.Width) / 2;
        int y = mi.rcWork.Top + (int)Math.Round(48 * scale);
        PresentBitmap(bmp, x, y);

        _hideTimer.Stop();
        _hideTimer.Interval = Math.Clamp(durationMs, 400, 10000);
        _hideTimer.Start();
    }

    private static string ToSingleLine(string message)
    {
        const int maxChars = 300;
        string head = message.Length > maxChars ? message[..maxChars] + "…" : message;
        return head.ReplaceLineEndings(" ").Trim();
    }

    public override void Dispose()
    {
        _hideTimer.Stop();
        _hideTimer.Dispose();
        base.Dispose();
    }
}
