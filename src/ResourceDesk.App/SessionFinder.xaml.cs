using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ResourceDesk.Core;

namespace ResourceDesk.App;

public sealed class SessionRow : Notify
{
    public SessionEntry Entry { get; }
    public SessionRow(SessionEntry entry) => Entry = entry;
    public string Title => Entry.Title;
    public string SourceLabel => Entry.Source == SessionSource.Claude ? "CLAUDE" : "CODEX";
    public Brush SourceBrush => Display.Brush(Entry.Source == SessionSource.Claude ? "#B4593A" : "#0B6E9E");
    public string Folder => Entry.Cwd;
    public string FolderLabel
    {
        get
        {
            var parts = Entry.Cwd.Replace('\\', '/').TrimEnd('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length <= 2 ? Entry.Cwd : "…/" + string.Join("/", parts[^2..]);
        }
    }
    public string When => SessionFinder.Relative(Entry.UpdatedAt);
    public string Badge => (Entry.Archived ? "Archived · " : "") + (Entry.Source == SessionSource.Codex ? Entry.Project : Entry.ParentId.Length > 0 ? "Side session" : "Session");
    private string _excerpt = "";
    public string Excerpt { get => _excerpt; set { _excerpt = value; Changed(nameof(Excerpt)); Changed(nameof(ExcerptVisibility)); } }
    public Visibility ExcerptVisibility => _excerpt.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>Read-only finder over Claude and Codex conversations. Opens the official apps; never edits their state.</summary>
public partial class SessionFinder : UserControl
{
    private IReadOnlyList<SessionEntry> _entries = [];
    private Dictionary<string, SessionEntry> _byId = [];
    private readonly Dictionary<string, SessionRow> _rows = [];
    private readonly Dictionary<string, string> _excerpts = [];
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private CancellationTokenSource? _scan;
    private string _source = "All";
    private bool _loaded, _loading;
    private int _generation;
    public event Action? FreeRamRequested;
    public event Action<string>? ShowCodexChat;

    public SessionFinder()
    {
        InitializeComponent();
        _debounce.Tick += (_, _) => { _debounce.Stop(); StartContentSearch(); };
        UpdateSourceButtons();
    }

    public async Task EnsureLoadedAsync() { if (!_loaded) await ReloadAsync(); }

    /// <summary>Native UI check: search, select the first hit, require a populated read-only detail pane.</summary>
    public async Task CheckAsync(string query, bool messageText)
    {
        await EnsureLoadedAsync();
        SearchText.IsChecked = messageText; Search.Text = query;
        if (messageText) { _debounce.Stop(); StartContentSearch(); for (int i = 0; i < 600 && ContentStatus.Text.StartsWith("Searching"); i++) await Task.Delay(100); }
        var rows = (SessionRow[])List.ItemsSource;
        if (rows.Length == 0) throw new InvalidOperationException("Session check: no result for the query.");
        List.SelectedIndex = 0; await Task.Delay(50);
        if (DetailTitle.Text != rows[0].Title || !OpenButton.IsEnabled || DetailFolder.Text != rows[0].Folder) throw new InvalidOperationException("Session check: detail pane mismatch.");
        Console.WriteLine($"PASS: session finder · {rows.Length} results · first {rows[0].SourceLabel} · status: {(messageText ? ContentStatus.Text : ResultCount.Text)}");
    }

    public async Task ReloadAsync()
    {
        if (_loading) return; _loading = true;
        Subtitle.Text = "Reading local Claude and Codex sessions…";
        try
        {
            var (claude, codex, warning) = await Task.Run(() =>
            {
                string note = "";
                IReadOnlyList<ClaudeSession> c = []; IReadOnlyList<ChatEntry> x = [];
                try { c = ClaudeSessionCatalog.Read(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { note += " Claude sessions unavailable."; }
                try { x = ChatCatalog.Read(includeArchived: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException) { note += " Codex chats unavailable."; }
                return (c, x, note);
            });
            _entries = SessionIndex.Combine(claude, codex);
            _byId = _entries.GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.First());
            _excerpts.Clear(); _loaded = true;
            Subtitle.Text = $"{claude.Count(c => !c.Archived)} Claude sessions · {codex.Count(c => !c.Archived)} Codex chats · most recent first." + warning;
            ApplyFilter();
            if (SearchText.IsChecked == true) StartContentSearch();
        }
        finally { _loading = false; }
    }

    private bool Visible(SessionEntry e) =>
        (IncludeArchived.IsChecked == true || !e.Archived) &&
        (_source == "All" || (_source == "Claude") == (e.Source == SessionSource.Claude));

    private void ApplyFilter()
    {
        string query = Search.Text.Trim();
        var selected = (List.SelectedItem as SessionRow)?.Entry.Id;
        var matches = _entries.Where(e => Visible(e) && (SessionIndex.Matches(e, query) || _excerpts.ContainsKey(e.Id))).Take(1500).ToArray();
        var rows = matches.Select(e =>
        {
            if (!_rows.TryGetValue(e.Id, out var row) || row.Entry != e) _rows[e.Id] = row = new SessionRow(e);
            row.Excerpt = query.Length > 0 && _excerpts.TryGetValue(e.Id, out var excerpt) ? excerpt : "";
            return row;
        }).ToArray();
        List.ItemsSource = rows;
        if (selected != null) List.SelectedItem = rows.FirstOrDefault(r => r.Entry.Id == selected);
        int claude = matches.Count(m => m.Source == SessionSource.Claude);
        ResultCount.Text = query.Length == 0 ? $"{matches.Length} conversations" : $"{matches.Length} matches · {claude} Claude · {matches.Length - claude} Codex";
        Empty.Text = _loaded ? (query.Length > 0 ? "No match. Try fewer words, Include archived, or Search message text." : "No conversations in this view.") : "";
        Empty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (List.SelectedItem == null) ShowDetail(null);
    }

    private void StartContentSearch()
    {
        _scan?.Cancel(); _scan = null;
        string query = Search.Text.Trim();
        if (SearchText.IsChecked != true || query.Length == 0 || !_loaded) { ContentPanel.Visibility = Visibility.Collapsed; return; }
        var scope = _entries.Where(Visible).Where(e => e.TranscriptPath.Length > 0).Select(SessionIndex.AsChatEntry).ToArray();
        var cancel = new CancellationTokenSource(); _scan = cancel;
        int generation = ++_generation;
        ContentPanel.Visibility = Visibility.Visible; ContentStatus.Text = $"Searching message text in {scope.Length} histories…";
        bool archived = IncludeArchived.IsChecked == true;
        _ = Task.Run(() =>
        {
            try
            {
                var result = ChatContentSearch.Search(scope, query, archived, cancel.Token,
                    progress => Dispatcher.BeginInvoke(() => { if (generation == _generation) ContentStatus.Text = $"Searching message text… {progress.Checked}/{progress.Total}"; }),
                    hit => Dispatcher.BeginInvoke(() => { if (generation == _generation) { _excerpts[hit.Id] = hit.Excerpt; ApplyFilter(); } }));
                Dispatcher.BeginInvoke(() =>
                {
                    if (generation != _generation) return;
                    var p = result.Progress;
                    ContentStatus.Text = $"Message text searched in {p.Checked} histories · {result.Hits.Count} with matching messages" +
                        (p.Unavailable > 0 ? $" · {p.Unavailable} unreadable" : "") + (p.Incomplete > 0 ? $" · {p.Incomplete} with skipped oversized records" : "");
                });
            }
            catch (OperationCanceledException) { Dispatcher.BeginInvoke(() => { if (generation == _generation) ContentStatus.Text = "Message search stopped. Results so far are kept."; }); }
        });
    }

    private void ShowDetail(SessionRow? row)
    {
        bool any = row != null;
        OpenButton.IsEnabled = FolderButton.IsEnabled = CopyButton.IsEnabled = any;
        ChatsButton.Visibility = row?.Entry.Source == SessionSource.Codex ? Visibility.Visible : Visibility.Collapsed;
        if (row == null)
        {
            DetailSource.Text = "SESSION"; DetailTitle.Text = "Choose a conversation"; DetailMeta.Text = DetailFolder.Text = DetailParent.Text = DetailSummary.Text = DetailExcerpt.Text = "";
            return;
        }
        var e = row.Entry;
        bool claude = e.Source == SessionSource.Claude;
        DetailSource.Text = (claude ? "CLAUDE SESSION" : "CODEX CHAT · " + e.Project.ToUpperInvariant()) + (e.Archived ? " · ARCHIVED" : "");
        DetailSource.Foreground = Display.Brush(claude ? "#D9825B" : "#80CCEE");
        DetailTitle.Text = e.Title;
        DetailMeta.Text = "Last activity " + Absolute(e.UpdatedAt) + (e.CreatedAt > 0 ? " · started " + Absolute(e.CreatedAt) : "");
        DetailFolder.Text = e.Cwd;
        DetailParent.Text = e.ParentId.Length > 0 ? "Started from: " + (_byId.TryGetValue(e.ParentId, out var parent) ? parent.Title : e.ParentId) : "";
        SummaryCaption.Text = claude ? "LAST RECAP" : "FIRST MESSAGE";
        DetailSummary.Text = e.Summary.Length > 0 ? e.Summary : "No summary recorded.";
        DetailExcerpt.Text = row.Excerpt.Length > 0 ? "Matching message: " + row.Excerpt : "";
        OpenButton.Content = claude ? "Open in Claude ↗" : "Open in Codex ↗";
    }

    private SessionEntry? Current => (List.SelectedItem as SessionRow)?.Entry;
    private Uri? LinkFor(SessionEntry e) => e.Source == SessionSource.Claude ? ClaudeSessionCatalog.SessionUri(e.Id) : DesktopChatConnection.ThreadUri(e.Id);

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } entry) return;
        try { Process.Start(new ProcessStartInfo(LinkFor(entry)!.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is ArgumentException or System.ComponentModel.Win32Exception) { MessageBox.Show(Window.GetWindow(this), "The app could not be opened for this session.", "Resource Desk"); }
    }
    private void Folder_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } entry || entry.Cwd.Length == 0) return;
        if (!Directory.Exists(entry.Cwd)) { MessageBox.Show(Window.GetWindow(this), "This folder is not reachable right now:\n" + entry.Cwd, "Resource Desk"); return; }
        Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { entry.Cwd }, UseShellExecute = false });
    }
    private void Copy_Click(object sender, RoutedEventArgs e) { if (Current is { } entry) Clipboard.SetText(LinkFor(entry)!.AbsoluteUri); }
    private void Chats_Click(object sender, RoutedEventArgs e) { if (Current is { Source: SessionSource.Codex } entry) ShowCodexChat?.Invoke(entry.Id); }
    private void FreeRam_Click(object sender, RoutedEventArgs e) => FreeRamRequested?.Invoke();
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await ReloadAsync();
    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowDetail(List.SelectedItem as SessionRow);
    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        _scan?.Cancel(); _generation++; _excerpts.Clear(); ApplyFilter();
        _debounce.Stop(); if (SearchText.IsChecked == true) _debounce.Start(); else ContentPanel.Visibility = Visibility.Collapsed;
    }
    private void Scope_Changed(object sender, RoutedEventArgs e) { if (IsInitialized) Search_Changed(sender, null!); }
    private void ClearSearch_Click(object sender, RoutedEventArgs e) => Search.Text = "";
    private void StopSearch_Click(object sender, RoutedEventArgs e) => _scan?.Cancel();
    private void Source_Click(object sender, RoutedEventArgs e) { _source = (string)((Button)sender).Tag; UpdateSourceButtons(); Search_Changed(sender, null!); }
    private void UpdateSourceButtons()
    {
        foreach (var b in new[] { AllSource, ClaudeSource, CodexSource }) b.Background = Display.Brush((string)b.Tag == _source ? "#315779" : "#202C39");
    }

    public static string Relative(long ms)
    {
        if (ms <= 0) return "";
        var span = DateTime.UtcNow - DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
        return span.TotalMinutes < 1 ? "now" : span.TotalHours < 1 ? $"{span.TotalMinutes:0} min ago" : span.TotalDays < 1 ? $"{span.TotalHours:0} h ago" : span.TotalDays < 14 ? $"{span.TotalDays:0} d ago" : DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime.ToString("dd.MM.yyyy");
    }
    static string Absolute(long ms) => ms <= 0 ? "unknown" : DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime.ToString("dd.MM.yyyy HH:mm");
}
