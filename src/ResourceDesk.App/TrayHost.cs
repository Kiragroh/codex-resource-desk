using System.ComponentModel;
using System.Windows;
using Forms = System.Windows.Forms;

namespace ResourceDesk.App;

internal sealed class TrayHost : IDisposable
{
    private readonly MainWindow _window;
    private readonly Forms.NotifyIcon _notify;
    private readonly Forms.ContextMenuStrip _menu = new();
    private readonly Forms.ToolStripMenuItem _status = new("Reading resource data…") { Enabled = false };
    private readonly Forms.ToolStripMenuItem _pause = new("Pause resource monitoring");
    private readonly System.Drawing.Icon _icon;
    private readonly Forms.ToolStripMenuItem _chats = new("Chats · connecting");
    private System.Drawing.Icon? _badgeIcon;
    private (int Running, int Finished) _badgeCounts = (-1, -1);
    private bool _exiting, _explained, _disposed;
    public bool IsVisible => !_disposed && _notify.Visible;

    public TrayHost(MainWindow window)
    {
        _window = window;
        using var resource = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/ResourceDesk.ico")).Stream;
        using var loaded = new System.Drawing.Icon(resource);
        _icon = (System.Drawing.Icon)loaded.Clone();
        _menu.Items.Add(_status);
        _menu.Items.Add(_chats);
        var finishedMode = new Forms.ToolStripMenuItem("Count all finishes since start") { CheckOnClick = true };
        finishedMode.CheckedChanged += (_, _) => { _window.Chats.CountAllFinished = finishedMode.Checked; UpdateStatus(); };
        _menu.Items.Add(finishedMode);
        _chats.DropDownOpening += (_, _) => PopulateChats();
        _window.Chats.ActivityChanged += UpdateStatus;
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add("Open Resource Desk", null, (_, _) => Dispatch(Open));
        _menu.Items.Add("Open chats", null, (_, _) => Dispatch(() => { Open(); _window.ShowChats(); }));
        _menu.Items.Add("Find sessions (Claude + Codex)", null, (_, _) => Dispatch(async () => { Open(); await _window.ShowSessionsAsync(); }));
        _menu.Items.Add("Free RAM…", null, (_, _) => Dispatch(async () => { Open(); await _window.FreeRamAsync(); }));
        _menu.Items.Add("Refresh now", null, (_, _) => Dispatch(async () => await _window.RefreshMonitoringAsync()));
        _pause.Click += (_, _) => Dispatch(async () => await _window.ToggleMonitoringAsync());
        _menu.Items.Add(_pause);
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add("Exit", null, (_, _) => Dispatch(Exit));
        _notify = new Forms.NotifyIcon { Icon = _icon, Text = "Resource Desk · starting", ContextMenuStrip = _menu, Visible = true };
        _notify.DoubleClick += (_, _) => Dispatch(Open);
        _window.Closing += WindowClosing;
        _window.MonitoringChanged += UpdateStatus;
        UpdateStatus();
    }
    private void Dispatch(Action action) { if (!_disposed && !Application.Current.Dispatcher.HasShutdownStarted) Application.Current.Dispatcher.BeginInvoke(action); }
    public void Open()
    {
        if (_disposed) return;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        foreach (Window owned in _window.OwnedWindows) if (owned.IsVisible) owned.Activate();
    }
    public void Hide() { if (!_disposed) _window.Hide(); }
    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (_exiting) return;
        e.Cancel = true; Hide();
        if (!_explained)
        {
            _explained = true;
            _notify.ShowBalloonTip(2500, "Resource Desk is in the tray", "Monitoring keeps its current state. Double-click the icon to open; choose Exit to quit.", Forms.ToolTipIcon.Info);
        }
    }
    private void UpdateStatus()
    {
        if (_disposed) return;
        var text = _window.Chats.ActivitySummary + " | " + _window.MonitoringSummary;
        _chats.Text = "Chats · " + _window.Chats.ActivitySummary;
        var counts = (_window.Chats.RunningCount, _window.Chats.FinishedCount);
        if (_badgeCounts != counts)
        {
            var icon = TrayBadge.Create(_icon, counts.Item1, counts.Item2);
            var previous = _badgeIcon; _notify.Icon = icon; _badgeIcon = icon; _badgeCounts = counts; previous?.Dispose();
        }
        _notify.Text = text.Length > 127 ? text[..127] : text;
        _status.Text = text;
        _pause.Text = _window.IsMonitoringPaused ? "Resume resource monitoring" : "Pause resource monitoring";
    }
    private void PopulateChats()
    {
        foreach (Forms.ToolStripItem item in _chats.DropDownItems.Cast<Forms.ToolStripItem>().ToArray()) item.Dispose();
        _chats.DropDownItems.Clear();
        foreach (var chat in _window.Chats.ActiveChats.Take(12))
        {
            string id = chat.Id;
            string title = chat.Title.Length > 55 ? chat.Title[..55] + "…" : chat.Title;
            _chats.DropDownItems.Add($"{chat.Status} · {title} [{chat.Project}]", null, (_, _) => Dispatch(() => { Open(); _window.ShowChats(id); }));
        }
        if (_chats.DropDownItems.Count == 0) _chats.DropDownItems.Add(new Forms.ToolStripMenuItem("No observed active chats") { Enabled = false });
        if (_window.Chats.FinishedChats.Count > 0)
        {
            _chats.DropDownItems.Add(new Forms.ToolStripSeparator());
            foreach (var chat in _window.Chats.FinishedChats.Take(12))
            {
                string id = chat.Id;
                _chats.DropDownItems.Add("Finished · " + (chat.Title.Length > 55 ? chat.Title[..55] + "…" : chat.Title), null, (_, _) => Dispatch(() => { Open(); _window.ShowChats(id); UpdateStatus(); }));
            }
        }
    }
    public void Exit()
    {
        if (_window.IsActionBusy || _window.OwnedWindows.Cast<Window>().Any(w => w.IsVisible))
        {
            Open();
            _notify.ShowBalloonTip(2000, "Action in progress", "Finish the current action or dialog, then choose Exit again.", Forms.ToolTipIcon.Info);
            return;
        }
        _exiting = true;
        if (_window.Chats.HasDrafts && MessageBox.Show("Exit and discard your unsent drafts and queued messages? Closing the window instead keeps them in the tray.", "Resource Desk", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) { _exiting = false; return; }
        Dispose();
        Application.Current.Shutdown();
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _exiting = true;
        _window.Closing -= WindowClosing;
        _window.MonitoringChanged -= UpdateStatus;
        _window.Chats.ActivityChanged -= UpdateStatus;
        _window.Chats.Dispose();
        _notify.Visible = false; _notify.Dispose(); _menu.Dispose(); _badgeIcon?.Dispose(); _icon.Dispose();
    }
}
