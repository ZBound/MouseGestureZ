using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MouseGestureZ.UI;

public sealed class TrayIconManager : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _toggleItem;
    private readonly Icon _activeIcon;
    private readonly Icon _pausedIcon;
    private bool? _lastEnabledState;

    public event Action? OpenSettingsRequested;
    public event Action? ToggleEnabledRequested;
    public event Action? ReloadConfigRequested;
    public event Action? ExitRequested;

    public TrayIconManager()
    {
        _activeIcon = CreateFluentIcon(active: true);
        _pausedIcon = CreateFluentIcon(active: false);

        _menu = new ContextMenuStrip
        {
            ShowImageMargin = false,
            Font = new Font("Microsoft YaHei UI", 9.5f),
            Padding = new Padding(4)
        };
        _menu.Opening += (_, _) => ApplyMenuTheme();

        var openItem = new ToolStripMenuItem("打开设置") { Padding = new Padding(8, 5, 16, 5) };
        openItem.Click += (_, _) => OpenSettingsRequested?.Invoke();

        _toggleItem = new ToolStripMenuItem("暂停手势与热键") { Padding = new Padding(8, 5, 16, 5) };
        _toggleItem.Click += (_, _) => ToggleEnabledRequested?.Invoke();

        var reloadItem = new ToolStripMenuItem("重新加载配置") { Padding = new Padding(8, 5, 16, 5) };
        reloadItem.Click += (_, _) => ReloadConfigRequested?.Invoke();

        var exitItem = new ToolStripMenuItem("退出 MouseGestureZ") { Padding = new Padding(8, 5, 16, 5) };
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        _menu.Items.Add(openItem);
        _menu.Items.Add(_toggleItem);
        _menu.Items.Add(reloadItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);

        ApplyMenuTheme();

        _notifyIcon = new NotifyIcon
        {
            Icon = _activeIcon,
            Text = "MouseGestureZ - 运行中",
            ContextMenuStrip = _menu,
            Visible = true
        };
        _lastEnabledState = true;
        _notifyIcon.DoubleClick += (_, _) => OpenSettingsRequested?.Invoke();
    }

    public void UpdateState(bool enabled)
    {
        if (_lastEnabledState == enabled) return;
        _lastEnabledState = enabled;

        _notifyIcon.Icon = enabled ? _activeIcon : _pausedIcon;
        _notifyIcon.Text = enabled ? "MouseGestureZ - 运行中" : "MouseGestureZ - 已暂停";
        _toggleItem.Text = enabled ? "暂停手势与热键" : "恢复手势与热键";
    }

    /// <summary>Re-registers the tray icon cleanly after Explorer (TaskbarCreated) restarts.</summary>
    public void EnsureVisible()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Visible = true;
    }

    private void ApplyMenuTheme()
    {
        bool dark = IsSystemTaskbarDark();
        _menu.Renderer = new FluentTrayMenuRenderer(dark);
        _menu.BackColor = dark ? Color.FromArgb(43, 43, 43) : Color.FromArgb(250, 250, 250);
        Color fg = dark ? Color.FromArgb(245, 245, 245) : Color.FromArgb(27, 27, 27);
        foreach (ToolStripItem item in _menu.Items)
            item.ForeColor = fg;
    }

    private static bool IsSystemTaskbarDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("SystemUsesLightTheme") is int sysVal) return sysVal == 0;
            if (key?.GetValue("AppsUseLightTheme") is int appVal) return appVal == 0;
        }
        catch { }
        return true;
    }

    /// <summary>Matches the multi-resolution Fluent rounded-square app.ico design.</summary>
    private static Icon CreateFluentIcon(bool active)
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);

        var rect = new RectangleF(2, 2, 28, 28);
        using var path = new GraphicsPath();
        float d = 15f;
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();

        Color c1 = active ? Color.FromArgb(0, 148, 245) : Color.FromArgb(128, 128, 128);
        Color c2 = active ? Color.FromArgb(0, 94, 184) : Color.FromArgb(88, 88, 88);
        using var grad = new LinearGradientBrush(rect, c1, c2, 45f);
        g.FillPath(grad, path);

        using var pen = new Pen(Color.White, 3.4f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        g.DrawLines(pen, new[] { new PointF(8, 22), new PointF(18.5f, 22), new PointF(18.5f, 10) });
        g.DrawLines(pen, new[] { new PointF(13.5f, 14.5f), new PointF(18.5f, 9), new PointF(23.5f, 14.5f) });

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(hIcon);
            return (Icon)tmp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _activeIcon.Dispose();
        _pausedIcon.Dispose();
    }

    private sealed class FluentTrayMenuRenderer : ToolStripProfessionalRenderer
    {
        private readonly bool _dark;

        public FluentTrayMenuRenderer(bool dark) : base(new FluentTrayColorTable(dark)) => _dark = dark;

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (e.Item.Selected)
            {
                var r = new Rectangle(3, 1, e.Item.Width - 6, e.Item.Height - 2);
                using var b = new SolidBrush(_dark ? Color.FromArgb(62, 62, 62) : Color.FromArgb(232, 232, 232));
                e.Graphics.FillRectangle(b, r);
            }
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using var p = new Pen(_dark ? Color.FromArgb(68, 68, 68) : Color.FromArgb(224, 224, 224));
            e.Graphics.DrawLine(p, 8, y, e.Item.Width - 8, y);
        }
    }

    private sealed class FluentTrayColorTable : ProfessionalColorTable
    {
        private readonly bool _dark;
        public FluentTrayColorTable(bool dark) => _dark = dark;
        public override Color ToolStripDropDownBackground => _dark ? Color.FromArgb(43, 43, 43) : Color.FromArgb(250, 250, 250);
        public override Color MenuBorder => _dark ? Color.FromArgb(72, 72, 72) : Color.FromArgb(212, 212, 212);
        public override Color ImageMarginGradientBegin => ToolStripDropDownBackground;
        public override Color ImageMarginGradientMiddle => ToolStripDropDownBackground;
        public override Color ImageMarginGradientEnd => ToolStripDropDownBackground;
    }
}
