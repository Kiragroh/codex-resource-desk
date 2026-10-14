# 0.2.2 — Queue and Steer now (local test build)

While a chat is working, Queue stores one message to send once after the chat becomes ready. Steer now sends a correction into the current work. The waiting message stays visible and can be removed. Ctrl+Enter queues during work; Ctrl+Shift+Enter steers.

The outbox lives in Resource Desk memory and requires the app to keep running. Connection/owner/state changes pause it. Uncertain deliveries are never retried automatically; drafts and queued text are preserved for review. Exit warns before discarding drafts and queues. This is separate from Codex's persistent queue.

Includes the 0.2.1 status colors, spinning working indicator, unseen-finish highlight, model/effort/speed chips and published progress summaries. 65 fixture groups and 15 native demo UI checks passed. Live UI checks send no model prompts; the first real Queue/Steer use remains a user acceptance test.

Exit the old Resource Desk through its tray menu, then reopen with the desktop shortcut. Previous portable folders remain available. Local preview only; not published as a GitHub release.
