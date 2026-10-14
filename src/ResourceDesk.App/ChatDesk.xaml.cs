using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ResourceDesk.Core;

namespace ResourceDesk.App;

public sealed class ChatRow(ChatEntry entry) : INotifyPropertyChanged
{
    public ChatEntry Entry = entry;
    public string Id => Entry.Id;
    public string Title => Entry.Title;
    public string Project => Entry.Project;
    public string When => DateTimeOffset.FromUnixTimeMilliseconds(Entry.UpdatedAt).LocalDateTime.ToString("MMM d · HH:mm");
    public string Status { get; set; } = "Not connected";
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Changed() => PropertyChanged?.Invoke(this, new(null));
}

public partial class ChatDesk : UserControl, IDisposable
{
    readonly ObservableCollection<ChatRow> _visible = [];
    readonly Dictionary<string, ChatRow> _rows = [];
    readonly Dictionary<string, ChatState> _states = [];
    readonly Dictionary<string, string> _drafts = [];
    readonly HashSet<string> _uncertain = [];
    readonly HashSet<string> _following = [];
    readonly ChatActivityTracker _activity = new();
    public bool CountAllFinished { get; set; }
    public int RunningCount => ActiveChats.Count(r => r.Status == "Working");
    public int FinishedCount => CountAllFinished ? _activity.TotalFinished : _activity.Unseen.Count;
    public IReadOnlyList<ChatRow> FinishedChats => _activity.Unseen.Select(id => _rows.GetValueOrDefault(id)).OfType<ChatRow>().ToArray();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    DesktopChatConnection? _connection;
    ChatRow? _selected;
    DateTime _lastCatalog;
    bool _refreshing, _sending, _disposed, _demo, _changing;
    long _renderedRevision = -2;
    public event Action? ActivityChanged;
    public bool IsSending => _sending;
    public bool HasDrafts => !string.IsNullOrWhiteSpace(Composer.Text) || _drafts.Values.Any(s => !string.IsNullOrWhiteSpace(s));
    public IReadOnlyList<ChatRow> ActiveChats => _rows.Values.Where(r => r.Status is "Working" or "Needs attention").OrderByDescending(r => r.Status == "Needs attention").ToArray();
    public string ActivitySummary => _connection?.Connected == true ? $"{RunningCount} working · {FinishedCount} finished · {ActiveChats.Count(r => r.Status == "Needs attention")} need attention" : _demo ? "Demo chats" : "Chats offline";

