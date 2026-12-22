using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MouseGestureZ.Models;
using MouseGestureZ.Native;

namespace MouseGestureZ.Overlays;

/// <summary>
/// High-quality, zero-jitter gesture trail renderer:
/// 1. Wraps Win32 CreateDIBSection memory directly in Format32bppPArgb Bitmap + Graphics.FromImage -> true sub-pixel premultiplied Alpha AA (fixes Graphics.FromHdc jagged edges!).
/// 2. Draws at solid Alpha=255 into DIBSection and delegates uniform opacity to DWM SourceConstantAlpha -> eliminates dark round-cap knots!
/// 3. Uses local C1 quadratic Bezier midpoint interpolation (exact cubic elevation) -> silky curves without ever mutating/wiggling previous segments!
/// 4. Supports multi-monitor working area union with fixed window origin + dirty-rect UpdateLayeredWindowIndirect -> zero jitter in all directions and 0 MB idle RAM.
/// </summary>
public sealed class GdiTrailOverlay : LayeredOverlayBase
{
    private IntPtr _memDc;
    private IntPtr _hDib;
    private IntPtr _oldObj;
    private Bitmap? _wrappedBitmap;
    private Graphics? _graphics;
    private Pen? _pen;

    private int _originX;
    private int _originY;
    private int _width;
    private int _height;
    private int _pad;
    private byte _constantAlpha = 255;

    // Local C1 Bezier state: pPrev -> pMid -> pNew
    private PointF _p0;
    private PointF _p1;
    private PointF _lastDrawnEnd;
    private int _pointCount;
    private bool _active;

    public void BeginTrail(int startX, int startY, int curX, int curY, VisualSettings visual)
    {
        ReleaseSurface();

        Rectangle bounds = ComputeCanvasBounds(startX, startY);
        _originX = bounds.Left;
        _originY = bounds.Top;
        _width = Math.Max(64, bounds.Width);
        _height = Math.Max(64, bounds.Height);

        IntPtr ppvBits;
        IntPtr screenDc = GetDC(IntPtr.Zero);
        try
        {
            _memDc = CreateCompatibleDC(screenDc);
            var bmi = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = _width,
                biHeight = -_height, // top-down DIB matches GDI+ Bitmap row order
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0 // BI_RGB
            };
            _hDib = CreateDIBSection(_memDc, ref bmi, 0, out ppvBits, IntPtr.Zero, 0);
            if (_hDib == IntPtr.Zero || ppvBits == IntPtr.Zero)
            {
                ReleaseSurface();
                return;
            }
            _oldObj = SelectObject(_memDc, _hDib);
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
        }

        // Zero-copy Format32bppPArgb Bitmap wrapping DIBSection bits -> true 32-bit premultiplied alpha anti-aliasing!
        _wrappedBitmap = new Bitmap(_width, _height, _width * 4, PixelFormat.Format32bppPArgb, ppvBits);
        _graphics = Graphics.FromImage(_wrappedBitmap);
        _graphics.SmoothingMode = SmoothingMode.AntiAlias;
        _graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        _graphics.CompositingQuality = CompositingQuality.HighQuality;
        _graphics.CompositingMode = CompositingMode.SourceOver;

        uint dpi = Win32Api.GetDpiAtPoint(new Win32Api.POINT { X = startX, Y = startY });
        float widthPx = (float)Math.Max(1.5, visual.TrailWidth * (dpi / 96.0));
        _pad = (int)Math.Ceiling(widthPx) + 6;
        _constantAlpha = visual.TrailOpacity;

