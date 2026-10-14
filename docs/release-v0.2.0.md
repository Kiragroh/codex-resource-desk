## Resource Desk 0.2.0 — local chat preview

- Chats sorted by recent activity, searchable by title or project, with current and legacy desktop project labels.
- Recent messages, per-chat session drafts, Send / Ctrl+Enter and Open in Codex.
- Existing desktop sessions and settings; no second agent server or MCP pool.
- Tray icon counters: blue bottom-left for running; purple bottom-right for unseen finishes, plus active/finished chat menus.

This uses an experimental Windows desktop follower protocol. Keep Codex open. Open unloaded chats in Codex first. Approvals, structured questions and active-turn steering remain in the official app. Live status covers the 50 most recent, selected and already-observed active chats; the list contains up to 500 chats.

Validation: 45 fixture groups, native chat view checks, real read-only catalog / owner / message / patch probes, and the existing resource UI / tray checks. Sending is verified against a fake desktop transport, not yet through a real model response. Please test a harmless message first. Ambiguous sends retain the draft and are never retried automatically.

Exit an older Resource Desk tray instance before launching this version. The package is portable, unsigned and independent of OpenAI.
