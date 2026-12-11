# 0.3.0 — Claude + Codex sessions, and Free RAM

**Sessions view.** One list of local Claude Code (desktop app) sessions and Codex chats, newest first,
with All / Claude / Codex filters. Search matches title, project, folder and the last recap (Claude) or
first message (Codex). *Search message text* streams the local histories on demand: Claude transcripts
(`~/.claude/projects/*/<cli-session>.jsonl`) and Codex rollouts, now including compressed
`.jsonl.zst` rollouts (previously 372 of 482 active Codex chats were unsearchable). Only visible user and
assistant text is searched; tool results, reasoning, side chains and app-injected context
(AGENTS.md, environment, system reminders) are skipped. Nothing is indexed or written.
*Open in Claude / Codex* launches only validated `claude://claude.ai/epitaxy/local_<uuid>` or
`codex://threads/<uuid>` links. Claude session metadata is read from
`%APPDATA%\Claude\claude-code-sessions` (read-only).

**Free RAM…** (Desk header, Sessions header, tray menu). Shows a plan first; nothing runs without the
button press. Groups, each can be unticked:
- *Idle Claude sessions* (idle ≥ 6 h by default; 1 h / 24 h / 2 d selectable): the session's CLI process plus
  its consoles and MCP servers. The session stays in the Claude app and restarts when selected. Sessions
  with an open turn or waiting for the user are never touched; a session that runs anything other than
  consoles/MCP servers (background commands, servers) is left running.
- *Orphaned helpers*: MCP servers whose owner process has exited (never services such as the GPU queue or
  the MemPalace hub).
- *Codex leftovers*: Codex runtimes that no longer have a Codex parent.
- *Explorer background processes*: `/factory` Explorer instances with no visible window (never the shell).
Execution re-reads sessions and the GPUqueue snapshot, re-plans, and stops only items whose processes are
unchanged; each process is terminated through a handle checked for PID, start time and image path,
children first. Processes younger than 10 minutes are skipped.

Verification: 125 fixture groups (catalog parsing, transcript filtering, zstd + corrupt archives, link
validation, release planning incl. PID reuse, background work, services, Explorer windows, stale
selection). Native checks: sessions search + detail (metadata and message text against live data),
Free RAM plan preview (no execution), demo UI, paused start, tray lifecycle. A manual stop of one idle
Claude session (11.12.2026) left it listed as idle in the Claude app without an error state.
Dry run on 11.12.2026: 26 idle sessions, 208 processes, ≈3.5 GiB RAM / 19.7 GiB commit.

Dependency: ZstdSharp.Port 0.9.1 (MIT) for reading compressed Codex histories.
