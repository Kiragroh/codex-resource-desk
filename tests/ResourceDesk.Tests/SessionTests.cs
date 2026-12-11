using System.Text.Json;
using ResourceDesk.Core;

namespace ResourceDesk.Tests;

/// <summary>Claude session catalog, unified search and memory-release planning. No process is terminated.</summary>
public static class SessionTests
{
    const string A = "local_11111111-2222-3333-4444-555555555555", B = "local_aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
    const string CliA = "0f0e0d0c-0b0a-4909-8807-060504030201", CliB = "a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d";

    public static int Run()
    {
        int groups = 0;
        void Check(bool value, string name) { if (!value) throw new Exception("Session fixture failed: " + name); }

        // Catalog: parse, transcript lookup, newest record wins, unreadable/foreign files skipped.
        string root = Path.Combine(Path.GetTempPath(), "ResourceDesk.Sessions." + Guid.NewGuid().ToString("N"));
        try
        {
            string sessions = Path.Combine(root, "sessions", "acct", "org"), projects = Path.Combine(root, "projects", "C--work");
            Directory.CreateDirectory(sessions); Directory.CreateDirectory(projects);
            File.WriteAllText(Path.Combine(projects, CliA + ".jsonl"), "{}\n");
            File.WriteAllText(Path.Combine(sessions, A + ".json"), JsonSerializer.Serialize(new
            {
                sessionId = A, cliSessionId = CliA.ToUpperInvariant(), title = "Team hub", cwd = @"D:\Work\Hub Project", createdAt = 1000L, lastActivityAt = 5000L,
                isArchived = false, interruptedAwaitingPerson = (object?)null, turnWrapUp = new { description = "Hub restarted." },
                spawnedFrom = new { sessionId = B, title = "Parent" }, model = "claude-opus-5-5"
            }));
            File.WriteAllText(Path.Combine(sessions, B + ".json"), JsonSerializer.Serialize(new { sessionId = B, cliSessionId = CliB, title = "", cwd = "C:/x", lastActivityAt = 9000L, isArchived = true, turnOpenAt = 8999L }));
            File.WriteAllText(Path.Combine(sessions, "local_broken.json"), "{ not json");
            File.WriteAllText(Path.Combine(sessions, "local_ffffffff-ffff-ffff-ffff-ffffffffffff.json"), "{\"sessionId\":\"../evil\"}");
            var read = ClaudeSessionCatalog.Read(Path.Combine(root, "sessions"), Path.Combine(root, "projects"));
            Check(read.Count == 2 && read[0].Id == B && read[1].Id == A, "order and filtering");
            var a = read[1];
            Check(a.CliSessionId == CliA && a.Recap == "Hub restarted." && a.ParentId == B && !a.TurnOpen && !a.AwaitingPerson && a.TranscriptPath.EndsWith(CliA + ".jsonl"), "fields");
            Check(read[0].Archived && read[0].TurnOpen && read[0].Title == "Untitled session" && read[0].TranscriptPath == "", "archived/open/untitled");
            groups++;

            // Unified index and search: both sources, summary searchable, slash-insensitive.
            var codex = new ChatEntry(Guid.NewGuid().ToString(), "Dose export", "Physics", @"C:\Projects\Alpha", 7000, "export the plan", false, "");
            var all = SessionIndex.Combine(read, [codex]);
            Check(all.Count == 3 && all[0].Source == SessionSource.Claude && all[1].Source == SessionSource.Codex, "combine order");
            Check(SessionIndex.Matches(all.First(e => e.Id == A), "hub restarted") && SessionIndex.Matches(all.First(e => e.Id == A), "work/hub project"), "summary + folder");
            Check(SessionIndex.Matches(all[1], "projects/alpha plan") && !SessionIndex.Matches(all[1], "alpha missing"), "codex terms");
            groups++;

            // Message search reads Claude transcripts: visible text only, never tool results, thinking, meta or side chains.
            string transcript = Path.Combine(projects, CliB + ".jsonl");
            File.WriteAllLines(transcript, [
                JsonSerializer.Serialize(new { type = "user", isMeta = true, message = new { role = "user", content = "secretword meta" } }),
                JsonSerializer.Serialize(new { type = "user", message = new { role = "user", content = new object[] { new { type = "tool_result", content = "secretword tool" } } } }),
                JsonSerializer.Serialize(new { type = "assistant", message = new { role = "assistant", content = new object[] { new { type = "thinking", thinking = "secretword thinking" } } } }),
                JsonSerializer.Serialize(new { type = "assistant", isSidechain = true, message = new { role = "assistant", content = new object[] { new { type = "text", text = "secretword side" } } } }),
                JsonSerializer.Serialize(new { type = "user", message = new { role = "user", content = "<system-reminder>secretword injected</system-reminder>" } }),
                JsonSerializer.Serialize(new { type = "response_item", payload = new { type = "message", role = "user", content = new object[] { new { type = "input_text", text = "# AGENTS.md instructions secretword" } } } }),
                JsonSerializer.Serialize(new { type = "assistant", message = new { role = "assistant", content = new object[] { new { type = "text", text = "The linac queue is fixed." } } } })]);
            var entry = SessionIndex.AsChatEntry(all.First(e => e.Id == B) with { TranscriptPath = transcript, Archived = false });
            Check(ChatContentSearch.Search([entry], "secretword", false).Hits.Count == 0, "hidden records excluded");
            var hit = ChatContentSearch.Search([entry], "linac queue", false).Hits.Single();
            Check(hit.Id == B && hit.Excerpt.StartsWith("Claude · ") && hit.Excerpt.Contains("linac"), "visible assistant text found");
            // Codex compresses older rollouts: <path>.jsonl.zst is read when <path>.jsonl is gone.
            string rollout = Path.Combine(projects, "rollout.jsonl");
            using (var zst = new ZstdSharp.CompressionStream(File.Create(rollout + ".zst"), leaveOpen: false))
            using (var writer = new StreamWriter(zst))
                writer.WriteLine(JsonSerializer.Serialize(new { type = "event_msg", payload = new { type = "agent_message", message = "Compressed linac history." } }));
            File.WriteAllBytes(Path.Combine(projects, "broken.jsonl.zst"), [1, 2, 3, 4, 5]);
            var compressed = new ChatEntry(Guid.NewGuid().ToString(), "Old chat", "P", "C:/p", 1, "", false, rollout);
            var broken = compressed with { Id = Guid.NewGuid().ToString(), RolloutPath = Path.Combine(projects, "broken.jsonl") };
            var zresult = ChatContentSearch.Search([compressed, broken], "compressed linac", false);
            Check(zresult.Hits.Single().Id == compressed.Id && zresult.Progress.Unavailable == 1, "zstd history read; corrupt file counted, not thrown");
            groups++;
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }

        // Identifiers and links: only validated local ids become claude:// links.
        Check(ClaudeSessionCatalog.SessionUri(A).AbsoluteUri == "claude://claude.ai/epitaxy/" + A, "link");
        foreach (var bad in new[] { "local_../x", "https://evil", A + "?x", "" })
        { try { ClaudeSessionCatalog.SessionUri(bad); Check(false, "invalid id accepted"); } catch (ArgumentException) { } }
        Check(ClaudeSessionCatalog.ResumeId("claude.exe --model=x --resume=" + CliA.ToUpperInvariant() + " --verbose") == CliA, "resume =");
        Check(ClaudeSessionCatalog.ResumeId("claude.exe --session-id=" + CliA) == CliA && ClaudeSessionCatalog.ResumeId("claude.exe --resume \"" + CliB + "\"") == CliB && ClaudeSessionCatalog.ResumeId("claude.exe --print") == null, "resume space/none");
        groups++;

        groups += PlanTests(Check);
        return groups;
    }

