using System.Runtime.InteropServices;

namespace ResourceDesk.Core;

public enum ReleaseKind { IdleClaudeSession, OrphanedHelper, CodexLeftover, IdleExplorer }
public sealed record ReleaseItem(ReleaseKind Kind, string Label, string Detail, IReadOnlyList<ProcessInfo> Processes)
{
    public long CommitBytes => Processes.Sum(p => p.PrivateBytes);
    public long RamBytes => Processes.Sum(p => p.PrivateWorkingSetBytes);
    public string Key => Kind + ":" + string.Join(",", Processes.Select(p => p.Id + "@" + p.StartedUtc.Ticks));
}
public sealed record ReleasePlan(IReadOnlyList<ReleaseItem> Items, IReadOnlyList<string> Kept);
public sealed record ReleaseOptions(DateTime NowUtc, TimeSpan IdleAfter, IReadOnlySet<int> WindowOwners, int ShellPid, int SelfPid)
{
    public static readonly TimeSpan MinimumAge = TimeSpan.FromMinutes(10);
}
public sealed record ReleaseResult(int Stopped, int AlreadyExited, long FreedCommitBytes, IReadOnlyList<string> Failures);

/// <summary>
/// "Smart" memory release. Planning is pure and conservative: only processes that can be restarted on demand
/// (idle Claude sessions reopen when selected) or that have lost their owner. Execution re-plans from a fresh
/// snapshot and terminates each process only through an identity-checked handle.
/// </summary>
public static class RamRelease
{
    public static ReleasePlan Plan(ProcessSnapshot snapshot, IReadOnlyList<ClaudeSession> sessions, ReleaseOptions options)
    {
        var map = snapshot.Processes.ToDictionary(p => p.Id);
        var children = snapshot.Processes.Where(p => map.TryGetValue(p.ParentId, out var parent) && ProcessAttribution.ValidParent(p, parent))
            .ToLookup(p => p.ParentId);
        bool Orphan(ProcessInfo p) => !map.TryGetValue(p.ParentId, out var parent) || !ProcessAttribution.ValidParent(p, parent);
        bool Old(ProcessInfo p) => options.NowUtc - p.StartedUtc >= ReleaseOptions.MinimumAge;
        List<ProcessInfo> Tree(ProcessInfo root)
        {
            var result = new List<ProcessInfo>(); var seen = new HashSet<int>();
            void Walk(ProcessInfo p) { if (!seen.Add(p.Id)) return; foreach (var c in children[p.Id]) Walk(c); result.Add(p); } // children first
            Walk(root); return result;
        }
        var items = new List<ReleaseItem>(); var kept = new List<string>(); var claimed = new HashSet<int> { options.SelfPid };
        var byCli = sessions.Where(s => s.CliSessionId.Length > 0).GroupBy(s => s.CliSessionId).ToDictionary(g => g.Key, g => g.OrderByDescending(s => s.LastActivityAt).First());

        foreach (var cli in snapshot.Processes.Where(IsClaudeCli).OrderBy(p => p.StartedUtc))
        {
            var resume = ClaudeSessionCatalog.ResumeId(cli.CommandLine);
            if (resume == null || !byCli.TryGetValue(resume, out var session)) { kept.Add($"Claude process {cli.Id}: no matching desktop session"); continue; }
            var idle = options.NowUtc - DateTimeOffset.FromUnixTimeMilliseconds(session.LastActivityAt).UtcDateTime;
            if (session.TurnOpen || session.AwaitingPerson) { kept.Add($"{session.Title}: working or waiting for you"); continue; }
            if (idle < options.IdleAfter || !Old(cli)) { kept.Add($"{session.Title}: active {Ago(idle)} ago"); continue; }
            var tree = Tree(cli);
            var other = tree.FirstOrDefault(p => p.Id != cli.Id && !IsSessionHelper(p));
            if (other != null) { kept.Add($"{session.Title}: runs {other.Name} (background work)"); continue; }
            if (tree.Any(p => claimed.Contains(p.Id))) continue;
            claimed.UnionWith(tree.Select(p => p.Id));
            items.Add(new(ReleaseKind.IdleClaudeSession, session.Title, $"idle {Ago(idle)} · {Short(session.Cwd)} · reopens when selected", tree));
        }
        foreach (var p in snapshot.Processes.Where(p => !claimed.Contains(p.Id) && Orphan(p) && Old(p) && IsOrphanableHelper(p)).OrderBy(p => p.StartedUtc))
        {
            var tree = Tree(p);
            if (tree.Any(t => claimed.Contains(t.Id))) continue;
            claimed.UnionWith(tree.Select(t => t.Id));
            bool codex = IsCodexHelper(p);
            items.Add(new(codex ? ReleaseKind.CodexLeftover : ReleaseKind.OrphanedHelper, HelperName(p), $"owner exited · running since {p.StartedUtc.ToLocalTime():dd.MM HH:mm}", tree));
        }
        foreach (var p in snapshot.Processes.Where(p => !claimed.Contains(p.Id) && IsFactoryExplorer(p) && p.Id != options.ShellPid && Old(p)))
        {
            if (options.WindowOwners.Contains(p.Id)) { kept.Add($"Explorer {p.Id}: has an open window"); continue; }
            claimed.Add(p.Id);
            items.Add(new(ReleaseKind.IdleExplorer, "Explorer background process", "no open window · Windows starts it again when needed", [p]));
        }
        return new(items, kept);
    }