    public ChatDesk()
    {
        InitializeComponent(); ChatList.ItemsSource = _visible;
        _timer.Tick += async (_, _) => { Paint(); if (DateTime.UtcNow - _lastCatalog > TimeSpan.FromSeconds(30)) await RefreshAsync(); };
    }
    public async Task StartAsync(bool demo)
    {
        _demo = demo;
        if (demo)
        {
            foreach (var entry in new[] {
                new ChatEntry("11111111-1111-1111-1111-111111111111", "Build the resource companion", "Resource Desk", "", DateTimeOffset.Now.ToUnixTimeMilliseconds(), ""),
                new ChatEntry("22222222-2222-2222-2222-222222222222", "Review the release notes", "Website", "", DateTimeOffset.Now.AddHours(-1).ToUnixTimeMilliseconds(), "") }) _rows[entry.Id] = new(entry);
            _rows.Values.First().Status = "Working"; _rows.Values.Last().Status = "Ready";
            ConnectionLabel.Text = "DEMO · Simulated chats · Sending disabled"; ApplyFilter(); ChatList.SelectedIndex = 0;
            Messages.ItemsSource = new[] { new ChatMessage("You", "Can I keep an eye on my Codex chats from here?"), new ChatMessage("Codex · update", "The local chat view is taking shape. Your projects stay visible, and the tray shows which conversations are working.") };
            return;
        }
        await RefreshAsync(); _timer.Start();
    }
    async Task EnsureConnected()
    {
        if (_connection?.Connected == true) return;
        _connection?.Dispose(); _following.Clear();
        foreach (var state in _states.Values) state.Stale();
        var connection = new DesktopChatConnection(); _connection = connection;
        connection.Broadcast += message =>
        {
            if (_disposed || Dispatcher.HasShutdownStarted) return;
            Dispatcher.Invoke(() => { if (!_disposed && _connection == connection) OnBroadcast(message); });
        };
        connection.Disconnected += () =>
        {
            if (_disposed || Dispatcher.HasShutdownStarted) return;
            Dispatcher.BeginInvoke(() => { if (_connection != connection) return; foreach (var state in _states.Values) state.Stale(); _following.Clear(); Paint(); });
        };
        await connection.ConnectAsync();
    }
    async Task RefreshAsync()
    {
        if (_refreshing || _demo || _disposed) return;
        _refreshing = true; _lastCatalog = DateTime.UtcNow;
        try
        {
            var catalog = await Task.Run(() => ChatCatalog.Read());
            if (_disposed) return;
            var ids = catalog.Select(c => c.Id).ToHashSet();
            _activity.Retain(ids);
            foreach (var id in _rows.Keys.Where(id => !ids.Contains(id)).ToArray()) { _rows.Remove(id); _states.Remove(id); }
            foreach (var entry in catalog)
                if (_rows.TryGetValue(entry.Id, out var row)) { row.Entry = entry; row.Changed(); }
                else _rows[entry.Id] = new(entry);
            ApplyFilter();
            await EnsureConnected();
            // Subscribe only to existing owners. This never resumes dormant chats or starts MCPs.
            var watch = catalog.Take(50).Select(c => c.Id).Concat(_selected == null ? [] : new[] { _selected.Id }).Concat(ActiveChats.Select(r => r.Id)).Distinct().ToArray();
            foreach (var id in _following.Where(id => !watch.Contains(id)).ToArray())
            {
                if (_states.TryGetValue(id, out var state)) { await _connection!.FollowAsync(id, state.Owner, false); state.Stale(); }
                _following.Remove(id);
            }
            foreach (var batch in watch.Chunk(6)) await Task.WhenAll(batch.Select(id => WatchAsync(id)));
            ConnectionLabel.Text = "Connected to your Codex desktop";
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or InvalidOperationException)
        { ConnectionLabel.Text = "Desktop unavailable · Open Codex, then Refresh chats"; }
        finally { _refreshing = false; Paint(); }
    }
    async Task WatchAsync(string id, bool reload = false)
    {
        if (_disposed || _connection?.Connected != true) return;
        if (!reload && _following.Contains(id) && _states.GetValueOrDefault(id)?.Fresh == true) return;
        try
        {
            var owner = await _connection.FindOwnerAsync(id);
            if (_disposed) return;
            if (!_states.TryGetValue(id, out var state)) _states[id] = state = new();
            if (reload || _following.Contains(id)) await _connection.FollowAsync(id, owner, false);
            state.Owner = owner; state.Stale(); _following.Add(id);
            _activity.Observe(id, "Unknown");
            await _connection.FollowAsync(id, owner, true);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException)
        { if (_states.TryGetValue(id, out var state)) state.Stale(); _following.Remove(id); }
    }
    void OnBroadcast(JsonObject message)
    {
        var method = message["method"]?.ToString();
        var p = message["params"];
        if (method == "client-status-changed" && p?["status"]?.ToString() == "disconnected")
        {
            foreach (var state in _states.Values.Where(s => s.Owner == p["clientId"]?.ToString())) state.Stale();
            _lastCatalog = DateTime.MinValue; return;
        }
        if (method == "thread-stream-following-status-requested" && p?["hostId"]?.ToString() == "local")
        {
            string requested = p["conversationId"]?.ToString() ?? "";
            if (_following.Contains(requested)) { _states.GetValueOrDefault(requested)?.Stale(); _lastCatalog = DateTime.MinValue; }
            return;
        }
        if (method != "thread-stream-state-changed" || p?["hostId"]?.ToString() != "local") return;
        string id = p["conversationId"]?.ToString() ?? "";
        if (!_states.TryGetValue(id, out var current) || current.Owner != message["sourceClientId"]?.ToString()) return;
        if (message["version"]?.GetValue<int>() != 11) { current.Stale(); ConnectionLabel.Text = "Desktop protocol changed · Use the official app"; return; }
        if (p["change"] is JsonObject change)
        {
            if (!current.Apply(change, _selected?.Id == id)) _lastCatalog = DateTime.MinValue;
            _activity.Observe(id, current.Status);
        }
    }
    void Paint()
    {
        if (_disposed || _demo) return;
        foreach (var row in _rows.Values)
        {
            string status = _connection?.Connected != true ? "Offline" : _states.GetValueOrDefault(row.Id)?.Status ?? "Not loaded";
            _activity.Observe(row.Id, status);
            if (row.Status != status) { row.Status = status; row.Changed(); }
        }
        if (_selected != null && IsVisible && Window.GetWindow(this)?.IsActive == true) _activity.Seen(_selected.Id);
        ActivityLabel.Text = ActivitySummary;
        Footer.Text = $"Desktop preview · Watching 50 recent + selected/active chats · {_rows.Count}{(_rows.Count == 500 ? "+" : "")} listed · Approvals stay in Codex";
        if (_selected != null)
        {
            ChatTitle.Text = _selected.Title;
            ChatSubtitle.Text = $"{_selected.Project}   ·   {_selected.Status}";
            if (_states.TryGetValue(_selected.Id, out var state) && state.FullHistory && state.Revision != _renderedRevision)
            {
                bool bottom = HistoryScroll.ScrollableHeight - HistoryScroll.VerticalOffset < 70;
                Messages.ItemsSource = state.Messages(); _renderedRevision = state.Revision;
                HistoryNote.Text = "Recent messages · Select and copy text · Open Codex for full history, tools and attachments";
                if (bottom) Dispatcher.BeginInvoke(HistoryScroll.ScrollToEnd);
            }
        }
        UpdateSend(); ActivityChanged?.Invoke();
    }
    void ApplyFilter()
    {
        var selectedId = _selected?.Id;
        var query = Search.Text.Trim();
        var wanted = _rows.Values.Where(r => query.Length == 0 || r.Title.Contains(query, StringComparison.OrdinalIgnoreCase) || r.Project.Contains(query, StringComparison.OrdinalIgnoreCase)).OrderByDescending(r => r.Entry.UpdatedAt).ThenBy(r => r.Id).ToArray();
        _changing = true;
        try
        {
            // Preserve row objects and selection during periodic refresh.
            for (int i = 0; i < wanted.Length; i++)
            {
                int old = _visible.IndexOf(wanted[i]);
                if (old < 0) _visible.Insert(i, wanted[i]); else if (old != i) _visible.Move(old, i);
            }
            while (_visible.Count > wanted.Length) _visible.RemoveAt(_visible.Count - 1);
            ChatList.SelectedItem = _visible.FirstOrDefault(r => r.Id == selectedId);
        }
        finally { _changing = false; }
        if (ChatList.SelectedItem == null && _selected != null) ClearSelection();
    }
    void ClearSelection()
    {
        SaveDraft(); if (_selected != null) _states.GetValueOrDefault(_selected.Id)?.Trim();
        _selected = null; Composer.Text = ""; Messages.ItemsSource = null; ChatTitle.Text = "Choose a conversation"; ChatSubtitle.Text = ""; OpenButton.IsEnabled = false; UpdateSend();
    }
    void SaveDraft() { if (_selected != null) _drafts[_selected.Id] = Composer.Text; }
    async void Selected_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_changing) return;
        SaveDraft(); if (_selected != null) _states.GetValueOrDefault(_selected.Id)?.Trim();
        _selected = ChatList.SelectedItem as ChatRow;
        _renderedRevision = -2; Messages.ItemsSource = null;
        Composer.Text = _selected == null ? "" : _drafts.GetValueOrDefault(_selected.Id, "");
        OpenButton.IsEnabled = _selected != null && !_demo;
        if (_selected == null) { ClearSelection(); return; }
        ChatTitle.Text = _selected.Title; ChatSubtitle.Text = _selected.Project;
        HistoryNote.Text = _demo ? "DEMO · Simulated conversation" : "Loading recent messages. If this chat is not loaded, open it in Codex once, then refresh.";
        UpdateSend();
        if (!_demo) { await WatchAsync(_selected.Id, true); Paint(); }
    }
    void UpdateSend()
    {
        bool ready = !_demo && !_sending && _selected?.Status == "Ready" && _connection?.Connected == true && !_uncertain.Contains(_selected.Id);
        SendButton.IsEnabled = ready && !string.IsNullOrWhiteSpace(Composer.Text);
        SendHint.Text = _sending ? "Sending once…" : _demo ? "Demo · Sending disabled" : _selected == null ? "Select a chat to write a message." : _uncertain.Contains(_selected.Id) ? "Delivery could not be confirmed. Check Codex before sending again." : ready ? "Ctrl+Enter to send · Uses this chat’s existing settings" : "Open Codex to load the chat, finish work or answer a pending request.";
    }
    async void Send_Click(object sender, RoutedEventArgs e)
    {
        if (!SendButton.IsEnabled || _selected == null || _connection == null) return;
        var row = _selected; var text = Composer.Text; var connection = _connection;
        _sending = true; UpdateSend();
        bool dispatched = false;
        try
        {
            var owner = await connection.FindOwnerAsync(row.Id);
            if (_states.GetValueOrDefault(row.Id) is not { Fresh: true, Status: "Ready" } state || state.Owner != owner) throw new IOException("The chat state changed. Refresh before sending.");
            dispatched = true;
            state.Stale();
            await connection.SendAsync(row.Id, owner, text, Guid.NewGuid().ToString());
            if (_selected?.Id == row.Id && Composer.Text == text) Composer.Clear();
            _drafts.Remove(row.Id);
            SendHint.Text = "Message accepted by Codex.";
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException)
        {
            if (dispatched) _uncertain.Add(row.Id);
            MessageBox.Show(dispatched ? "Codex may already have received this message. It will not be sent again automatically. Check the chat in Codex; your draft is preserved." : "The chat is no longer ready. Open Codex or refresh, then try again. Your draft is preserved.", "Resource Desk", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally { _sending = false; Paint(); }
    }
    public void OpenChat(string id)
    {
        var row = _rows.GetValueOrDefault(id); if (row == null) return;
        Search.Clear(); ChatList.SelectedItem = row;
        if (IsVisible) _activity.Seen(id);
    }
    internal async Task CheckLiveViewAsync()
    {
        if (_rows.Count == 0 || _connection?.Connected != true) throw new InvalidOperationException("Chat catalog or desktop connection unavailable.");
        var row = _rows.Values.OrderByDescending(r => r.Entry.UpdatedAt).First();
        OpenChat(row.Id);
        var wait = Stopwatch.StartNew();
        while (_states.GetValueOrDefault(row.Id) is not { FullHistory: true, Fresh: true })
        { if (wait.Elapsed > TimeSpan.FromSeconds(12)) throw new TimeoutException("Selected chat snapshot missing."); await Task.Delay(100); }
        Paint();
        if (Messages.Items.Count == 0 || SendButton.IsEnabled) throw new InvalidOperationException("Messages or empty-composer guard failed.");
        Composer.Text = "Disposable UI fixture draft — never sent";
        Search.Text = "no-matching-chat-fixture";
        if (_selected != null || SendButton.IsEnabled) throw new InvalidOperationException("Empty search retained send target.");
        Search.Clear(); OpenChat(row.Id);
        if (Composer.Text != "Disposable UI fixture draft — never sent") throw new InvalidOperationException("Draft lost on chat switch.");
        Composer.Clear(); _drafts.Clear();
        await Task.Delay(1000); Paint();
        Console.WriteLine($"PASS: native chat view: {_rows.Count} rows, {_following.Count} subscriptions, message rendering, empty-send guard, search, draft restore. No prompts sent.");
    }
    void Open_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null || _demo) return;
        try { Process.Start(new ProcessStartInfo(DesktopChatConnection.ThreadUri(_selected.Id).AbsoluteUri) { UseShellExecute = true }); }
        catch (Win32Exception) { MessageBox.Show("Windows could not open Codex. Start the official app and select this chat.", "Resource Desk"); }
    }
    void Search_Changed(object sender, TextChangedEventArgs e) { if (ChatList != null) ApplyFilter(); }
    void Composer_Changed(object sender, TextChangedEventArgs e) { if (SendButton != null) UpdateSend(); }
    async void Refresh_Click(object sender, RoutedEventArgs e) { await RefreshAsync(); if (_selected != null) await WatchAsync(_selected.Id, true); }
    void Composer_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; Send_Click(sender, e); } }
    public void Dispose() { _disposed = true; _timer.Stop(); _connection?.Dispose(); _states.Clear(); _drafts.Clear(); }
}
