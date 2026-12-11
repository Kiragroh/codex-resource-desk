using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ResourceDesk.Core;

namespace ResourceDesk.App;

/// <summary>Shows the release plan, lets the user untick groups, then stops only what is still identical.</summary>
public sealed class RamReleaseDialog : Window
{
    static readonly (ReleaseKind Kind, string Title, string Note)[] Groups =
    [
        (ReleaseKind.IdleClaudeSession, "Idle Claude sessions", "Each stays in the Claude app and restarts when you select it. Working sessions and sessions waiting for you are never touched."),
        (ReleaseKind.OrphanedHelper, "Orphaned helpers", "MCP servers whose Claude or Codex owner has already exited."),
        (ReleaseKind.CodexLeftover, "Codex leftovers", "Codex runtimes (node_repl and tools) that no longer belong to the Codex app."),
        (ReleaseKind.IdleExplorer, "Explorer background processes", "Extra Explorer processes without an open window. The taskbar and open folders stay."),
    ];
    static readonly (string Label, TimeSpan Span)[] IdleChoices = [("1 h", TimeSpan.FromHours(1)), ("6 h", TimeSpan.FromHours(6)), ("24 h", TimeSpan.FromHours(24)), ("2 d", TimeSpan.FromDays(2))];

    private readonly StackPanel _groups = new();
    private readonly TextBlock _status = new() { Foreground = Display.Brush("#A7B8C9"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private readonly Button _apply = new() { Content = "Free memory", IsEnabled = false, IsDefault = true };
    private readonly Button _cancel = new() { Content = "Cancel", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
    private readonly List<Button> _idleButtons = [];
    private int _idleIndex = 1;
    private readonly Dictionary<ReleaseKind, CheckBox> _checks = [];
    private ReleasePlan? _plan;
    private bool _done;
    public long FreedBytes { get; private set; }
    public Task Planned { get; private set; } = Task.CompletedTask;

    public RamReleaseDialog()
    {
        Title = "Free memory"; Width = 640; Height = 720; MinHeight = 420; ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; Background = Display.Brush("#151C24"); Foreground = Brushes.White;
        _apply.Style = (Style)FindResource("PrimaryButton");
        var root = new DockPanel { Margin = new Thickness(0) };
        var frame = new Border { Background = Display.Brush("#151C24"), Padding = new Thickness(26), Child = root };
        var head = new StackPanel(); DockPanel.SetDock(head, Dock.Top);
        head.Children.Add(new TextBlock { Text = "Free memory", FontSize = 24, FontWeight = FontWeights.SemiBold });
        head.Children.Add(new TextBlock { Text = "Stops processes that can safely go. Nothing is deleted or archived; conversations stay where they are.", FontSize = 13, Foreground = Display.Brush("#A7B8C9"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 10) });
        var idleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        idleRow.Children.Add(new TextBlock { Text = "Claude sessions idle for at least", VerticalAlignment = VerticalAlignment.Center, Foreground = Display.Brush("#D6E0EA") });
        // App-styled segment buttons: the stock ComboBox inherits the global light TextBlock style and becomes unreadable.
        for (int i = 0; i < IdleChoices.Length; i++)
        {
            int index = i;
            var button = new Button { Content = IdleChoices[i].Label, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(i == 0 ? 10 : 5, 0, 0, 0) };
            button.Click += async (_, _) => { if (_done || index == _idleIndex) return; _idleIndex = index; UpdateIdleButtons(); await PlanAsync(); };
            _idleButtons.Add(button); idleRow.Children.Add(button);
        }
        UpdateIdleButtons();
        head.Children.Add(idleRow); root.Children.Add(head);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        _cancel.Click += (_, _) => Close(); _apply.Click += async (_, _) => { if (_done) Close(); else await ExecuteAsync(); };
        buttons.Children.Add(_cancel); buttons.Children.Add(_apply); root.Children.Add(buttons);
        var status = new Border { Child = _status }; DockPanel.SetDock(status, Dock.Bottom); root.Children.Add(status);
        root.Children.Add(new ScrollViewer { Content = _groups, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = frame;
        Loaded += async (_, _) => { Planned = PlanAsync(); await Planned; };
    }

    private TimeSpan IdleAfter => IdleChoices[_idleIndex].Span;
    private void UpdateIdleButtons() { for (int i = 0; i < _idleButtons.Count; i++) _idleButtons[i].Background = Display.Brush(i == _idleIndex ? "#315779" : "#202C39"); }

    private static ReleasePlan BuildPlan(TimeSpan idle) =>
        RamRelease.Plan(new WindowsSampler().Capture(), ClaudeSessionCatalog.Read(),
            new ReleaseOptions(DateTime.UtcNow, idle, DesktopWindows.VisibleWindowOwners(), DesktopWindows.ShellPid(), Environment.ProcessId));

    private async Task PlanAsync()
    {
        _apply.IsEnabled = false; _status.Text = "Reading the current process snapshot from GPUqueue…";
        try
        {
            var idle = IdleAfter;
            _plan = await Task.Run(() => BuildPlan(idle));
            Render();
        }
        catch (CentralMonitorUnavailableException)
        { _groups.Children.Clear(); _status.Text = "GPUqueue's central monitor is paused or unavailable. Resource Desk needs its fresh snapshot to decide safely. Nothing was stopped."; }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        { _groups.Children.Clear(); _status.Text = "Session data could not be read (" + ex.GetType().Name + "). Nothing was stopped."; }
    }

    private void Render()
    {
        _groups.Children.Clear();
        if (_plan == null) return;
        foreach (var (kind, title, note) in Groups)
        {
            var items = _plan.Items.Where(i => i.Kind == kind).OrderByDescending(i => i.CommitBytes).ToArray();
            var box = new CheckBox { IsChecked = items.Length > 0 && (!_checks.TryGetValue(kind, out var old) || old.IsChecked == true), IsEnabled = items.Length > 0, Margin = new Thickness(0, 14, 0, 2) };
            box.Content = new TextBlock { Text = $"{title} · {items.Length}" + (items.Length > 0 ? $" · {Display.Size(items.Sum(i => i.CommitBytes))} committed · {Display.Size(items.Sum(i => i.RamBytes))} in RAM" : " · nothing to do"), FontSize = 14, FontWeight = FontWeights.SemiBold };
            box.Checked += (_, _) => UpdateTotal(); box.Unchecked += (_, _) => UpdateTotal();
            _checks[kind] = box; _groups.Children.Add(box);
            _groups.Children.Add(new TextBlock { Text = note, FontSize = 11, Foreground = Display.Brush("#879BAF"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(22, 0, 0, 4) });
            if (items.Length == 0) continue;
            var list = new StackPanel { Margin = new Thickness(22, 2, 0, 0) };
            foreach (var item in items)
                list.Children.Add(new TextBlock { Text = $"{Display.Size(item.CommitBytes),9}   {item.Label}  ·  {item.Detail}  ·  {item.Processes.Count} proc.", FontSize = 11, Foreground = Display.Brush("#C6D3E0"), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = item.Label + "\n" + item.Detail + "\nPIDs " + string.Join(", ", item.Processes.Select(p => p.Id)), Margin = new Thickness(0, 2, 0, 0) });
            _groups.Children.Add(new Expander { Header = new TextBlock { Text = "Show details", FontSize = 11, Foreground = Display.Brush("#80CCEE") }, Content = list, Margin = new Thickness(18, 0, 0, 0), Foreground = Brushes.White });
        }
        if (_plan.Kept.Count > 0)
        {
            var kept = new StackPanel { Margin = new Thickness(22, 2, 0, 0) };
            foreach (var reason in _plan.Kept) kept.Children.Add(new TextBlock { Text = reason, FontSize = 11, Foreground = Display.Brush("#97A7B9"), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = reason });
            _groups.Children.Add(new Expander { Header = new TextBlock { Text = $"Left running on purpose · {_plan.Kept.Count}", FontSize = 12, Foreground = Display.Brush("#A7B8C9") }, Content = kept, Margin = new Thickness(0, 18, 0, 0), Foreground = Brushes.White });
        }
        UpdateTotal();
    }

    private IReadOnlyList<ReleaseItem> Selected() => _plan?.Items.Where(i => _checks.TryGetValue(i.Kind, out var c) && c.IsChecked == true).ToArray() ?? [];

    private void UpdateTotal()
    {
        var selected = Selected();
        _apply.IsEnabled = selected.Count > 0;
        _apply.Content = selected.Count > 0 ? $"Free ≈{Display.Size(selected.Sum(i => i.RamBytes))} RAM · {Display.Size(selected.Sum(i => i.CommitBytes))} commit" : "Nothing selected";
        _status.Text = $"Available RAM now: {Display.Size(MemoryStatus.AvailableBytes())}. Selected: {selected.Sum(i => i.Processes.Count)} processes. Each is checked again (same PID, start time and program) right before it is stopped.";
    }

    private async Task ExecuteAsync()
    {
        var selected = Selected();
        if (selected.Count == 0) return;
        _apply.IsEnabled = false; _cancel.IsEnabled = false; foreach (var b in _idleButtons) b.IsEnabled = false;
        foreach (var c in _checks.Values) c.IsEnabled = false;
        _status.Text = "Re-checking and stopping…";
        long before = MemoryStatus.AvailableBytes();
        var idle = IdleAfter;
        try
        {
            var result = await Task.Run(() => RamRelease.Execute(selected, BuildPlan(idle)));
            await Task.Delay(1500);
            long after = MemoryStatus.AvailableBytes();
            FreedBytes = result.FreedCommitBytes;
            _status.Text = $"Stopped {result.Stopped} processes ({result.AlreadyExited} had already exited). About {Display.Size(result.FreedCommitBytes)} committed memory released. Available RAM {Display.Size(before)} → {Display.Size(after)}." +
                (result.Failures.Count > 0 ? $"\n{result.Failures.Count} left running: " + string.Join("  ", result.Failures.Take(4)) : "");
        }
        catch (CentralMonitorUnavailableException) { _status.Text = "GPUqueue's monitor became unavailable before the re-check. Nothing was stopped."; }
        _done = true; _apply.Content = "Close"; _apply.IsEnabled = true; _cancel.IsEnabled = true;
    }
}
