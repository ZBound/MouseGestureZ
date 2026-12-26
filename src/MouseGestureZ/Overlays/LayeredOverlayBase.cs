using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MouseGestureZ.Native;

namespace MouseGestureZ.Overlays;

/// <summary>
/// Pure Win32 WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST overlay.
/// Supports full UpdateLayeredWindow and partial dirty-rect UpdateLayeredWindowIndirect with GPU SourceConstantAlpha.
/// </summary>
public abstract class LayeredOverlayBase : NativeWindow, IDisposable
{
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    protected const byte AC_SRC_OVER = 0x00;
    protected const byte AC_SRC_ALPHA = 0x01;
    protected const int ULW_ALPHA = 0x02;

    [StructLayout(LayoutKind.Sequential)]
    protected struct SIZE { public int cx, cy; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    protected struct BLENDFUNCTION
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    protected unsafe struct UPDATELAYEREDWINDOWINFO
    {
        public int cbSize;
        public IntPtr hdcDst;
        public Win32Api.POINT* pptDst;
        public SIZE* psize;
        public IntPtr hdcSrc;
        public Win32Api.POINT* pptSrc;
        public int crKey;
        public BLENDFUNCTION* pblend;
        public int dwFlags;
        public Win32Api.RECT* prcDirty;
    }

    [StructLayout(LayoutKind.Sequential)]
    protected struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [DllImport("user32.dll", SetLastError = true)]
    protected static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref Win32Api.POINT pptDst,
        ref SIZE psize, IntPtr hdcSrc, ref Win32Api.POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    protected static extern bool UpdateLayeredWindowIndirect(IntPtr hwnd, ref UPDATELAYEREDWINDOWINFO pULWInfo);

    [DllImport("user32.dll")]
    protected static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    protected static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll", SetLastError = true)]
    protected static extern IntPtr CreateCompatibleDC(IntPtr hDC);

    [DllImport("gdi32.dll", SetLastError = true)]
    protected static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    protected static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

    [DllImport("gdi32.dll", SetLastError = true)]
    protected static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

    [DllImport("gdi32.dll", SetLastError = true)]
    protected static extern bool DeleteObject(IntPtr hObject);

    private bool _visible;

    protected LayeredOverlayBase()
    {
        var cp = new CreateParams
        {
            Caption = string.Empty,
            Style = WS_POPUP,
            ExStyle = WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST,
            X = -32000,
            Y = -32000,
            Width = 1,
            Height = 1
        };
        CreateHandle(cp);
    }