    static int PlanTests(Action<bool, string> Check)
    {
        var now = new DateTime(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);
        var old = now.AddDays(-2);
        const string cliPath = @"C:\Users\u\AppData\Roaming\Claude\claude-code\2.1.335\x\claude.exe", app = @"C:\Users\u\AppData\Local\AnthropicClaude\app-18\claude.exe";
        int next = 100;
        ProcessInfo P(string name, string path, string cmd, int parent, DateTime started, long bytes = 100 << 20) => new(next++, parent, started, name, cmd, path, bytes, bytes, bytes, 0, 1);
        var desktop = P("claude.exe", app, "claude.exe", 4, old.AddHours(-1));
        var idleCli = P("claude.exe", cliPath, $"claude.exe --resume={CliA}", desktop.Id, old);
        var idleConsole = P("conhost.exe", @"C:\Windows\System32\conhost.exe", "conhost.exe 0x4", idleCli.Id, old);
        var idleMcp = P("python.exe", @"C:\Python\python.exe", @"python C:\Scripts\PandaCodeMCP\pandacode_mcp.py", idleCli.Id, old);
        var activeCli = P("claude.exe", cliPath, $"claude.exe --resume={CliB}", desktop.Id, old);
        var busyCli = P("claude.exe", cliPath, "claude.exe --resume=11111111-1111-1111-1111-111111111111", desktop.Id, old);
        var busyServer = P("python.exe", @"C:\Python\python.exe", "python -m http.server 8765", busyCli.Id, old);
        var unknownCli = P("claude.exe", cliPath, "claude.exe --resume=22222222-2222-2222-2222-222222222222", desktop.Id, old);
        var terminalClaude = P("claude.exe", @"C:\Users\u\.local\bin\claude.exe", $"claude --resume={CliA}", 4, old);
        var orphanMcp = P("python.exe", @"C:\Python\python.exe", @"python C:\Scripts\PandaCodeMCP\pandacode_mcp.py", 9999, old);
        var orphanService = P("python.exe", @"C:\Python\python.exe", @"python C:\GPUqueue\server.py --port 11436", 9998, old);
        var hub = P("pythonw.exe", @"C:\venv\pythonw.exe", @"pythonw C:\.mempalace\tools\mp_hub.py mempalace-mcp", 9997, old);
        var orphanConsole = P("conhost.exe", @"C:\Windows\System32\conhost.exe", "conhost.exe 0x4", 9996, old);
        var codexRepl = P("node_repl.exe", @"C:\Program Files\WindowsApps\OpenAI.Codex_26_x64\app\resources\cua_node\bin\node_repl.exe", "node_repl.exe", 9995, old);
        var youngOrphan = P("python.exe", @"C:\Python\python.exe", @"python C:\x\pandacode_mcp.py", 9994, now.AddMinutes(-2));
        var shell = P("explorer.exe", @"C:\Windows\explorer.exe", @"C:\WINDOWS\Explorer.EXE", 4, old);
        var idleExplorer = P("explorer.exe", @"C:\Windows\explorer.exe", @"C:\WINDOWS\explorer.exe /factory,{75dff2b7} -Embedding", 4, old);
        var windowExplorer = P("explorer.exe", @"C:\Windows\explorer.exe", @"C:\WINDOWS\explorer.exe /factory,{75dff2b7} -Embedding", 4, old);
        var launched = P("notepad.exe", @"C:\Windows\notepad.exe", "notepad", idleExplorer.Id, old);
        var reused = P("python.exe", @"C:\Python\python.exe", @"python pandacode_mcp.py", idleCli.Id, old.AddDays(-5)); // older than its "parent": PID reuse
        var processes = new[] { desktop, idleCli, idleConsole, idleMcp, activeCli, busyCli, busyServer, unknownCli, terminalClaude, orphanMcp, orphanService, hub, orphanConsole, codexRepl, youngOrphan, shell, idleExplorer, windowExplorer, launched, reused };
        var snapshot = new ProcessSnapshot(now, new SystemMemory(64L << 30, 10L << 30, 0, 0, 0, 0), processes, 1, []);
        long ms(DateTime t) => new DateTimeOffset(t).ToUnixTimeMilliseconds();
        var sessions = new[]
        {
            new ClaudeSession(A, CliA, "Idle", "C:/a", 0, ms(now.AddHours(-30)), false, false, false, "", "", "", ""),
            new ClaudeSession(B, CliB, "Recent", "C:/b", 0, ms(now.AddHours(-1)), false, false, false, "", "", "", ""),
            new ClaudeSession("local_33333333-3333-3333-3333-333333333333", "11111111-1111-1111-1111-111111111111", "Busy", "C:/c", 0, ms(now.AddDays(-3)), false, false, false, "", "", "", ""),
        };
        var options = new ReleaseOptions(now, TimeSpan.FromHours(6), new HashSet<int> { windowExplorer.Id }, shell.Id, -1);
        var plan = RamRelease.Plan(snapshot, sessions, options);
        var claude = plan.Items.Where(i => i.Kind == ReleaseKind.IdleClaudeSession).ToArray();
        Check(claude.Length == 1 && claude[0].Processes.Select(p => p.Id).ToHashSet().SetEquals([idleCli.Id, idleConsole.Id, idleMcp.Id]), "only the idle session with its helpers");
        Check(claude[0].Processes[^1].Id == idleCli.Id, "children are stopped before the session process");
        Check(plan.Kept.Any(k => k.StartsWith("Recent")) && plan.Kept.Any(k => k.StartsWith("Busy") && k.Contains("background")) && plan.Kept.Any(k => k.Contains("no matching")), "kept reasons");
        var stopping = plan.Items.SelectMany(i => i.Processes).Select(p => p.Id).ToHashSet();
        foreach (var never in new[] { desktop, activeCli, busyCli, busyServer, unknownCli, terminalClaude, orphanService, hub, orphanConsole, youngOrphan, shell, windowExplorer, launched })
            Check(!stopping.Contains(never.Id), "protected " + never.Name + " " + never.CommandLine);
        Check(plan.Items.Any(i => i.Kind == ReleaseKind.OrphanedHelper && i.Processes.Single().Id == orphanMcp.Id), "orphaned MCP");
        Check(plan.Items.Any(i => i.Kind == ReleaseKind.OrphanedHelper && i.Processes.Single().Id == reused.Id), "PID reuse: older 'child' is an orphan, not part of the session");
        Check(plan.Items.Any(i => i.Kind == ReleaseKind.CodexLeftover && i.Processes.Single().Id == codexRepl.Id), "codex leftover");
        Check(plan.Items.Any(i => i.Kind == ReleaseKind.IdleExplorer && i.Processes.Single().Id == idleExplorer.Id), "explorer without window, not its launched programs");
        // A session that becomes busy, or a process that is replaced, is dropped at execution time.
        var waiting = sessions.Select(s => s.Id == A ? s with { AwaitingPerson = true } : s).ToArray();
        Check(!RamRelease.Plan(snapshot, waiting, options).Items.Any(i => i.Kind == ReleaseKind.IdleClaudeSession), "waiting session kept");
        var replaced = snapshot with { Processes = processes.Select(p => p.Id == idleMcp.Id ? p with { StartedUtc = p.StartedUtc.AddSeconds(1) } : p).ToArray() };
        var fresh = RamRelease.Plan(replaced, sessions, options);
        Check(fresh.Items.All(i => i.Key != claude[0].Key), "changed identity changes the item key");
        var result = RamRelease.Execute([claude[0]], fresh);
        Check(result.Stopped == 0 && result.Failures.Count == 1, "stale selection is never executed");
        return 2;
    }
}
