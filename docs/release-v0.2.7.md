# 0.2.7 — change the model from Resource Desk

Model and Thinking controls above the composer now update the selected local
Codex chat through an explicit Apply to chat action. Changes apply to the next
turn; current work/steering keep their existing model. Codex confirms saved
settings through readback. Concurrent edits use conditional updates; uncertain
outcomes never retry. Permissions, project settings and global config remain
unchanged. Model choices use fresh local Codex metadata, including supported
thinking levels, with a Reload control and safe unavailable states.

119 fixture groups passed, including model catalog visibility/freshness,
conditional updates, readback, stale edit rejection and provider isolation.
Native WPF demo checks cover model choices, dropdown rendering, thinking options
and read-only guards. Live read-only checks verified eight current model choices,
chat model/effort, catalog/search/draft behavior, and paused resource monitoring.
No live messages or model changes were submitted during verification. First
user Apply remains an acceptance test against the internal desktop protocol.

The local desktop shortcut retains --paused. Existing Resource Desk remains
running until the user exits it so drafts and the session outbox are preserved.