    protected void PresentBitmap(Bitmap bmp, int screenX, int screenY, byte constantAlpha = 255)
    {
        if (Handle == IntPtr.Zero) return;

        IntPtr screenDc = GetDC(IntPtr.Zero);
        IntPtr memDc = CreateCompatibleDC(screenDc);
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;
        try
        {
            hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
            oldBitmap = SelectObject(memDc, hBitmap);

            var size = new SIZE { cx = bmp.Width, cy = bmp.Height };
            var srcPt = new Win32Api.POINT { X = 0, Y = 0 };
            var dstPt = new Win32Api.POINT { X = screenX, Y = screenY };
            var blend = new BLENDFUNCTION
            {
                BlendOp = AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = constantAlpha,
                AlphaFormat = AC_SRC_ALPHA
            };

            UpdateLayeredWindow(Handle, screenDc, ref dstPt, ref size, memDc, ref srcPt, 0, ref blend, ULW_ALPHA);
            EnsureShownNoActivate();
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero) SelectObject(memDc, oldBitmap);
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    protected void PresentFullDc(IntPtr memDc, int screenX, int screenY, int width, int height, byte constantAlpha = 255)
    {
        if (Handle == IntPtr.Zero || memDc == IntPtr.Zero) return;
        IntPtr screenDc = GetDC(IntPtr.Zero);
        try
        {
            var size = new SIZE { cx = width, cy = height };
            var srcPt = new Win32Api.POINT { X = 0, Y = 0 };
            var dstPt = new Win32Api.POINT { X = screenX, Y = screenY };
            var blend = new BLENDFUNCTION
            {
                BlendOp = AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = constantAlpha,
                AlphaFormat = AC_SRC_ALPHA
            };
            UpdateLayeredWindow(Handle, screenDc, ref dstPt, ref size, memDc, ref srcPt, 0, ref blend, ULW_ALPHA);
            EnsureShownNoActivate();
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    protected unsafe void PresentDirtyDc(IntPtr memDc, int width, int height, Win32Api.RECT dirtyRect, byte constantAlpha = 255)
    {
        if (Handle == IntPtr.Zero || memDc == IntPtr.Zero) return;
        IntPtr screenDc = GetDC(IntPtr.Zero);
        try
        {
            var size = new SIZE { cx = width, cy = height };
            var srcPt = new Win32Api.POINT { X = 0, Y = 0 };
            var blend = new BLENDFUNCTION
            {
                BlendOp = AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = constantAlpha,
                AlphaFormat = AC_SRC_ALPHA
            };

            var info = new UPDATELAYEREDWINDOWINFO
            {
                cbSize = Marshal.SizeOf<UPDATELAYEREDWINDOWINFO>(),
                hdcDst = screenDc,
                pptDst = null, // Fixed window origin -> zero DWM origin-shift jitter
                psize = &size,
                hdcSrc = memDc,
                pptSrc = &srcPt,
                crKey = 0,
                pblend = &blend,
                dwFlags = ULW_ALPHA,
                prcDirty = &dirtyRect
            };
            UpdateLayeredWindowIndirect(Handle, ref info);
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    /// <summary>Moves the window without redrawing it: the compositor keeps the last presented bitmap.</summary>
    protected void MoveWindow(int screenX, int screenY)
    {
        if (Handle == IntPtr.Zero) return;
        Win32Api.SetWindowPos(
            Handle, IntPtr.Zero, screenX, screenY, 0, 0,
            Win32Api.SWP_NOSIZE | Win32Api.SWP_NOZORDER | Win32Api.SWP_NOACTIVATE);
    }

    protected void EnsureShownNoActivate()
    {
        if (!_visible) ShowOnTop();
    }

    public void BringToFront()
    {
        if (_visible) ShowOnTop();
    }

    private void ShowOnTop()
    {
        if (Handle != IntPtr.Zero)
        {
            // Re-assert HWND_TOPMOST on show so trail/HUD/OSD stay ABOVE topmost overlays (64Gram viewer, pinned mpv, Snipaste, Task Manager)
            Win32Api.SetWindowPos(
                Handle,
                Win32Api.HWND_TOPMOST,
                0, 0, 0, 0,
                Win32Api.SWP_NOMOVE | Win32Api.SWP_NOSIZE | Win32Api.SWP_NOACTIVATE | Win32Api.SWP_SHOWWINDOW);
            _visible = true;
        }
    }

    protected void HideWindow()
    {
        if (_visible && Handle != IntPtr.Zero)
        {
            Win32Api.ShowWindow(Handle, Win32Api.SW_HIDE);
            _visible = false;
        }
    }

    internal static GraphicsPath CreateRoundedRectPath(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        if (radius <= 0.5f)
        {
            path.AddRectangle(rect);
            return path;
        }
        float d = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    protected static Color ParseHexColor(string hex, byte alpha, Color fallback)
    {
        try
        {
            var c = ColorTranslator.FromHtml(hex);
            return Color.FromArgb(alpha, c.R, c.G, c.B);
        }
        catch
        {
            return Color.FromArgb(alpha, fallback.R, fallback.G, fallback.B);
        }
    }

    public virtual void Dispose()
    {
        HideWindow();
        if (Handle != IntPtr.Zero) DestroyHandle();
    }
}
