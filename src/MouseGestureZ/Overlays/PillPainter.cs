using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace MouseGestureZ.Overlays;

internal readonly record struct PillStyle(
    string FontName, float FontPx, bool Bold, int PadX, int PadY, float Radius,
    Color Back, Color? Border, float BorderWidth, Color Text, int MinWidth, int MinHeight, int MaxTextWidth = int.MaxValue);

/// <summary>
/// Draws the rounded label used by the gesture HUD and the toast. Text goes through GDI, so it gets the same smoothing as
/// the rest of the desktop (ClearType, or MacType where installed); GDI+ can only do blurry grey edges on a transparent
/// bitmap. It is centred by the pixels it covers, not by font metrics: YaHei's line box is not symmetrical, and when
/// Windows substitutes another font the metrics do not match the glyphs at all.
/// </summary>
internal static class PillPainter
{
    private const int DEFAULT_QUALITY = 0;      // follow the system setting
    private const int ANTIALIASED_QUALITY = 4;  // grey edges
    private const int TRANSPARENT = 1;
    private const uint DT_SINGLELINE = 0x20, DT_NOCLIP = 0x100, DT_CALCRECT = 0x400, DT_NOPREFIX = 0x800, DT_END_ELLIPSIS = 0x8000;
    private const byte InkThreshold = 64;

