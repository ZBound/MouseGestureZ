using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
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
        float fontSize = 14f * scale;
        int padX = (int)Math.Round(18 * scale);
        int padY = (int)Math.Round(10 * scale);
        float radius = 12f * scale;

        using var font = new Font("Microsoft YaHei UI", fontSize, FontStyle.Regular, GraphicsUnit.Pixel);
        SizeF textSize;
        using (var tmp = new Bitmap(1, 1, PixelFormat.Format32bppPArgb))
        using (var gMeasure = Graphics.FromImage(tmp))
        {
            gMeasure.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            textSize = gMeasure.MeasureString(message, font);
        }

        int maxTextWidth = Math.Max(200, (int)(mi.rcWork.Width * 0.7));
        bool truncated = textSize.Width > maxTextWidth;
        if (truncated) textSize.Width = maxTextWidth;

        int w = Math.Max(60, (int)Math.Ceiling(textSize.Width) + padX * 2 + 4);
        int h = Math.Max(32, (int)Math.Ceiling(textSize.Height) + padY * 2 + 4);

        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);

            var rect = new RectangleF(1, 1, w - 3, h - 3);
            using var path = CreateRoundedRectPath(rect, radius);
            using var bg = new SolidBrush(Color.FromArgb(228, 30, 30, 30));
            using var bd = new Pen(Color.FromArgb(75, 255, 255, 255), Math.Max(1f, scale * 0.75f));
            g.FillPath(bg, path);
            g.DrawPath(bd, path);
            if (truncated)
            {
                using var ellipsis = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter };
                g.DrawString(message, font, Brushes.White, new RectangleF(padX + 1, padY + 1, textSize.Width, textSize.Height), ellipsis);
            }
            else
            {
                g.DrawString(message, font, Brushes.White, padX + 1, padY + 1);
            }
        }

        int x = mi.rcWork.Left + (mi.rcWork.Width - w) / 2;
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
