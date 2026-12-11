using System.Text.Json;
using System.Text.RegularExpressions;

namespace ResourceDesk.Core;

public sealed record ClaudeSession(string Id, string CliSessionId, string Title, string Cwd, long CreatedAt, long LastActivityAt,
    bool Archived, bool TurnOpen, bool AwaitingPerson, string ParentId, string Model, string Recap, string TranscriptPath);

/// <summary>Read-only view of the Claude desktop app's local Code sessions. Never writes app state.</summary>
public static class ClaudeSessionCatalog
{
    public const long MaxMetadataBytes = 16 * 1024 * 1024;
    static readonly Regex IdPattern = new(@"\Alocal_[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\z", RegexOptions.CultureInvariant);
    static readonly Regex ResumePattern = new(@"--(?:resume|session-id)[= ]""?([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})", RegexOptions.CultureInvariant);

    public static string SessionRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude", "claude-code-sessions");
    public static string ProjectsRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");

    public static bool ValidId(string id) => IdPattern.IsMatch(id);
    public static Uri SessionUri(string id)
    {
        if (!ValidId(id)) throw new ArgumentException("Invalid Claude session id.");
        return new Uri("claude://claude.ai/epitaxy/" + id);
    }
    /// <summary>The CLI session id of a Claude Code process (--resume for reopened, --session-id for new sessions).</summary>
    public static string? ResumeId(string commandLine)
    {
        var match = ResumePattern.Match(commandLine);
        return match.Success ? match.Groups[1].Value.ToLowerInvariant() : null;
    }

    public static IReadOnlyList<ClaudeSession> Read(string? sessionRoot = null, string? projectsRoot = null)
    {
        sessionRoot ??= SessionRoot; projectsRoot ??= ProjectsRoot;
        if (!Directory.Exists(sessionRoot)) return [];
        var transcripts = TranscriptIndex(projectsRoot);
        var sessions = new Dictionary<string, ClaudeSession>();
        foreach (var file in Directory.EnumerateFiles(sessionRoot, "local_*.json", SearchOption.AllDirectories))
        {
            try
            {
                var info = new FileInfo(file);
                if (info.Length > MaxMetadataBytes) continue;
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var document = JsonDocument.Parse(stream);
                var session = Parse(document.RootElement, transcripts);
                if (session == null) continue;
                if (!sessions.TryGetValue(session.Id, out var existing) || existing.LastActivityAt < session.LastActivityAt) sessions[session.Id] = session;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { /* Written atomically by the app; skip one unreadable record. */ }
        }
        return sessions.Values.OrderByDescending(s => s.LastActivityAt).ThenBy(s => s.Id).ToArray();
    }

    public static ClaudeSession? Parse(JsonElement root, IReadOnlyDictionary<string, string>? transcripts = null)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;
        string id = S(root, "sessionId");
        if (!ValidId(id)) return null;
        string cli = S(root, "cliSessionId").ToLowerInvariant();
        string recap = root.TryGetProperty("turnWrapUp", out var wrap) ? S(wrap, "description") : "";
        if (recap.Length == 0) recap = S(root, "lastTurnReport");
        if (recap.Length > 1200) recap = recap[..1200] + "…";
        string parent = root.TryGetProperty("spawnedFrom", out var from) ? S(from, "sessionId") : "";
        bool awaiting = root.TryGetProperty("interruptedAwaitingPerson", out var waiting) && waiting.ValueKind is not (JsonValueKind.Null or JsonValueKind.False or JsonValueKind.Undefined);
        bool turnOpen = root.TryGetProperty("turnOpenAt", out var open) && open.ValueKind == JsonValueKind.Number;
        string transcript = transcripts != null && cli.Length > 0 && transcripts.TryGetValue(cli, out var path) ? path : "";
        string title = S(root, "title");
        return new(id, cli, title.Length > 0 ? title : "Untitled session", S(root, "cwd"), N(root, "createdAt"), N(root, "lastActivityAt"),
            B(root, "isArchived"), turnOpen, awaiting, ValidId(parent) ? parent : "", S(root, "model"), recap, transcript);
    }

    /// <summary>cliSessionId → transcript path, from ~/.claude/projects/&lt;folder&gt;/&lt;id&gt;.jsonl (top level only).</summary>
    public static IReadOnlyDictionary<string, string> TranscriptIndex(string projectsRoot)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(projectsRoot)) return map;
        try
        {
            foreach (var folder in Directory.EnumerateDirectories(projectsRoot))
                foreach (var file in Directory.EnumerateFiles(folder, "*.jsonl", SearchOption.TopDirectoryOnly))
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    if (Guid.TryParse(name, out _) && (!map.TryGetValue(name, out var known) || File.GetLastWriteTimeUtc(file) > File.GetLastWriteTimeUtc(known))) map[name] = file;
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return map;
    }

    static string S(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    static long N(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? (long)d : 0;
    static bool B(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.True;
}

public enum SessionSource { Claude, Codex }
public sealed record SessionEntry(SessionSource Source, string Id, string Title, string Project, string Cwd, long CreatedAt, long UpdatedAt,
    bool Archived, string Summary, string TranscriptPath, string ParentId);

/// <summary>One list of Claude and Codex conversations for finding "where did I discuss this".</summary>
public static class SessionIndex
{
    public static IReadOnlyList<SessionEntry> Combine(IEnumerable<ClaudeSession> claude, IEnumerable<ChatEntry> codex) =>
        claude.Select(c => new SessionEntry(SessionSource.Claude, c.Id, c.Title, "Claude", c.Cwd, c.CreatedAt, c.LastActivityAt, c.Archived, c.Recap, c.TranscriptPath, c.ParentId))
        .Concat(codex.Select(c => new SessionEntry(SessionSource.Codex, c.Id, c.Title, c.Project, c.Cwd, 0, c.UpdatedAt, c.Archived, c.Preview, c.RolloutPath, "")))
        .OrderByDescending(e => e.UpdatedAt).ThenBy(e => e.Id).ToArray();

    /// <summary>All whitespace-separated terms must occur in title, project, folder or summary.</summary>
    public static bool Matches(SessionEntry entry, string query)
    {
        static string Normalize(string value) => value.Replace('\\', '/').ToUpperInvariant();
        string text = Normalize(entry.Title + "\n" + entry.Project + "\n" + entry.Cwd + "\n" + entry.Summary);
        return Normalize(query).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).All(text.Contains);
    }

    /// <summary>Adapter for the shared streaming message search (title/project/folder are rechecked there).</summary>
    public static ChatEntry AsChatEntry(SessionEntry entry) => new(entry.Id, entry.Title, entry.Project, entry.Cwd, entry.UpdatedAt, entry.Summary, entry.Archived, entry.TranscriptPath);
}
