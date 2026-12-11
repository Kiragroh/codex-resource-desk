# Local chat companion, v0.2.5 preview

The Chats view indexes all local Codex chats, including archived metadata, newest activity first, with title/project/folder search and project labels. Archived matches are opt-in. It uses a read-only Windows SQLite connection to the existing local catalog. New catalog project assignments take precedence; missing assignments can use the desktop's legacy local-project map, respecting explicit projectless entries. No database, rollout, account token or desktop configuration is written.

## Connection

Resource Desk is a follower of the running Windows desktop through its local named pipe. It identifies itself as `resource-desk`, verifies the server process belongs to a standard OpenAI desktop installation in the same Windows session, discovers the existing owner, and subscribes to that owner's versioned state stream. It never claims ownership, launches app-server, resumes a dormant thread, or starts MCPs. The installed desktop inspected during development was 26.1007.2314.0. This internal desktop protocol is **experimental and not a public compatibility guarantee**. A separately launched official app-server would not provide the same live desktop session, so it is not used as a fallback.

Catalog refresh is every 30 seconds. Status rendering is every two seconds; event delivery is local IPC. At most 50 recent chats, the selected chat, and previously observed active chats are followed. Other chats are searchable but their unobserved state is not inferred to be idle. Opening a dormant chat in Codex first makes it available to the companion. An unavailable owner, disconnected pipe, unknown protocol or revision gap disables sending until fresh state is available.

Only the selected chat retains its full received state; others retain small status projections. The selected view shows recent user/assistant messages as selectable plain text. Tool outputs, attachments and full history remain in Codex. No prompts or transcripts are logged or included in resource exports. Drafts stay in process memory and disappear on exit; tray Exit warns before discarding drafts.

## Sending

Send / Ctrl+Enter is enabled only for a freshly observed ready chat. It discovers the owner again, rechecks state, supplies a unique message ID and invokes the desktop follower start-turn request once. Existing thread settings are inherited; no model, permission, sandbox or approval override is supplied. A confirmed turn ID is required before clearing the draft. Ambiguous delivery keeps the draft, blocks repeat sending in that app session and asks the user to check the official app. There are no automatic prompt retries. Approvals and structured question replies remain in Codex.

`Open in Codex` launches only a validated UUID-based `codex://threads/<id>` URI. No prompt is put into that URI and no arbitrary URL or shell command can be launched through it.

The tray icon shows working chats at the bottom left (blue) and unseen finished chats at the bottom right (purple). Finishes are observed busy-to-ready transitions, not inferred from old history, and do not imply success. Viewing a finished chat acknowledges it locally; nothing changes the official app’s read state. The optional tray menu setting counts every observed finish since launch instead. Badges cap at 9+ with exact tooltip counts. The tray also shows observed Working / Needs attention counts and a menu of up to 12 active chat titles with projects, linking back to the companion view. Resource Pause controls only resource sampling; chat activity continues independently.

## Verification boundary

Tests cover state revisions, stale/unknown behavior, status projection, canonical message order, legacy project fallback, URI validation, fragmented pipe framing, Unicode send payloads, unchanged permissions and exactly one send against a disposable fake pipe server. Live verification reads the real catalog, owner, messages and state patches and exercises native WPF selection/search/draft preservation. It sends **no model prompt**. The first real message from the companion remains a user acceptance test; this preview must not be described as end-to-end message delivery validated across Codex versions.

