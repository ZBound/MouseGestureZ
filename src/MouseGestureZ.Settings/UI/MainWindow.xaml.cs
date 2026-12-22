using System;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using MouseGestureZ.Native;
using MouseGestureZ.Services;
using MouseGestureZ.UI.Pages;

namespace MouseGestureZ.UI;

public partial class MainWindow : Window
{
    private readonly ConfigService _configService;
    private readonly GesturesPage _gesturesPage;
    private readonly HotkeysPage _hotkeysPage;
    private readonly EdgeTriggersPage _edgeTriggersPage;
    private readonly TargetsPage _targetsPage;
    private readonly AppearancePage _appearancePage;
    private readonly LogsPage _logsPage;
    private readonly SettingsPage _settingsPage;
    private readonly FileSystemWatcher? _configWatcher;
    private readonly DispatcherTimer _reloadDebounceTimer;
    private long _lastSelfSaveTick;
    private bool _loading;

    public MainWindow(ConfigService configService, StartupService startupService, LogService logService)
    {
        InitializeComponent();
        _configService = configService;

        _gesturesPage = new GesturesPage(configService);
        _hotkeysPage = new HotkeysPage(configService);
        _edgeTriggersPage = new EdgeTriggersPage(configService);
        _targetsPage = new TargetsPage(configService);
        _appearancePage = new AppearancePage(configService);
        _logsPage = new LogsPage(logService);
        _settingsPage = new SettingsPage(configService, startupService, RefreshAllPages);

        _configService.ConfigChanged += _ => _lastSelfSaveTick = Environment.TickCount64;

        // Debounced FileSystemWatcher keeps Settings status in sync when user toggles Pause/Resume from daemon tray
        _reloadDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _reloadDebounceTimer.Tick += (_, _) =>
        {
            _reloadDebounceTimer.Stop();
            if (Environment.TickCount64 - _lastSelfSaveTick < 700) return;
            _configService.Reload(notify: false);
            SyncGlobalToggle();
        };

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
        PageHost.Content = _gesturesPage;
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
        bool en = _configService.Current.Engine.Enabled;
        GlobalEnableCheck.IsChecked = en;
        StatusSubtitle.Text = en ? "运行中" : "已暂停";
        StatusDot.Fill = (System.Windows.Media.Brush)FindResource(en ? "SuccessBrush" : "TertiaryTextBrush");
        _loading = false;
    }

    public void RefreshAllPages()
    {
        ThemeManager.ApplyTheme(_configService.Current.Visual.Theme);
        SyncGlobalToggle();
        _gesturesPage.RefreshAll();
        _hotkeysPage.RefreshAll();
        _edgeTriggersPage.RefreshAll();
        _targetsPage.RefreshAll();
        _appearancePage.RefreshAll();
        _settingsPage.RefreshAll();
    }

    private void OnNavChecked(object sender, RoutedEventArgs e)
    {
        if (PageHost == null) return;
        if (sender == NavGestures) { _gesturesPage.RefreshAll(); PageHost.Content = _gesturesPage; }
        else if (sender == NavHotkeys) { _hotkeysPage.RefreshAll(); PageHost.Content = _hotkeysPage; }
        else if (sender == NavEdges) { _edgeTriggersPage.RefreshAll(); PageHost.Content = _edgeTriggersPage; }
        else if (sender == NavTargets) { _targetsPage.RefreshAll(); PageHost.Content = _targetsPage; }
        else if (sender == NavAppearance) { _appearancePage.RefreshAll(); PageHost.Content = _appearancePage; }
        else if (sender == NavLogs) { _logsPage.RefreshLogs(); PageHost.Content = _logsPage; }
        else if (sender == NavSettings) { _settingsPage.RefreshAll(); PageHost.Content = _settingsPage; }
    }

    private void OnGlobalEnableChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool en = GlobalEnableCheck.IsChecked == true;
        _configService.Current.Engine.Enabled = en;
        _configService.Save();
        StatusSubtitle.Text = en ? "运行中" : "已暂停";
        StatusDot.Fill = (System.Windows.Media.Brush)FindResource(en ? "SuccessBrush" : "TertiaryTextBrush");
    }
}