        // Draw fully opaque (Alpha=255) into DIBSection; global opacity is applied cleanly by DWM SourceConstantAlpha!
        var solidCol = ParseHexColor(visual.TrailColor, 255, Color.DodgerBlue);
        _pen = new Pen(solidCol, widthPx)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };

        _p0 = ToLocalClamped(startX, startY);
        _p1 = ToLocalClamped(curX, curY);
        _lastDrawnEnd = _p0;
        _pointCount = 1;
        _active = true;

        if (DistSq(_p0, _p1) >= 4f)
        {
            PointF mid = Mid(_p0, _p1);
            _graphics.DrawLine(_pen, _p0, mid);
            _lastDrawnEnd = mid;
            _pointCount = 2;
        }

        _graphics.Flush(FlushIntention.Sync);
        PresentFullDc(_memDc, _originX, _originY, _width, _height, _constantAlpha);
    }

    public void AddPointsBatch(IReadOnlyList<Win32Api.POINT> physPoints)
    {
        if (!_active || _graphics == null || _pen == null || physPoints.Count == 0)
            return;

        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        bool drewAny = false;

        for (int i = 0; i < physPoints.Count; i++)
        {
            PointF pNew = ToLocalClamped(physPoints[i].X, physPoints[i].Y);
            PointF refPt = _pointCount == 1 ? _p0 : _p1;
            if (DistSq(refPt, pNew) < 9f) continue; // >= 3px physical step filters raw sensor noise

            if (_pointCount == 1)
            {
                _p1 = pNew;
                PointF mid = Mid(_p0, _p1);
                _graphics.DrawLine(_pen, _p0, mid);
                ExpandBounds(ref minX, ref minY, ref maxX, ref maxY, _p0, mid);
                _lastDrawnEnd = mid;
                _pointCount = 2;
                drewAny = true;
            }
            else
            {
                // Local C1 Quadratic Bezier from _lastDrawnEnd (= Mid(p0, p1)), control _p1, to midNext (= Mid(p1, pNew))
                PointF q0 = _lastDrawnEnd;
                PointF q1 = _p1;
                PointF q2 = Mid(_p1, pNew);

                DrawQuadraticBezier(_graphics, _pen, q0, q1, q2);
                ExpandBounds(ref minX, ref minY, ref maxX, ref maxY, q0, q1, q2);

                _p0 = _p1;
                _p1 = pNew;
                _lastDrawnEnd = q2;
                _pointCount++;
                drewAny = true;
            }
        }

        if (!drewAny) return;

        var dirty = new Win32Api.RECT
        {
            Left = Math.Max(0, (int)Math.Floor(minX) - _pad),
            Top = Math.Max(0, (int)Math.Floor(minY) - _pad),
            Right = Math.Min(_width, (int)Math.Ceiling(maxX) + _pad),
            Bottom = Math.Min(_height, (int)Math.Ceiling(maxY) + _pad)
        };
        if (dirty.Right > dirty.Left && dirty.Bottom > dirty.Top)
        {
            _graphics.Flush(FlushIntention.Sync);
            PresentDirtyDc(_memDc, _width, _height, dirty, _constantAlpha);
        }
    }

    /// <summary>Exact degree elevation of a quadratic Bezier (q0, q1, q2) to a GDI+ cubic Bezier.</summary>
    public static void DrawQuadraticBezier(Graphics g, Pen pen, PointF q0, PointF q1, PointF q2)
    {
        const float twoThirds = 2f / 3f;
        var c1 = new PointF(q0.X + twoThirds * (q1.X - q0.X), q0.Y + twoThirds * (q1.Y - q0.Y));
        var c2 = new PointF(q2.X + twoThirds * (q1.X - q2.X), q2.Y + twoThirds * (q1.Y - q2.Y));
        g.DrawBezier(pen, q0, c1, c2, q2);
    }

    private static Rectangle ComputeCanvasBounds(int startX, int startY)
    {
        var screens = Screen.AllScreens;
        if (screens.Length <= 1)
        {
            IntPtr hMon = Win32Api.MonitorFromPoint(new Win32Api.POINT { X = startX, Y = startY }, Win32Api.MONITOR_DEFAULTTONEAREST);
            var mi = new Win32Api.MONITORINFO { cbSize = Marshal.SizeOf<Win32Api.MONITORINFO>() };
            if (Win32Api.GetMonitorInfo(hMon, ref mi))
                return Rectangle.FromLTRB(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom);
            return Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        }

        // Multi-monitor: union of all screens' WorkingArea so cross-monitor strokes are never clipped and taskbars stay untouched
        int left = int.MaxValue, top = int.MaxValue, right = int.MinValue, bottom = int.MinValue;
        foreach (var scr in screens)
        {
            var wa = scr.WorkingArea;
            if (wa.Left < left) left = wa.Left;
            if (wa.Top < top) top = wa.Top;
            if (wa.Right > right) right = wa.Right;
            if (wa.Bottom > bottom) bottom = wa.Bottom;
        }
        return Rectangle.FromLTRB(left, top, right, bottom);
    }

    private PointF ToLocalClamped(int physX, int physY) => new(
        Math.Clamp(physX - _originX, 0, _width - 1),
        Math.Clamp(physY - _originY, 0, _height - 1));

    private static PointF Mid(PointF a, PointF b) => new((a.X + b.X) * 0.5f, (a.Y + b.Y) * 0.5f);
    private static float DistSq(PointF a, PointF b) { float dx = a.X - b.X, dy = a.Y - b.Y; return dx * dx + dy * dy; }

    private static void ExpandBounds(ref float minX, ref float minY, ref float maxX, ref float maxY, params PointF[] pts)
    {
        foreach (var p in pts)
        {
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }
    }

    public void ClearAndHide()
    {
        _active = false;
        _pointCount = 0;
        HideWindow();
        ReleaseSurface();
    }

    private void ReleaseSurface()
    {
        // Dispose GDI+ wrappers BEFORE deleting underlying DIBSection memory!
        _pen?.Dispose();
        _pen = null;
        _graphics?.Dispose();
        _graphics = null;
        _wrappedBitmap?.Dispose();
        _wrappedBitmap = null;

        if (_memDc != IntPtr.Zero)
        {
            if (_oldObj != IntPtr.Zero)
            {
                SelectObject(_memDc, _oldObj);
                _oldObj = IntPtr.Zero;
            }
            if (_hDib != IntPtr.Zero)
            {
                DeleteObject(_hDib);
                _hDib = IntPtr.Zero;
            }
            DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
        }
    }

    public override void Dispose()
    {
        ClearAndHide();
        base.Dispose();
    }
}
