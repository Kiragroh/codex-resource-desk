# 0.2.1 — visible chat activity (local test build)

Working chats now have a blue spinning ring. New, unseen finishes have a purple card, checkmark and NEW label; attention, ready and unavailable states have distinct labels and glyphs. The list remains ordered by recent chat activity.

The chat header displays model, thinking effort and reported Turbo/Fast mode. A live panel shows elapsed time, the current work type and published thinking summaries or progress updates. Unknown values remain unknown; requested speed is not a performance measurement. Raw reasoning and tool outputs are excluded.

Animation stops when hidden and follows Windows motion preferences. Opening a completed chat acknowledges it only after fresh history is available. Existing chat sending and resource controls are unchanged.

Validation: 54 fixture groups, 14 native demo UI checks, and the live chat view checks passed. No live prompt was sent. This remains a local test build against Codex desktop 26.1007.2314.0, not a public release.

Upgrade: choose Exit in the old Resource Desk tray menu, then use the desktop shortcut. Closing the window only hides it. Unsent drafts are held in memory; the app warns before discarding them. The previous portable folder is retained for rollback.
