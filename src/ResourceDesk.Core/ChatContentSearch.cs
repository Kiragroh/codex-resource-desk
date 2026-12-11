using System.Text;
using System.Text.Json;

namespace ResourceDesk.Core;

public sealed record ChatContentHit(string Id, string Excerpt);
public sealed record ChatContentProgress(int Checked, int Total, int Unavailable, int Incomplete);
public sealed record ChatContentResult(IReadOnlyList<ChatContentHit> Hits, ChatContentProgress Progress);

/// <summary>On-demand, read-only search. Keeps one bounded JSONL record and one excerpt per hit.</summary>
public static class ChatContentSearch
{
    public const int MaxRecordCharacters = 2 * 1024 * 1024;

    public static ChatContentResult Search(IEnumerable<ChatEntry> entries, string query, bool includeArchived,
        CancellationToken cancellation = default, Action<ChatContentProgress>? progress = null, Action<ChatContentHit>? matched = null)
    {
        var rows = entries.Where(e => !e.Archived || includeArchived).ToArray();
        var hits = new List<ChatContentHit>();
        int count = 0, unavailable = 0, incomplete = 0;
        var tokens = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return new(hits, new(0, 0, 0, 0));
        foreach (var row in rows)
        {
            cancellation.ThrowIfCancellationRequested();
            bool partial = false;
            // Metadata hits already appear immediately; do not open their history files.
            if (!ChatSearch.Matches(row, query, includeArchived))
            {
                string metadata = row.Title + "\n" + row.Project + "\n" + row.Cwd;
                var missing = tokens.Where(t => !Contains(metadata, t)).ToArray();
                var plain = missing.Where(t => t.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')).ToArray();
                try
                {
                    using var reader = new StreamReader(OpenHistory(row.RolloutPath));
                    foreach (string? line in Records(reader, cancellation))
                    {
                        if (line == null) { partial = true; continue; }
                        // Cheap prefilter: a plain ASCII term absent from the raw record cannot occur in its text.
                        if (!plain.All(t => line.Contains(t, StringComparison.OrdinalIgnoreCase))) continue;
                        try
                        {
                            using var doc = JsonDocument.Parse(line);
                            var message = VisibleMessage(doc.RootElement);
                            if (message is { Role: "You" } m && IsInjectedContext(m.Text)) continue;
                            if (message == null || !missing.All(t => Contains(message.Value.Text, t))) continue;
                            var hit = new ChatContentHit(row.Id, message.Value.Role + " · " + Excerpt(message.Value.Text, missing));
                            hits.Add(hit); matched?.Invoke(hit);
                            break;
                        }
                        catch (JsonException) { partial = true; } // In-flight or malformed record; later records can still match.
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or ZstdSharp.ZstdException)
                { unavailable++; }
            }
            if (partial) incomplete++;
            count++; progress?.Invoke(new(count, rows.Length, unavailable, incomplete));
        }
        return new(hits, new(count, rows.Length, unavailable, incomplete));
    }

    /// <summary>Opens a history read-only; Codex compresses older rollouts to &lt;name&gt;.jsonl.zst.</summary>
    public static Stream OpenHistory(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new FileNotFoundException();
        string actual = File.Exists(path) ? path : File.Exists(path + ".zst") ? path + ".zst" : throw new FileNotFoundException();
        var file = new FileStream(actual, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 16384, FileOptions.SequentialScan);
        return actual.EndsWith(".zst", StringComparison.OrdinalIgnoreCase) ? new ZstdSharp.DecompressionStream(file, leaveOpen: false) : file;
    }

    static readonly string[] InjectedPrefixes = ["# AGENTS.md", "<environment_context", "<external_codex_apps", "<in-app-browser-context", "<user_instructions",
        "<permissions", "<INSTRUCTIONS", "<system-reminder", "<local-command", "<command-name", "<command-message", "<turn_aborted", "<user_shell_command"];
    /// <summary>App-injected context that arrives in the user role (instructions, environment, page state) is not something the user wrote.</summary>
    public static bool IsInjectedContext(string text)
    {
        var trimmed = text.TrimStart();
        return InjectedPrefixes.Any(p => trimmed.StartsWith(p, StringComparison.Ordinal));
    }

    static bool Contains(string text, string token) => text.Replace('\\', '/').Contains(token.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);

    static string Excerpt(string text, string[] tokens)
    {
        int match = tokens.Select(t => text.IndexOf(t, StringComparison.OrdinalIgnoreCase)).Where(i => i >= 0).DefaultIfEmpty(0).Min();
        int start = Math.Max(0, match - 65), length = Math.Min(260, text.Length - start);
        return (start > 0 ? "…" : "") + string.Join(" ", text.Substring(start, length).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) + (start + length < text.Length ? "…" : "");
    }

    static (string Role, string Text)? VisibleMessage(JsonElement root)
    {
        static string S(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
        if (root.ValueKind != JsonValueKind.Object) return null;
        // Claude Code transcript: visible user/assistant text only; no tool results, thinking, meta or side chains.
        if (S(root, "type") is "user" or "assistant" && root.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("isMeta", out var meta) && meta.ValueKind == JsonValueKind.True) return null;
            if (root.TryGetProperty("isSidechain", out var side) && side.ValueKind == JsonValueKind.True) return null;
            if (!m.TryGetProperty("content", out var body)) return null;
            string text = body.ValueKind == JsonValueKind.String ? body.GetString()! : body.ValueKind == JsonValueKind.Array
                ? string.Join('\n', body.EnumerateArray().Where(c => S(c, "type") == "text").Select(c => S(c, "text"))) : "";
            return text.Length == 0 ? null : (S(m, "role") == "user" ? "You" : "Claude", text);
        }
        if (!root.TryGetProperty("payload", out var p) || p.ValueKind != JsonValueKind.Object) return null;
        if (S(root, "type") == "event_msg" && S(p, "type") is "user_message" or "agent_message")
            return (S(p, "type") == "user_message" ? "You" : "Codex", S(p, "message"));
        if (S(root, "type") != "response_item" || S(p, "type") != "message" || S(p, "role") is not ("user" or "assistant")) return null;
        if (S(p, "channel") is not ("" or "final" or "commentary")) return null;
        if (!p.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array) return null;
        return (S(p, "role") == "user" ? "You" : "Codex", string.Join("\n", content.EnumerateArray()
            .Where(c => S(c, "type") is "input_text" or "output_text").Select(c => S(c, "text"))));
    }

    static IEnumerable<string?> Records(StreamReader reader, CancellationToken cancellation)
    {
        var buffer = new char[16384]; var line = new StringBuilder(); bool oversized = false;
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int i = 0; i < read; i++)
            {
                if (buffer[i] == '\n')
                {
                    if (oversized) yield return null; else if (line.Length > 0) yield return line.ToString();
                    line.Clear(); oversized = false;
                }
                else if (!oversized)
                {
                    if (line.Length == MaxRecordCharacters) { line.Clear(); oversized = true; }
                    else line.Append(buffer[i]);
                }
            }
        }
        cancellation.ThrowIfCancellationRequested();
        if (oversized) yield return null; else if (line.Length > 0) yield return line.ToString();
    }
}