    // Coloured edges assume the background behind them; below this opacity too much of the desktop shows through
    private const int MinOpacityForClearType = 160;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr hdc, int mode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr hdc, uint color);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateFontW(
        int height, int width, int escapement, int orientation, int weight, uint italic, uint underline, uint strikeOut,
        uint charSet, uint outPrecision, uint clipPrecision, uint quality, uint pitchAndFamily, string faceName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int DrawTextW(IntPtr hdc, string text, int length, ref RECT rect, uint format);

    private readonly record struct RefBaselineKey(string FontName, int FontPxRounded, bool Bold, uint Quality, bool LightText);
    private static readonly ConcurrentDictionary<RefBaselineKey, (int Top, int Bottom)> RefBaselineCache = new();

    public static Bitmap Render(string text, in PillStyle style)
    {
        int fontPxInt = Math.Max(1, (int)MathF.Round(style.FontPx));
        uint quality = style.Back.A >= MinOpacityForClearType ? (uint)DEFAULT_QUALITY : (uint)ANTIALIASED_QUALITY;
        IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
        IntPtr font = CreateFontW(
            -fontPxInt, 0, 0, 0, style.Bold ? 700 : 400, 0, 0, 0,
            charSet: 1, 0, 0, quality, 0, style.FontName);
        IntPtr oldFont = SelectObject(dc, font);
        try
        {
            // White on black for light text and the reverse for dark text: the rasterizer adjusts stroke weight to both
            bool lightText = Luminance(style.Text) >= Luminance(style.Back);

            // Typical glyphs fix the height of the baseline, cached per font configuration so only one DIB is needed per HUD draw
            var refKey = new RefBaselineKey(style.FontName, fontPxInt, style.Bold, quality, lightText);
            if (!RefBaselineCache.TryGetValue(refKey, out var refInk))
            {
                using var reference = TextMask.Draw(dc, "永国静", style.FontPx, int.MaxValue, lightText);
                refInk = (reference.Ink.Top, reference.Ink.Bottom);
                if (RefBaselineCache.Count > 32) RefBaselineCache.Clear();
                RefBaselineCache[refKey] = refInk;
            }
            using var mask = TextMask.Draw(dc, text, style.FontPx, style.MaxTextWidth, lightText);

            // Padding is measured from the text cell. GDI+ used to add a third of an em around it; keep the pill that size
            int width = Math.Max(style.MinWidth, mask.TextWidth + (int)MathF.Round(style.FontPx / 3) + style.PadX * 2 + 4);
            int height = Math.Max(style.MinHeight, mask.TextHeight + style.PadY * 2 + 4);

            // One more pixel where it is needed to make both margins exactly equal
            if (((width - 1 - mask.Ink.Left - mask.Ink.Right) & 1) != 0) width++;
            if (((height - 1 - refInk.Top - refInk.Bottom) & 1) != 0) height++;
            int left = (width - 1 - mask.Ink.Left - mask.Ink.Right) / 2;
            int top = (height - 1 - refInk.Top - refInk.Bottom) / 2;

            var bmp = DrawBackground(width, height, style);
            Blend(bmp, mask, left, top, style.Text);
            return bmp;
        }
        finally
        {
            SelectObject(dc, oldFont);
            DeleteObject(font);
            DeleteDC(dc);
        }
    }

    private static Bitmap DrawBackground(int width, int height, in PillStyle style)
    {
        var bmp = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = LayeredOverlayBase.CreateRoundedRectPath(new RectangleF(1, 1, width - 3, height - 3), style.Radius);
        using var back = new SolidBrush(style.Back);
        g.FillPath(back, path);
        if (style.Border is { A: > 0 } border)
        {
            using var pen = new Pen(border, style.BorderWidth);
            g.DrawPath(pen, path);
        }
        return bmp;
    }

    private static unsafe void Blend(Bitmap target, TextMask mask, int left, int top, Color color)
    {
        var data = target.LockBits(new Rectangle(0, 0, target.Width, target.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
        try
        {
            for (int y = Math.Max(0, -top); y < mask.Height && y + top < target.Height; y++)
            {
                byte* dst = (byte*)data.Scan0 + (y + top) * data.Stride;
                for (int x = Math.Max(0, -left); x < mask.Width && x + left < target.Width; x++)
                {
                    var (b, g, r) = mask.Coverage(x, y);
                    if ((b | g | r) == 0) continue;
                    byte* p = dst + (x + left) * 4;
                    p[0] = Mix(p[0], color.B, b);
                    p[1] = Mix(p[1], color.G, g);
                    p[2] = Mix(p[2], color.R, r);
                    p[3] = Mix(p[3], 255, Math.Max(b, Math.Max(g, r))); // no colour may exceed alpha in a premultiplied pixel
                }
            }
        }
        finally
        {
            target.UnlockBits(data);
        }
    }

    private static byte Mix(byte from, byte to, byte coverage) => (byte)((from * (255 - coverage) + to * coverage + 127) / 255);

    private static int Luminance(Color c) => c.R * 299 + c.G * 587 + c.B * 114;

    /// <summary>How much of every pixel the text covers, separately for red, green and blue.</summary>
    private sealed unsafe class TextMask : IDisposable
    {
        private readonly IntPtr _dib;
        private readonly byte* _bits;
        private readonly byte _invert;

        public int Width { get; }
        public int Height { get; }
        public int TextWidth { get; }
        public int TextHeight { get; }

        /// <summary>First and last covered column and row (inclusive).</summary>
        public (int Left, int Top, int Right, int Bottom) Ink { get; }

        public static TextMask Draw(IntPtr dc, string text, float fontPx, int maxWidth, bool lightText) => new(dc, text, fontPx, maxWidth, lightText);

        private TextMask(IntPtr dc, string text, float fontPx, int maxWidth, bool lightText)
        {
            const uint format = DT_SINGLELINE | DT_NOPREFIX;
            var size = new RECT();
            DrawTextW(dc, text, text.Length, ref size, format | DT_CALCRECT);
            bool truncate = size.Right > maxWidth;
            TextWidth = Math.Max(1, Math.Min(size.Right, maxWidth));
            TextHeight = Math.Max(1, size.Bottom);

            int margin = (int)fontPx / 2 + 1; // glyphs may reach out of their cell
            Width = TextWidth + margin * 2;
            Height = TextHeight + margin * 2;
            var header = new BITMAPINFOHEADER
            {
                biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = Width, biHeight = -Height, biPlanes = 1, biBitCount = 32
            };
            _dib = CreateDIBSection(dc, ref header, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (_dib == IntPtr.Zero) throw new OutOfMemoryException("CreateDIBSection");
            _bits = (byte*)bits;
            _invert = lightText ? (byte)0 : (byte)255;
            new Span<byte>(_bits, Width * Height * 4).Fill(_invert);

            IntPtr old = SelectObject(dc, _dib);
            SetBkMode(dc, TRANSPARENT);
            SetTextColor(dc, lightText ? 0xFFFFFFu : 0u);
            var cell = new RECT { Left = margin, Top = margin, Right = margin + TextWidth, Bottom = margin + TextHeight };
            DrawTextW(dc, text, text.Length, ref cell, format | (truncate ? DT_END_ELLIPSIS : DT_NOCLIP));
            GdiFlush();
            SelectObject(dc, old);

            Ink = FindInk() ?? (margin, margin, margin + TextWidth - 1, margin + TextHeight - 1);
        }

        public (byte B, byte G, byte R) Coverage(int x, int y)
        {
            byte* p = _bits + (y * Width + x) * 4;
            return ((byte)(p[0] ^ _invert), (byte)(p[1] ^ _invert), (byte)(p[2] ^ _invert));
        }

        private (int, int, int, int)? FindInk()
        {
            int left = Width, top = -1, right = -1, bottom = -1;
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    if (Coverage(x, y).G < InkThreshold) continue;
                    if (top < 0) top = y;
                    bottom = y;
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                }
            }
            return top < 0 ? null : (left, top, right, bottom);
        }

        public void Dispose() => DeleteObject(_dib);
    }
}