Reference: OpenAI documents the separate [app-server integration surface](https://developers.openai.com/blog/codex-as-a-platform). The desktop follower adapter above is based on the locally installed desktop's protocol and is not presented as that public API.

## Activity presentation (0.2.1)

Row appearance is separate from the transport status used for send guards. Working: blue rotating ring; new finish: purple background/checkmark/NEW; attention: exclamation mark; ready: quiet dot; unavailable: minus and explicit label. Recency order remains stable. Unseen completion acknowledgment requires a fresh full snapshot in the selected, visible chat while the window is active.

Only the selected full snapshot is used for metadata. An in-progress canonical turn supplies collaboration-mode model, requested effort and serviceTierForTurn/serviceTier when present; missing values fall back to latestThreadSettings, then latestModel/latestReasoningEffort. Idle chats show current chat settings rather than a historical turn's settings. Stale or projected state yields unknown metadata. The tooltip distinguishes turn/chat sources and requested settings from actual performance. Fast/priority map to Turbo on, default to off, flex to Flex, ultrafast is explicitly labelled, and unrecognized/automatic/missing tiers stay unknown. See OpenAI's [Fast mode documentation](https://developers.openai.com/api/docs/guides/fast-mode) for the fast/priority request aliases. No measured throughput is inferred from the tier.

The live panel uses only the active turn's published reasoning.summary and assistant commentary fields. It never reads reasoning.content for display, nor displays command arguments or tool outputs. Empty summaries have an honest placeholder. Generic activity labels come from item type and execution status. Elapsed time comes from the active turn's reported start time; no token rate is estimated.

Working glyphs rotate at 24 fps only while loaded and visible with Windows client-area animation enabled. Hiding, unloading or changing state releases the animation clock. Static text and shapes carry the same meaning when animation is disabled.

## Queue and steering (0.2.2)

Queue is a session-only, one-message-per-chat outbox, separate from the official desktop queue. An explicit Queue click authorizes one send after a continuously observed chat becomes ready. Queued chats stay in the watch set. A reservation prevents overlapping timer ticks or cancellation from dispatching twice; the owner and fresh ready status are rechecked before sending. Unknown/offline/error status, owner changes and catalog removal pause the outbox without an automatic resume. Ambiguous delivery preserves the text and blocks resending. Remove cancels and restores to an empty composer; Exit warns before discarding drafts or queued messages. This version does not persist the outbox across restarts.

Steer now uses the owner's version-1 thread-follower-steer-turn request, with text input, a fresh client message ID and text-only restoreMessage/context. The desktop binds it to its current active turn. No model, service tier, permissions or workspace overrides are submitted. A nonempty turnId acknowledgment is required; uncertain delivery keeps the draft and blocks another attempt. Approval/input-request states disable steering. There is no stop or interrupt control.

Transport tests exercise accepted and unconfirmed steering without invoking a model. Outbox fixtures cover single reservation, attention waits, duplicate rejection, cancellation, disconnected/changed-owner holds and no retry after uncertainty. The real desktop is only read during verification; no live queue/steer prompt has been sent by development checks.

## Search and archives (0.2.5)

The catalog has no 500-row LIMIT. Archived metadata is read with the same local/root-chat exclusions and legacy project mapping, then filtered by the visible Include archived switch. Search is case-insensitive, normalizes slash direction and requires all whitespace-separated terms to occur across title, project name or cwd. Message content is searched only when **Search message text** is enabled. The default remains metadata only. Folder labels show the last two path components, and hover/selected-header text provides the full recorded cwd.

Archived chats are excluded from stream subscriptions and all Send/Queue/Steer actions, including rechecks immediately before dispatch. Queued work for a newly archived chat is held. Selecting an archived result shows an explicit history/restoration handoff to the official app; the search never edits the catalog or restores a chat. A scope change that hides the selected row clears its send target while preserving its draft. Active status monitoring keeps the existing bounded watch set.

## Optional message search (0.2.5)

Read rollout_path from the same read-only catalog. An explicit toggle plus a nonempty query starts a debounced, cancellable worker. A semaphore allows only one scan at a time, and a generation check rejects stale results/progress. Matches appear incrementally and Stop retains results found so far. Periodic catalog refresh does not rescan histories; the Refresh chats button does. Archive scope applies before opening files. Metadata hits need no history read.

Stream JSONL with 16 KiB buffers and a two-million-character record cap. Search user_message/agent_message events and user/assistant response messages with final/commentary/no channel, excluding analysis, tool results and system/developer messages. Terms may span metadata plus one visible message. Store only one 260-character excerpt per hit, with no disk index. Missing files and oversized/malformed records produce coverage counts; these are not silently treated as complete no-match results. Files are opened read-only with sharing for active Codex writers.


## Per-chat model controls (0.2.7)

The installed desktop 26.1013.3656.0 exposes follower model reads (version 1)
and next-turn settings updates (version 2). Apply sends only `model` and `effort`
in `threadSettings`, with `ifModelEquals` and `ifEffortEquals` preconditions.
It sends no activeTurnId, permission, collaboration mode, service tier or global
configuration override. The desktop merges these fields into existing settings,
including its collaboration-mode model. A successful update requires both
`applied: true` and a matching readback. An unconfirmed mutation blocks local
sends until settings are reloaded. Existing message/steer transport is unchanged.

A bounded local models_cache.json read supplies visible models and supported
reasoning levels. The catalog must be at most 24 hours old. It is read on chat
selection, explicit Reload and Apply, not on render ticks. No extra app-server,
model request, CLI subprocess, telemetry or persistent local preferences are
introduced. Selection changes invalidate late reads; an in-flight Apply targets
its captured chat and suspends sends/outbox draining. Queued chats must have the
queued message removed before model changes; archived chats cannot mutate.

Validation uses fake IPC mutations plus real read-only model/settings discovery.
No live chat model is changed and no prompt is submitted by development checks.
The first user Apply is the real write acceptance test. Internal desktop protocol
compatibility remains experimental.
