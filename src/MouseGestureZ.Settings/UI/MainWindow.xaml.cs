using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using MouseGestureZ.Native;
using MouseGestureZ.Services;
using MouseGestureZ.UI.Dialogs;
using MouseGestureZ.UI.Pages;

namespace MouseGestureZ.UI;

public partial class MainWindow : Window
{
    private readonly ConfigService _configService;
    private readonly LogService _logService;
    private readonly StartupService _startupService;

    // Pages are built when first opened: most visits only touch one of the seven
    private GesturesPage? _gesturesPage;
    private HotkeysPage? _hotkeysPage;
    private EdgeTriggersPage? _edgeTriggersPage;
    private TargetsPage? _targetsPage;
    private AppearancePage? _appearancePage;
    private LogsPage? _logsPage;
    private SettingsPage? _settingsPage;

    private readonly FileSystemWatcher? _configWatcher;
    private readonly DispatcherTimer _reloadDebounceTimer;
    private readonly DispatcherTimer _statusTimer;
    private long _lastSelfSaveTick;
    private bool _loading;

    public MainWindow(ConfigService configService, StartupService startupService, LogService logService)
    {
        InitializeComponent();
        _configService = configService;

        _startupService = startupService;
        _logService = logService;

        _configService.ConfigChanged += _ => _lastSelfSaveTick = Environment.TickCount64;

        // Debounced FileSystemWatcher keeps Settings status in sync when user toggles Pause/Resume from daemon tray
        _reloadDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _reloadDebounceTimer.Tick += (_, _) =>
        {
            _reloadDebounceTimer.Stop();
            if (Environment.TickCount64 - _lastSelfSaveTick < 700) return;
            if (!_configService.Reload(notify: false)) return;
            // The rows on screen still point into the configuration that was just replaced. Without a refresh, their
            // switches would keep changing the old objects and nothing would be saved.
            RefreshCurrentPage();
            SyncGlobalToggle();
        };

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _statusTimer.Tick += (_, _) => UpdateStatus();
        _statusTimer.Start();

        try
        {
            string? dir = Path.GetDirectoryName(_configService.ConfigPath);
            string file = Path.GetFileName(_configService.ConfigPath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                _configWatcher = new FileSystemWatcher(dir, file)
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                    EnableRaisingEvents = true
                };
                _configWatcher.Changed += OnExternalConfigChanged;
                _configWatcher.Renamed += OnExternalConfigChanged;
            }
        }
        catch { }

        SyncGlobalToggle();
        PageHost.Content = _gesturesPage = new GesturesPage(configService);
    }

    private void OnExternalConfigChanged(object sender, FileSystemEventArgs e)
    {
        if (Environment.TickCount64 - _lastSelfSaveTick < 700) return;
        Dispatcher.BeginInvoke(() =>
        {
            _reloadDebounceTimer.Stop();
            _reloadDebounceTimer.Start();
        });
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        Win32Api.ApplyModernWindowChrome(hwnd, ThemeManager.IsDarkModeActive, useMica: false);
    }

    protected override void OnClosed(EventArgs e)
    {
        _appearancePage?.FlushPendingSave();
        _statusTimer.Stop();
        _reloadDebounceTimer.Stop();
        if (_configWatcher != null)
        {
            _configWatcher.EnableRaisingEvents = false;
            _configWatcher.Dispose();
        }
        base.OnClosed(e);
    }

    public void SyncGlobalToggle()
    {
        _loading = true;
        GlobalEnableCheck.IsChecked = _configService.Current.Engine.Enabled;
        _loading = false;
        UpdateStatus();
    }

    /// <summary>The config only says what the daemon should do. Whether it is running at all has to be checked.</summary>
    private void UpdateStatus()
    {
        bool running = DaemonIpcServer.IsInstanceRunning(DaemonIpcServer.DaemonMutexName);
        bool enabled = _configService.Current.Engine.Enabled;
        StatusSubtitle.Text = !running ? "后台未运行" : enabled ? "运行中" : "已暂停";
        StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,
            !running ? "DangerBrush" : enabled ? "SuccessBrush" : "TertiaryTextBrush");
        StartDaemonBtn.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnStartDaemon(object sender, RoutedEventArgs e)
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "MouseGestureZ.exe");
        try
        {
            if (!File.Exists(exe)) throw new FileNotFoundException($"未找到后台程序：{exe}");
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = AppContext.BaseDirectory });
        }
        catch (Exception ex)
        {
            FluentDialog.ShowAlert(this, "无法启动后台程序", ex.Message);
        }
    }

    public void RefreshAllPages()
    {
        ThemeManager.ApplyTheme(_configService.Current.Visual.Theme);
        SyncGlobalToggle();
        RefreshCurrentPage();
    }

    /// <summary>Only the visible page matters: every other page refreshes when it is opened.</summary>
    private void RefreshCurrentPage()
    {
        switch (PageHost.Content)
        {
            case GesturesPage p: p.RefreshAll(); break;
            case HotkeysPage p: p.RefreshAll(); break;
            case EdgeTriggersPage p: p.RefreshAll(); break;
            case TargetsPage p: p.RefreshAll(); break;
            case AppearancePage p: p.RefreshAll(); break;
            case SettingsPage p: p.RefreshAll(); break;
        }
    }

    private void OnNavChecked(object sender, RoutedEventArgs e)
    {
        if (PageHost == null || _configService == null) return;
        System.Windows.Controls.UserControl? page = null;
        if (sender == NavGestures) page = _gesturesPage ??= new GesturesPage(_configService);
        else if (sender == NavHotkeys) page = _hotkeysPage ??= new HotkeysPage(_configService);
        else if (sender == NavEdges) page = _edgeTriggersPage ??= new EdgeTriggersPage(_configService);
        else if (sender == NavTargets) page = _targetsPage ??= new TargetsPage(_configService);
        else if (sender == NavAppearance) page = _appearancePage ??= new AppearancePage(_configService);
        else if (sender == NavLogs) page = _logsPage ??= new LogsPage(_logService);
        else if (sender == NavSettings) page = _settingsPage ??= new SettingsPage(_configService, _startupService, RefreshAllPages);
        if (page == null) return;

        PageHost.Content = page;
        if (page is LogsPage logs) logs.RefreshLogs();
        else RefreshCurrentPage();
    }

    private void OnGlobalEnableChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _configService.Current.Engine.Enabled = GlobalEnableCheck.IsChecked == true;
        _configService.Save();
        UpdateStatus();
    }
}
