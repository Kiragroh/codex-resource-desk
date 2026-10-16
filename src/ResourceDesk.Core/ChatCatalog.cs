using System.Runtime.InteropServices;
using System.Text.Json;

namespace ResourceDesk.Core;

public sealed record ChatEntry(string Id, string Title, string Project, string Cwd, long UpdatedAt, string Preview, bool Archived = false, string RolloutPath = "");

/// <summary>Read-only catalog; Windows' own SQLite. Never repairs or writes Codex state.</summary>
public static class ChatCatalog
{
    public static string CodexHome => Environment.GetEnvironmentVariable("CODEX_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
    public static IReadOnlyList<ChatEntry> Read(string? database = null, bool includeArchived = false)
    {
        database ??= Path.Combine(CodexHome, "state_5.sqlite");
        if (!File.Exists(database)) return [];
        IntPtr db = IntPtr.Zero, statement = IntPtr.Zero;
        try
        {
            if (sqlite3_open_v2(database, out db, 1, IntPtr.Zero) != 0) throw new IOException("Cannot open the local Codex chat catalog.");
            sqlite3_busy_timeout(db, 1000);
            string sql = "SELECT t.id, COALESCE(NULLIF(t.name,''),NULLIF(t.title,''),'Untitled chat'), COALESCE(p.name,'No project'), t.cwd, MAX(COALESCE(t.recency_at_ms,0),COALESCE(t.updated_at_ms,t.updated_at*1000)), t.preview, t.archived, t.rollout_path FROM threads t LEFT JOIN projects p ON p.id=t.project_id WHERE " + (includeArchived ? "" : "t.archived=0 AND ") + " (t.agent_path IS NULL OR t.agent_path='' OR t.agent_path='/root') AND t.source NOT LIKE '%subagent%' AND COALESCE(t.originator,'')!='codex_cloud' ORDER BY 5 DESC, t.id";
            if (sqlite3_prepare_v2(db, sql, -1, out statement, IntPtr.Zero) != 0) throw new IOException("Codex chat catalog format is not supported by this version.");
            var rows = new List<ChatEntry>(); int result;
            while ((result = sqlite3_step(statement)) == 100)
            {
                string S(int n) => Marshal.PtrToStringUTF8(sqlite3_column_text(statement, n)) ?? "";
                if (Guid.TryParse(S(0), out _)) rows.Add(new(S(0), S(1), S(2), S(3), sqlite3_column_int64(statement, 4), S(5), sqlite3_column_int64(statement, 6) != 0, S(7)));
            }
            if (result != 101) throw new IOException("Codex chat catalog could not be read completely.");
            string globals = Path.Combine(Path.GetDirectoryName(database)!, ".codex-global-state.json");
            if (File.Exists(globals) && new FileInfo(globals).Length < 16 * 1024 * 1024)
            {
                try
                {
                    using var stream = new FileStream(globals, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream);
                    return ApplyLegacyProjects(rows, reader.ReadToEnd());
                }
                catch (Exception ex) when (ex is IOException or JsonException) { /* Catalog labels remain available during an atomic desktop update. */ }
            }
            return rows;
        }
        finally { if (statement != IntPtr.Zero) sqlite3_finalize(statement); if (db != IntPtr.Zero) sqlite3_close(db); }
    }
    public static IReadOnlyList<ChatEntry> ApplyLegacyProjects(IReadOnlyList<ChatEntry> rows, string globalJson)
    {
        using var document = JsonDocument.Parse(globalJson);
        var root = document.RootElement;
        if (!root.TryGetProperty("local-projects", out var projects) || projects.ValueKind != JsonValueKind.Object || !root.TryGetProperty("thread-project-assignments", out var assignments) || assignments.ValueKind != JsonValueKind.Object) return rows;
        var projectless = root.TryGetProperty("projectless-thread-ids", out var ids) && ids.ValueKind == JsonValueKind.Array ? ids.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()!).ToHashSet() : [];
        return rows.Select(row =>
        {
            // New catalog assignments win. Legacy desktop membership fills only missing assignments.
            if (row.Project != "No project" || projectless.Contains(row.Id) || !assignments.TryGetProperty(row.Id, out var assignment) || assignment.ValueKind != JsonValueKind.Object) return row;
            if (!assignment.TryGetProperty("projectKind", out var kind) || kind.GetString() != "local" || !assignment.TryGetProperty("projectId", out var id) || id.ValueKind != JsonValueKind.String) return row;
            if (projects.TryGetProperty(id.GetString()!, out var project) && project.ValueKind == JsonValueKind.Object && project.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String) return row with { Project = name.GetString()! };
            return row;
        }).ToArray();
    }
    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out IntPtr db, int flags, IntPtr vfs);
    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_prepare_v2(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int n, out IntPtr statement, IntPtr tail);
    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_step(IntPtr statement);
    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr sqlite3_column_text(IntPtr statement, int column);
    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)] static extern long sqlite3_column_int64(IntPtr statement, int column);
    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_finalize(IntPtr statement);
    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_close(IntPtr db);
    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_busy_timeout(IntPtr db, int milliseconds);
}