    /// <summary>Re-plans from a fresh snapshot and stops only items still present with identical process identities.</summary>
    public static ReleaseResult Execute(IEnumerable<ReleaseItem> selected, ReleasePlan fresh)
    {
        int stopped = 0, gone = 0; long freed = 0; var failures = new List<string>();
        var current = fresh.Items.ToDictionary(i => i.Key);
        foreach (var item in selected)
        {
            if (!current.TryGetValue(item.Key, out var live)) { failures.Add($"{item.Label}: changed since planning; left running."); continue; }
            foreach (var process in live.Processes) // children first
            {
                switch (ProcessController.TerminateExact(process))
                {
                    case TerminateOutcome.Stopped: stopped++; freed += process.PrivateBytes; break;
                    case TerminateOutcome.Gone: gone++; break;
                    default: failures.Add($"{item.Label}: PID {process.Id} could not be verified or stopped."); break;
                }
            }
        }
        return new(stopped, gone, freed, failures);
    }

    internal static string NormPath(ProcessInfo p) => p.ExecutablePath.Replace('\\', '/').ToLowerInvariant();
    static string Cmd(ProcessInfo p) => p.CommandLine.Replace('\\', '/').ToLowerInvariant();
    static string Exe(ProcessInfo p) => NormPath(p).Split('/').Last();

    /// <summary>Claude Code CLI started by the desktop app (not a terminal install).</summary>
    public static bool IsClaudeCli(ProcessInfo p) => Exe(p) == "claude.exe" && NormPath(p).Contains("/claude/claude-code/");

    /// <summary>What a Claude session legitimately runs between turns: consoles and MCP servers.</summary>
    public static bool IsSessionHelper(ProcessInfo p) => Exe(p) == "conhost.exe" || IsMcpServer(p);

    static bool IsMcpServer(ProcessInfo p)
    {
        string cmd = Cmd(p), exe = Exe(p);
        if (cmd.Contains("mp_hub")) return false; // the single MemPalace writer is a service, never a helper
        if (cmd.Contains("pandacode_mcp.py") || cmd.Contains("mempalace-mcp") || cmd.Contains("/.claude/plugins/") || cmd.Contains("/.codex/plugins/")) return true;
        return exe is "node.exe" or "python.exe" or "pythonw.exe" or "uv.exe" or "uvx.exe" or "npx.exe" or "cmd.exe" or "bun.exe" or "deno.exe"
            && (cmd.Contains("mcp-server") || cmd.Contains("@modelcontextprotocol") || cmd.Contains("_mcp.") || cmd.Contains("-mcp.") || cmd.Contains("/mcp/") || cmd.Contains("mcp_server"));
    }

    static bool IsCodexHelper(ProcessInfo p)
    {
        string path = NormPath(p), cmd = Cmd(p), exe = Exe(p);
        if (exe is "codex.exe" or "chatgpt.exe" or "codex-windows-sandbox-service.exe") return false;
        return exe == "node_repl.exe" || path.Contains("/windowsapps/openai.codex_") || path.Contains("/.cache/codex-runtimes/") || cmd.Contains("/.codex/plugins/");
    }

    static bool IsOrphanableHelper(ProcessInfo p) => Exe(p) != "conhost.exe" && (IsMcpServer(p) || IsCodexHelper(p));

    static bool IsFactoryExplorer(ProcessInfo p) => Exe(p) == "explorer.exe" && NormPath(p).StartsWith("c:/windows/") && Cmd(p).Contains("/factory,");

    static string HelperName(ProcessInfo p)
    {
        string cmd = Cmd(p);
        if (cmd.Contains("pandacode_mcp")) return "PandaCode MCP";
        if (cmd.Contains("mempalace-mcp")) return "MemPalace MCP";
        if (Exe(p) == "node_repl.exe") return "Codex node_repl";
        return (IsCodexHelper(p) ? "Codex helper · " : "MCP helper · ") + p.Name;
    }

    public static string Ago(TimeSpan span) => span.TotalDays >= 1 ? $"{span.TotalDays:0.#} d" : span.TotalHours >= 1 ? $"{span.TotalHours:0.#} h" : $"{Math.Max(0, span.TotalMinutes):0} min";
    static string Short(string path)
    {
        var parts = path.Replace('\\', '/').TrimEnd('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length <= 2 ? path : "…/" + string.Join("/", parts[^2..]);
    }
}

/// <summary>Top-level window owners and the shell process, for keeping Explorer windows the user still has open.</summary>
public static class DesktopWindows
{
    public static IReadOnlySet<int> VisibleWindowOwners()
    {
        var owners = new HashSet<int>();
        EnumWindows((hwnd, _) =>
        {
            if (IsWindowVisible(hwnd) && GetWindowTextLength(hwnd) > 0 && GetWindowThreadProcessId(hwnd, out uint pid) != 0) owners.Add((int)pid);
            return true;
        }, IntPtr.Zero);
        return owners;
    }
    public static int ShellPid() { var shell = GetShellWindow(); return shell != IntPtr.Zero && GetWindowThreadProcessId(shell, out uint pid) != 0 ? (int)pid : 0; }

    delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextLength(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
}

/// <summary>Physical memory now, for a before/after line. Not a monitoring source.</summary>
public static class MemoryStatus
{
    public static long AvailableBytes()
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return GlobalMemoryStatusEx(ref status) ? (long)status.ullAvailPhys : 0;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX { public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);
}
