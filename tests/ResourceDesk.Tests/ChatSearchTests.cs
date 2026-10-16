using System.Runtime.InteropServices;
using ResourceDesk.Core;

namespace ResourceDesk.Tests;

public static class ChatSearchTests
{
    public static int Run()
    {
        void Check(bool value) { if (!value) throw new Exception("Chat search fixture failed"); }
        var row = new ChatEntry("a", "Review dose export", "Physics", @"\\server\Research\Project Alpha", 1, "");
        Check(ChatSearch.Matches(row, "DOSE", false));
        Check(ChatSearch.Matches(row, "physics", false));
        Check(ChatSearch.Matches(row, "project alpha", false));
        Check(ChatSearch.Matches(row, "research/project", false));
        Check(ChatSearch.Matches(row, "dose alpha", false) && !ChatSearch.Matches(row, "dose missing", false));
        Check(!ChatSearch.Matches(row with { Archived = true }, "dose", false) && ChatSearch.Matches(row with { Archived = true }, "dose", true));
        Check(ChatSearch.Matches(row, "  ", false));
        string fixture = Path.Combine(Path.GetTempPath(), "ResourceDesk.Search." + Guid.NewGuid().ToString("N") + ".sqlite");
        IntPtr db = IntPtr.Zero;
        try
        {
            Check(sqlite3_open_v2(fixture, out db, 6, IntPtr.Zero) == 0);
            string sql = "CREATE TABLE projects(id TEXT,name TEXT); CREATE TABLE threads(id TEXT,name TEXT,title TEXT,project_id TEXT,cwd TEXT,recency_at_ms INTEGER,updated_at_ms INTEGER,updated_at INTEGER,preview TEXT,archived INTEGER,agent_path TEXT,source TEXT,originator TEXT,rollout_path TEXT); BEGIN;";
            for (int i = 0; i < 501; i++) sql += $"INSERT INTO threads VALUES('{Guid.NewGuid()}',NULL,'Chat {i}',NULL,'C:/Projects/Alpha',{i},0,0,'',{i % 2},'/root','cli','codex','C:/fixture.jsonl');";
            sql += $"INSERT INTO threads VALUES('{Guid.NewGuid()}',NULL,'Hidden subagent',NULL,'',0,0,0,'',1,'/root/sub','subagent','codex',''); COMMIT;";
            Check(sqlite3_exec(db, sql, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) == 0);
            sqlite3_close(db); db = IntPtr.Zero;
            var all = ChatCatalog.Read(fixture, true); var active = ChatCatalog.Read(fixture);
            Check(all.Count == 501 && all.Count(r => r.Archived) == 250 && all[0].Title == "Chat 500" && all[0].RolloutPath == "C:/fixture.jsonl");
            Check(active.Count == 251 && active.All(r => !r.Archived));
        }
        finally { if (db != IntPtr.Zero) sqlite3_close(db); if (File.Exists(fixture)) File.Delete(fixture); }
        return 9;
    }
    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out IntPtr db, int flags, IntPtr vfs);
    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_exec(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, IntPtr callback, IntPtr arg, IntPtr error);
    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_close(IntPtr db);
}
