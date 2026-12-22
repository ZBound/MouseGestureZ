using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MouseGestureZ.Services;

namespace MouseGestureZ.UI.Pages;

public partial class LogsPage : System.Windows.Controls.UserControl
{
    private readonly LogService _log;
    private readonly DispatcherTimer _pollTimer;
    private int _lastCount = -1;
    private string _lastLine = string.Empty;

    public LogsPage(LogService log)
    {
        InitializeComponent();
        _log = log;
        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _pollTimer.Tick += (_, _) => { if (IsVisible) RefreshLogs(); };
        Loaded += (_, _) => { RefreshLogs(); _pollTimer.Start(); };
        Unloaded += (_, _) => _pollTimer.Stop();
    }

    public void RefreshLogs()
    {
        var lines = _log.ReadLogFileLines();
        string tail = lines.Length > 0 ? lines[^1] : string.Empty;
        if (lines.Length == _lastCount && string.Equals(tail, _lastLine, StringComparison.Ordinal))
            return;
        _lastCount = lines.Length;
        _lastLine = tail;

        LogList.DisplayMemberPath = null;
        LogList.ItemsSource = lines;
        if (lines.Length > 0) LogList.ScrollIntoView(lines[^1]);
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        try { System.Windows.Clipboard.SetText(string.Join(Environment.NewLine, _log.ReadLogFileLines())); } catch { }
    }

    private void OnClear(object sender, RoutedEventArgs e)
    {
        _log.Clear();
        _lastCount = -1;
        _lastLine = string.Empty;
        RefreshLogs();
    }
}
