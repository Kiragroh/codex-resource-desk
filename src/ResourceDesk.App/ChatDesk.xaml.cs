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
    public string Folder => Entry.Cwd;
    public string FolderLabel => string.IsNullOrWhiteSpace(Folder) ? "No folder recorded" : "Folder · " + string.Join(" / ", Folder.TrimEnd('\\', '/').Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).TakeLast(2));
    public string When => DateTimeOffset.FromUnixTimeMilliseconds(Entry.UpdatedAt).LocalDateTime.ToString("MMM d · HH:mm");
    public string Status { get; set; } = "Not connected";
    public bool Unseen { get; set; }
    public string QueueNote { get; set; } = "";
    public string MatchExcerpt { get; set; } = "";
    public string Kind => Status switch { "Working" => "working", "Needs attention" => "attention", "Error" => "error", "Ready" when Unseen => "new", "Ready" => "idle", _ => "unavailable" };
    public string StateLabel => Kind switch { "new" => "Finished · NEW", "idle" => "Ready", "unavailable" => Status is "Not loaded" or "Archived" ? Status : "Status unavailable", _ => Status };
    public string StateColor => Kind switch { "working" => "#80CCEE", "new" or "attention" or "error" => "#C5AFE0", _ => "#879BAF" };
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
    readonly ChatOutbox _outbox = new();
    readonly SemaphoreSlim _searchGate = new(1, 1);
    readonly Dictionary<string, string> _contentHits = [];
    CancellationTokenSource? _contentCancellation;
    long _searchGeneration;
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
    public bool IsSending => _sending || _modelBusy || _applyingModel;
    public bool HasDrafts => _outbox.Messages.Count > 0 || !string.IsNullOrWhiteSpace(Composer.Text) || _drafts.Values.Any(s => !string.IsNullOrWhiteSpace(s));
    public IReadOnlyList<ChatRow> ActiveChats => _rows.Values.Where(r => r.Status is "Working" or "Needs attention").OrderByDescending(r => r.Status == "Needs attention").ToArray();
    public string ActivitySummary => _connection?.Connected == true ? $"{RunningCount} working · {FinishedCount} finished · {ActiveChats.Count(r => r.Status == "Needs attention")} need attention" : _demo ? "Demo chats" : "Chats offline";

    public ChatDesk()
    {
        InitializeComponent(); ChatList.ItemsSource = _visible;
        _timer.Tick += async (_, _) => { Paint(); await DrainQueueAsync(); if (DateTime.UtcNow - _lastCatalog > TimeSpan.FromSeconds(30)) await RefreshAsync(); };
    }
    public async Task StartAsync(bool demo)
    {
        _demo = demo;
        if (demo)
        {
            var examples = new[] { ("Build the resource companion", "Resource Desk", "Working"), ("Review the release notes", "Website", "Ready"), ("Approve the design export", "Design studio", "Needs attention"), ("Plan next week’s improvements", "Resource Desk", "Ready"), ("Explore a new idea", "Personal", "Not loaded") };
            for (int i = 0; i < examples.Length; i++)
            {
                var (title, project, status) = examples[i];
                string id = $"00000000-0000-0000-0000-{i + 1:000000000000}";
                _rows[id] = new(new(id, title, project, Path.Combine(@"C:\Projects", project), DateTimeOffset.Now.AddMinutes(-i * 12).ToUnixTimeMilliseconds(), "")) { Status = status, Unseen = i == 1 };
            }
            var archived = new ChatEntry("99999999-9999-9999-9999-999999999999", "Archived design exploration", "Design studio", @"C:\Projects\ArchiveFixture", DateTimeOffset.Now.AddDays(-7).ToUnixTimeMilliseconds(), "", true);
            _rows[archived.Id] = new(archived) { Status = "Archived" };
            ConnectionLabel.Text = "DEMO · Simulated chats · Sending disabled"; ApplyFilter(); ChatList.SelectedIndex = 0;
            ActivityLabel.Text = "1 working · 1 new finish · 1 needs attention";
            Messages.ItemsSource = new[] { new ChatMessage("You", "Can I keep an eye on my Codex chats from here?"), new ChatMessage("Codex", "Yes. Your chats stay connected to Codex, with projects and live activity in one place."), new ChatMessage("You", "Keep the conversation easy to scan."), new ChatMessage("Codex · update", "I’m arranging your messages on the right and replies on the left.") };
            _models = [new("gpt-6-astra", "GPT-6-Astra", "medium", ["low", "medium", "high", "xhigh", "max"]), new("gpt-6.1-sol", "GPT-6.1-Sol", "low", ["low", "medium", "high"])];
            BindModelSettings(new("gpt-6-astra", "high", "openai"));
            _outbox.Add(_selected!.Id, "demo-owner", "After this is finished, update the README with the new controls.");
            _selected.QueueNote = "1 message queued"; _selected.Changed(); UpdateSend();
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
            var catalog = await Task.Run(() => ChatCatalog.Read(includeArchived: true));
            if (_disposed) return;
            var ids = catalog.Select(c => c.Id).ToHashSet();
            var activeIds = catalog.Where(c => !c.Archived).Select(c => c.Id).ToHashSet();
            _activity.Retain(activeIds);
            foreach (var id in _rows.Keys.Where(id => !ids.Contains(id)).ToArray())
            {
                // Keep a paused outbox entry visible so its text can still be recovered or removed.
                if (_outbox.Get(id) == null) _rows.Remove(id);
                _states.Remove(id);
            }
            foreach (var entry in catalog)
                if (_rows.TryGetValue(entry.Id, out var row)) { row.Entry = entry; row.Changed(); }
                else _rows[entry.Id] = new(entry);
            ApplyFilter();
            await EnsureConnected();
            // Subscribe only to existing owners. This never resumes dormant chats or starts MCPs.
            var watch = catalog.Where(c => !c.Archived).Take(50).Select(c => c.Id).Concat(_selected == null ? [] : new[] { _selected.Id }).Concat(ActiveChats.Select(r => r.Id)).Concat(_outbox.Messages.Where(m => ids.Contains(m.ThreadId)).Select(m => m.ThreadId)).Distinct().Where(activeIds.Contains).ToArray();
            foreach (var message in _outbox.Messages.Where(m => !activeIds.Contains(m.ThreadId))) _outbox.Hold(message.ThreadId, "Paused: chat is no longer in the local catalog.");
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
        if (_disposed || _connection?.Connected != true || _rows.GetValueOrDefault(id)?.Entry.Archived == true) return;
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
        if (_rows.GetValueOrDefault(id)?.Entry.Archived == true || !_states.TryGetValue(id, out var current) || current.Owner != message["sourceClientId"]?.ToString()) return;
        if (message["version"]?.GetValue<int>() != 11) { current.Stale(); ConnectionLabel.Text = "Desktop protocol changed · Use the official app"; return; }
        if (p["change"] is JsonObject change)
        {
            if (!current.Apply(change, _selected?.Id == id)) _lastCatalog = DateTime.MinValue;
            _activity.Observe(id, current.Status);
            _outbox.Observe(id, current.Status, current.Owner);
        }
    }
    void Paint()
    {
        if (_disposed || _demo) return;
        foreach (var row in _rows.Values)
        {
            string status = row.Entry.Archived ? "Archived" : _connection?.Connected != true ? "Offline" : _states.GetValueOrDefault(row.Id)?.Status ?? "Not loaded";
            _activity.Observe(row.Id, status);
            _outbox.Observe(row.Id, status, _states.GetValueOrDefault(row.Id)?.Owner);
            if (row.Status != status) { row.Status = status; row.Changed(); }
            var queued = _outbox.Get(row.Id);
            string note = queued == null ? "" : queued.Held ? "Queue paused" : "1 message queued";
            if (row.QueueNote != note) { row.QueueNote = note; row.Changed(); }
        }
        if (_selected != null && IsVisible && Window.GetWindow(this)?.IsActive == true && _states.GetValueOrDefault(_selected.Id) is { Fresh: true, FullHistory: true }) _activity.Seen(_selected.Id);
        foreach (var row in _rows.Values)
        {
            bool unseen = _activity.Unseen.Contains(row.Id);
            if (row.Unseen != unseen) { row.Unseen = unseen; row.Changed(); }
        }
        ActivityLabel.Text = ActivitySummary;
        Footer.Text = $"Desktop preview · Watching 50 recent + selected/active chats · {_rows.Count} indexed · Approvals stay in Codex";
        if (_selected != null)
        {
            ChatTitle.Text = _selected.Title;
            ChatSubtitle.Text = $"{_selected.Project}   ·   {_selected.StateLabel}";
            ChatFolder.Text = _selected.Folder; ChatFolder.ToolTip = _selected.Folder;
            ShowDetails(_selected.Entry.Archived ? null : _states.GetValueOrDefault(_selected.Id)?.Details());
            if (_selected.Entry.Archived) { Messages.ItemsSource = null; HistoryNote.Text = "Archived chat · Open in Codex to view its history or restore it. Searching does not unarchive chats."; }
            if (!_selected.Entry.Archived && _states.TryGetValue(_selected.Id, out var state) && state.FullHistory && state.Revision != _renderedRevision)
            {
                bool bottom = HistoryScroll.ScrollableHeight - HistoryScroll.VerticalOffset < 70;
                Messages.ItemsSource = state.Messages(); _renderedRevision = state.Revision;
                HistoryNote.Text = "Recent messages · Select and copy text · Open Codex for full history, tools and attachments";
                if (bottom) Dispatcher.BeginInvoke(HistoryScroll.ScrollToEnd);
            }
        }
        UpdateSend(); ActivityChanged?.Invoke();
    }
    void ShowDetails(ChatDetails? details)
    {
        Metadata.Visibility = _selected == null || _selected.Entry.Archived ? Visibility.Collapsed : Visibility.Visible;
        ModelLabel.Text = "Model · " + (details?.Model ?? "Not reported");
        EffortLabel.Text = "Thinking · " + (details?.Effort ?? "Not reported");
        SpeedLabel.Text = details?.Speed ?? "Turbo · unknown";
        Metadata.ToolTip = details?.SettingsSource ?? "Waiting for Codex metadata";
        bool working = _selected?.Status is "Working" or "Needs attention";
        LivePanel.Visibility = working ? Visibility.Visible : Visibility.Collapsed;
        LiveIcon.Kind = _selected?.Kind ?? "idle";
        LiveTitle.Text = details?.Activity ?? "Waiting for Codex";
        LiveSummary.Text = string.IsNullOrWhiteSpace(details?.Summary) ? "No shared thinking summary yet. Updates appear here when Codex publishes them." : details.Summary;
        ElapsedLabel.Text = "";
        if (working && details?.StartedAtMs is long started && started > 0 && started <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
        {
            var elapsed = TimeSpan.FromMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - started);
            ElapsedLabel.Text = elapsed.TotalHours >= 1 ? $"{(int)elapsed.TotalHours}h {elapsed.Minutes:00}m elapsed" : $"{(int)elapsed.TotalMinutes}m {elapsed.Seconds:00}s elapsed";
        }
    }
    void ApplyFilter()
    {
        var selectedId = _selected?.Id;
        var query = Search.Text.Trim();
        bool archives = IncludeArchived.IsChecked == true;
        foreach (var row in _rows.Values)
        {
            string excerpt = SearchMessageText.IsChecked == true ? _contentHits.GetValueOrDefault(row.Id, "") : "";
            if (row.MatchExcerpt != excerpt) { row.MatchExcerpt = excerpt; row.Changed(); }
        }
        var wanted = _rows.Values.Where(r => (!r.Entry.Archived || archives) &&
            (ChatSearch.Matches(r.Entry, query, archives) || (SearchMessageText.IsChecked == true && _contentHits.ContainsKey(r.Id))))
            .OrderByDescending(r => r.Entry.UpdatedAt).ThenBy(r => r.Id).ToArray();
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
        SearchResults.Text = $"{wanted.Length} results · {wanted.Count(r => r.Entry.Archived)} archived";
        NoResults.Visibility = wanted.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoResults.Text = SearchMessageText.IsChecked == true ? "No matches yet. Check search progress above; try fewer words or Include archived." : "No matching chats. Try Search message text, Include archived or fewer words.";
    }
    async void RestartContentSearch()
    {
        long generation = ++_searchGeneration;
        _contentCancellation?.Cancel(); _contentHits.Clear();
        if (ChatList == null || SearchMessageText == null) return;
        ApplyFilter();
        string query = Search.Text.Trim(); bool archives = IncludeArchived.IsChecked == true;
        ContentSearchPanel.Visibility = SearchMessageText.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        StopSearchButton.Visibility = Visibility.Collapsed;
        if (SearchMessageText.IsChecked != true || query.Length == 0 || _disposed)
        { ContentSearchStatus.Text = "Type words to search local messages."; return; }
        var cancellation = new CancellationTokenSource(); _contentCancellation = cancellation;
        StopSearchButton.Visibility = Visibility.Visible; ContentSearchStatus.Text = "Preparing local message search…";
        try
        {
            await Task.Delay(350, cancellation.Token);
            var entries = _rows.Values.Select(r => r.Entry).ToArray();
            // Serialize workers: rapidly typing cannot create overlapping disk scans.
            await _searchGate.WaitAsync(cancellation.Token);
            ChatContentResult result;
            try
            {
                var lastProgress = DateTime.MinValue;
                result = await Task.Run(() => ChatContentSearch.Search(entries, query, archives, cancellation.Token, p =>
                {
                    if (DateTime.UtcNow - lastProgress < TimeSpan.FromMilliseconds(150)) return;
                    lastProgress = DateTime.UtcNow;
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (!_disposed && generation == _searchGeneration && !cancellation.IsCancellationRequested)
                            ContentSearchStatus.Text = $"Searching local messages · {p.Checked}/{p.Total} chats";
                    });
                }, hit => Dispatcher.BeginInvoke(() =>
                {
                    if (_disposed || generation != _searchGeneration || cancellation.IsCancellationRequested) return;
                    _contentHits[hit.Id] = hit.Excerpt; ApplyFilter();
                })), cancellation.Token);
            }
            finally { _searchGate.Release(); }
            if (_disposed || generation != _searchGeneration || cancellation.IsCancellationRequested) return;
            foreach (var hit in result.Hits) _contentHits[hit.Id] = hit.Excerpt;
            var progress = result.Progress;
            ContentSearchStatus.Text = $"Message search done · {progress.Checked} chats checked" +
                (progress.Unavailable > 0 ? $" · {progress.Unavailable} histories unavailable" : "") +
                (progress.Incomplete > 0 ? $" · {progress.Incomplete} histories partly read" : "");
            ContentSearchStatus.ToolTip = "Local saved user/Codex messages only. Words must match metadata and/or one message. Oversized or malformed records are skipped and reported. Refresh chats repeats the search; no continuous history scan.";
            ApplyFilter();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        { if (generation == _searchGeneration && !_disposed) ContentSearchStatus.Text = "Search unavailable. Refresh chats to try again."; }
        finally
        {
            if (ReferenceEquals(_contentCancellation, cancellation)) _contentCancellation = null;
            cancellation.Dispose();
            if (!_disposed && generation == _searchGeneration) StopSearchButton.Visibility = Visibility.Collapsed;
        }
    }
    void StopSearch_Click(object sender, RoutedEventArgs e)
    {
        ++_searchGeneration; _contentCancellation?.Cancel();
        StopSearchButton.Visibility = Visibility.Collapsed;
        ContentSearchStatus.Text = "Stopped · Results so far shown. Refresh chats to search again.";
    }
    void ClearSelection()
    {
        SaveDraft(); if (_selected != null) _states.GetValueOrDefault(_selected.Id)?.Trim();
        _selected = null; ResetModelEditor(); Composer.Text = ""; Messages.ItemsSource = null; ChatTitle.Text = "Choose a conversation"; ChatSubtitle.Text = ""; ChatFolder.Text = ""; OpenButton.IsEnabled = false; ShowDetails(null); UpdateSend();
    }
    void SaveDraft() { if (_selected != null) _drafts[_selected.Id] = Composer.Text; }
    async void Selected_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_changing) return;
        SaveDraft(); if (_selected != null && !_demo) _states.GetValueOrDefault(_selected.Id)?.Trim();
        _selected = ChatList.SelectedItem as ChatRow; ResetModelEditor();
        _renderedRevision = -2; Messages.ItemsSource = null;
        Composer.Text = _selected == null ? "" : _drafts.GetValueOrDefault(_selected.Id, "");
        OpenButton.IsEnabled = _selected != null && !_demo;
        if (_selected == null) { ClearSelection(); return; }
        ChatTitle.Text = _selected.Title; ChatSubtitle.Text = _selected.Project; ChatFolder.Text = _selected.Folder; ChatFolder.ToolTip = _selected.Folder;
        ShowDetails(null);
        if (_demo) ShowDetails(new("gpt-6-astra", "high", "Turbo · on (Fast)", "DEMO · Example metadata", "Thinking", "Checking the chat states and making sure new finishes stand out. The status indicators will keep their labels when animations are disabled.", DateTimeOffset.Now.AddSeconds(-83).ToUnixTimeMilliseconds()));
        HistoryNote.Text = _demo ? "DEMO · Simulated conversation" : "Loading recent messages. If this chat is not loaded, open it in Codex once, then refresh.";
        UpdateSend();
        if (!_demo) { await WatchAsync(_selected.Id, true); Paint(); await ReloadModelSettingsAsync(); }
    }
    void UpdateSend()
    {
        var pending = _selected == null ? null : _outbox.Get(_selected.Id);
        bool canAct = !_demo && !_sending && !_modelBusy && !_applyingModel && !ModelDirty && !_modelUncertain.Contains(_selected?.Id ?? "") && _selected != null && !_selected.Entry.Archived && _connection?.Connected == true && !_uncertain.Contains(_selected.Id) && _states.GetValueOrDefault(_selected.Id)?.Fresh == true;
        bool busy = _selected?.Status is "Working" or "Needs attention";
        bool hasText = !string.IsNullOrWhiteSpace(Composer.Text);
        bool ready = canAct && _selected?.Status == "Ready" && pending == null;
        SendButton.IsEnabled = ready && hasText;
        SendButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        QueueButton.Visibility = SteerButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        QueueButton.IsEnabled = canAct && busy && hasText && pending == null;
        SteerButton.IsEnabled = canAct && _selected?.Status == "Working" && hasText;
        QueuePanel.Visibility = pending == null ? Visibility.Collapsed : Visibility.Visible;
        QueueStatus.Text = pending?.State ?? ""; QueuedText.Text = pending?.Text ?? "";
        RemoveQueuedButton.IsEnabled = !_demo && pending is { Dispatching: false };
        UpdateModelControls();
        SendHint.Text = _sending ? "Sending once…" : _demo ? "Demo · Sending disabled" : _selected == null ? "Select a chat to write a message." : _selected.Entry.Archived ? "Archived · Open in Codex to restore this chat before sending" : _uncertain.Contains(_selected.Id) ? "Delivery unconfirmed. Check Codex before sending again." : busy ? "Queue: after this work · Steer now: correct the current work" : pending != null ? "Queued message shown above · Keep Resource Desk open" : ModelDirty ? "Apply the selected model first, or Reload to keep saved settings." : _modelUncertain.Contains(_selected.Id) ? "Reload model settings before sending." : ready ? "Ctrl+Enter to send · Uses this chat’s saved model and settings" : "Open Codex to load the chat or answer a pending request.";
    }
    void Queue_Click(object sender, RoutedEventArgs e)
    {
        if (!QueueButton.IsEnabled || _selected == null || _states.GetValueOrDefault(_selected.Id) is not { Fresh: true } state) return;
        _outbox.Add(_selected.Id, state.Owner, Composer.Text);
        Composer.Clear(); _drafts.Remove(_selected.Id); Paint();
    }
    void RemoveQueued_Click(object sender, RoutedEventArgs e)
    {
        if (_demo || _selected == null || _outbox.Get(_selected.Id) is not { Dispatching: false } message) return;
        if (_outbox.Remove(_selected.Id) && string.IsNullOrWhiteSpace(Composer.Text)) Composer.Text = message.Text;
        Paint();
    }
    async Task DrainQueueAsync()
    {
        if (_sending || _modelBusy || _applyingModel || _disposed || _demo || _connection?.Connected != true) return;
        var queued = _outbox.Messages.FirstOrDefault(m => m.Ready && !m.Held && !m.Dispatching && !_modelUncertain.Contains(m.ThreadId));
        if (queued == null || !_outbox.Reserve(queued.ThreadId)) return;
        _sending = true; UpdateSend(); bool dispatched = false;
        try
        {
            var connection = _connection;
            var owner = await connection.FindOwnerAsync(queued.ThreadId);
            if (_disposed || _connection != connection || queued.Held || _outbox.Get(queued.ThreadId) != queued || _rows.GetValueOrDefault(queued.ThreadId)?.Entry.Archived != false || _states.GetValueOrDefault(queued.ThreadId) is not { Fresh: true, Status: "Ready" } state || owner != queued.Owner || state.Owner != owner)
                throw new IOException("Chat changed before queued send.");
            dispatched = true; state.Stale();
            await connection.SendAsync(queued.ThreadId, owner, queued.Text, queued.MessageId);
            _outbox.Accepted(queued.ThreadId);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException)
        {
            if (dispatched) _uncertain.Add(queued.ThreadId);
            _outbox.Hold(queued.ThreadId, dispatched ? "Delivery unconfirmed. Check Codex; this message will not retry." : "Paused: chat changed. Remove and queue again when ready.");
        }
        finally { _sending = false; Paint(); }
    }
    async void Steer_Click(object sender, RoutedEventArgs e)
    {
        if (!SteerButton.IsEnabled || _selected == null || _connection == null) return;
        var row = _selected; var text = Composer.Text; var connection = _connection;
        _sending = true; UpdateSend(); bool dispatched = false;
        try
        {
            var owner = await connection.FindOwnerAsync(row.Id);
            if (row.Entry.Archived || _states.GetValueOrDefault(row.Id) is not { Fresh: true, Status: "Working" } state || state.Owner != owner) throw new IOException("Chat is no longer working.");
            dispatched = true;
            await connection.SteerAsync(row.Id, owner, text, Guid.NewGuid().ToString());
            if (_selected?.Id == row.Id && Composer.Text == text) Composer.Clear();
            if (_drafts.GetValueOrDefault(row.Id) == text) _drafts.Remove(row.Id);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException)
        {
            if (dispatched) { _uncertain.Add(row.Id); _outbox.Hold(row.Id, "Paused: steering delivery is unconfirmed. Check Codex."); }
            MessageBox.Show(dispatched ? "Steering delivery could not be confirmed. It will not be sent again automatically. Check Codex; your draft is preserved." : "This chat is no longer working. Your draft is preserved. Refresh and choose Send when ready.", "Resource Desk", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally { _sending = false; Paint(); }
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
            if (row.Entry.Archived || _states.GetValueOrDefault(row.Id) is not { Fresh: true, Status: "Ready" } state || state.Owner != owner) throw new IOException("The chat state changed. Refresh before sending.");
            dispatched = true;
            state.Stale();
            await connection.SendAsync(row.Id, owner, text, Guid.NewGuid().ToString());
            if (_selected?.Id == row.Id && Composer.Text == text) Composer.Clear();
            if (_drafts.GetValueOrDefault(row.Id) == text) _drafts.Remove(row.Id);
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
        if (row.Entry.Archived) IncludeArchived.IsChecked = true;
        Search.Clear(); ChatList.SelectedItem = row;
        // Acknowledge only once the selected chat has a fresh, visible history (in Paint).
    }
    internal async Task CheckLiveViewAsync()
    {
        if (_rows.Count == 0 || _connection?.Connected != true) throw new InvalidOperationException("Chat catalog or desktop connection unavailable.");
        var row = _rows.Values.Where(r => !r.Entry.Archived).OrderByDescending(r => r.Entry.UpdatedAt).First();
        OpenChat(row.Id);
        var wait = Stopwatch.StartNew();
        while (_states.GetValueOrDefault(row.Id) is not { FullHistory: true, Fresh: true } || _modelBusy)
        { if (wait.Elapsed > TimeSpan.FromSeconds(12)) throw new TimeoutException("Selected chat snapshot missing."); await Task.Delay(100); }
        Paint();
        if (Messages.Items.Count == 0 || SendButton.IsEnabled) throw new InvalidOperationException("Messages or empty-composer guard failed.");
        Composer.Text = "Disposable UI fixture draft — never sent";
        if (_states.GetValueOrDefault(row.Id)?.Status == "Working" && (!QueueButton.IsEnabled || !SteerButton.IsEnabled || SendButton.IsEnabled)) throw new InvalidOperationException("Working chat send modes are inconsistent.");
        Search.Text = "no-matching-chat-fixture";
        if (_selected != null || SendButton.IsEnabled) throw new InvalidOperationException("Empty search retained send target.");
        Search.Clear(); OpenChat(row.Id);
        if (Composer.Text != "Disposable UI fixture draft — never sent") throw new InvalidOperationException("Draft lost on chat switch.");
        Composer.Clear(); _drafts.Clear();
        await Task.Delay(1000); Paint();
        if (QueueButton.IsEnabled || SteerButton.IsEnabled) throw new InvalidOperationException("Empty composer enabled active send modes.");
        var archivedRow = _rows.Values.FirstOrDefault(r => r.Entry.Archived);
        if (archivedRow != null)
        {
            OpenChat(archivedRow.Id); Paint();
            Composer.Text = "Archived guard fixture — never sent";
            if (SendButton.IsEnabled || QueueButton.IsEnabled || SteerButton.IsEnabled || !HistoryNote.Text.StartsWith("Archived")) throw new InvalidOperationException("Archived chat guard failed.");
            Composer.Clear(); IncludeArchived.IsChecked = false; OpenChat(row.Id);
            await Task.Delay(800); Paint();
        }
        Console.WriteLine($"PASS: archive search: {_rows.Values.Count(r => r.Entry.Archived)} archived records; archived send guards checked when present.");
        Console.WriteLine($"PASS: native chat view: {_rows.Count} rows, {_following.Count} subscriptions, message rendering, empty-send guard, queue/steer guards, search, draft restore. No prompts sent.");
    }
    internal async Task CheckDemoStatesAsync()
    {
        void Check(bool value, string label) { if (!value) { Console.WriteLine("FAILED native UI fixture: " + label); throw new InvalidOperationException("Chat UI: " + label); } }
        await Task.Delay(150); UpdateLayout();
        Check(_visible.Select(r => r.Kind).SequenceEqual(new[] { "working", "new", "attention", "idle", "unavailable" }), "distinct row states");
        Check(_visible[1].StateLabel.Contains("NEW") && _visible[1].StateColor != _visible[0].StateColor, "unseen finish cue");
        Check(LivePanel.IsVisible && ModelLabel.Text.Contains("gpt-6-astra") && SpeedLabel.Text.Contains("on (Fast)"), "live metadata");
        Check(LiveIcon.IsAnimating == SystemParameters.ClientAreaAnimation, "motion preference");
        LivePanel.Visibility = Visibility.Collapsed;
        Check(!LiveIcon.IsAnimating, "hidden clock released");
        LivePanel.Visibility = Visibility.Visible;
        Check(LiveIcon.IsAnimating == SystemParameters.ClientAreaAnimation, "visible clock resumed");
        Check(!SendButton.IsEnabled && !OpenButton.IsEnabled, "demo read-only");
        Check(QueuePanel.IsVisible && QueueButton.IsVisible && SteerButton.IsVisible && !QueueButton.IsEnabled && !SteerButton.IsEnabled && !RemoveQueuedButton.IsEnabled, "queue/steer layout and demo guards");
        Check(ModelPicker.Items.Count == 2 && !ApplyModelButton.IsEnabled, "model choices visible and demo cannot apply");
        _outbox.Remove(_selected!.Id); UpdateSend();
        ModelHeaderButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(100); UpdateLayout();
        Check(ModelEditor.Visibility == Visibility.Visible && ModelPicker.IsDropDownOpen, "model name opens dropdown directly");
        Check(ModelPicker.ItemContainerGenerator.ContainerFromIndex(1) is ComboBoxItem { IsVisible: true }, "model dropdown renders options");
        ModelPicker.IsDropDownOpen = false;
        ModelPicker.SelectedIndex = 1;
        Check(EffortPicker.Items.Count == 3 && ModelDirty && !ApplyModelButton.IsEnabled, "model effort choices and unapplied change");
        CloseModelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(100);
        Check(!ModelDirty, "closing model editor discards unapplied model choice");
        EffortHeaderButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(100);
        Check(ModelEditor.Visibility == Visibility.Visible && EffortPicker.IsDropDownOpen, "thinking chip opens thinking choices");
        CloseModelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(100);
        BindModelSettings(new("gpt-6-astra", "high", "openai"));
        _outbox.Add(_selected.Id, "demo-owner", "After this is finished, update the README with the new controls."); UpdateSend();
        var previous = _selected;
        var previousMessages = Messages.ItemsSource;
        Search.Text = "archivefixture"; Check(_visible.Count == 0, "archive excluded by default");
        IncludeArchived.IsChecked = true; Check(_visible.Count == 1 && _visible[0].Entry.Archived, "archive folder search");
        ChatList.SelectedIndex = 0; Check(!SendButton.IsEnabled && !QueueButton.IsEnabled && !SteerButton.IsEnabled, "archive read only");
        IncludeArchived.IsChecked = false; Check(_selected == null, "scope change clears archived selection");
        Search.Text = "resource companion"; Check(_visible.Count == 1, "multiword title search");
        string fixture = Path.Combine(Path.GetTempPath(), "ResourceDesk.UiSearch." + Guid.NewGuid().ToString("N") + ".jsonl");
        var archivedFixture = _rows.Values.Single(r => r.Entry.Archived);
        try
        {
            File.WriteAllText(fixture, "{\"type\":\"event_msg\",\"payload\":{\"type\":\"agent_message\",\"message\":\"The vendor codec needs its matching library.\"}}\n");
            previous!.Entry = previous.Entry with { RolloutPath = fixture };
            archivedFixture.Entry = archivedFixture.Entry with { RolloutPath = fixture };
            Search.Text = "vendor codec";
            Check(SearchMessageText.IsChecked != true && _visible.Count == 0 && _contentCancellation == null, "content search off by default");
            async Task Finished()
            {
                var timer = Stopwatch.StartNew();
                while (_contentCancellation != null) { if (timer.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("Demo message search timed out."); await Task.Delay(30); }
            }
            SearchMessageText.IsChecked = true; await Finished();
            Check(_visible.Count == 1 && _visible[0].MatchExcerpt.Contains("vendor codec"), "content-only hit with excerpt");
            IncludeArchived.IsChecked = true; await Finished();
            Check(_visible.Count == 2, "archive content search opt-in");
            Search.Text = "missing_query"; Search.Text = "vendor codec"; await Finished();
            Check(_visible.Count == 2, "newest query wins after cancellation");
            SearchMessageText.IsChecked = false;
            Check(_visible.Count == 0 && _contentHits.Count == 0, "switch off removes content results immediately");
            SearchMessageText.IsChecked = true; StopSearch_Click(this, new()); await Task.Delay(450);
            Check(_visible.Count == 0 && ContentSearchStatus.Text.StartsWith("Stopped"), "stop prevents stale result delivery");
            SearchMessageText.IsChecked = false; IncludeArchived.IsChecked = false;
        }
        finally
        {
            previous!.Entry = previous.Entry with { RolloutPath = "" };
            archivedFixture.Entry = archivedFixture.Entry with { RolloutPath = "" };
            if (File.Exists(fixture)) File.Delete(fixture);
        }
        Search.Clear(); ChatList.SelectedItem = previous; Messages.ItemsSource = previousMessages; BindModelSettings(new("gpt-6-astra", "high", "openai")); UpdateSend();
        Console.WriteLine("PASS: 6 native message search checks (opt-in, excerpts, archives, query cancellation, switch off and stop).");
        Console.WriteLine("PASS: 5 native search checks (archive scope, folder/title search, selection and send guards).");
        Console.WriteLine("PASS: 14 native chat state/model checks (state cues, metadata, reduced motion, hidden animation, queue/steer and read-only demo).");
    }
    void Open_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null || _demo) return;
        try { Process.Start(new ProcessStartInfo(DesktopChatConnection.ThreadUri(_selected.Id).AbsoluteUri) { UseShellExecute = true }); }
        catch (Win32Exception) { MessageBox.Show("Windows could not open Codex. Start the official app and select this chat.", "Resource Desk"); }
    }
    void Search_Changed(object sender, TextChangedEventArgs e) { if (ChatList != null && IncludeArchived != null && SearchMessageText != null) RestartContentSearch(); }
    void ArchiveScope_Changed(object sender, RoutedEventArgs e) { if (ChatList != null && SearchMessageText != null) RestartContentSearch(); }
    void ClearSearch_Click(object sender, RoutedEventArgs e) { Search.Clear(); Search.Focus(); }
    void Composer_Changed(object sender, TextChangedEventArgs e) { if (SendButton != null) UpdateSend(); }
    async void Refresh_Click(object sender, RoutedEventArgs e) { await RefreshAsync(); RestartContentSearch(); if (_selected != null) { await WatchAsync(_selected.Id, true); await ReloadModelSettingsAsync(); } }
    void Composer_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) { e.Handled = true; Steer_Click(sender, e); }
        else if (Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; if (_selected?.Status is "Working" or "Needs attention") Queue_Click(sender, e); else Send_Click(sender, e); }
    }
    public void Dispose() { _disposed = true; ++_searchGeneration; _contentCancellation?.Cancel(); _timer.Stop(); _connection?.Dispose(); _states.Clear(); _drafts.Clear(); }
}
