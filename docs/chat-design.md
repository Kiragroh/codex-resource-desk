# Local chat companion, v0.2.0 preview

The Chats view lists up to 500 non-archived local Codex chats, newest activity first, with search and project labels. It uses a read-only Windows SQLite connection to the existing local catalog. New catalog project assignments take precedence; missing assignments can use the desktop's legacy local-project map, respecting explicit projectless entries. No database, rollout, account token or desktop configuration is written.

## Connection

Resource Desk is a follower of the running Windows desktop through its local named pipe. It identifies itself as `resource-desk`, verifies the server process belongs to a standard OpenAI desktop installation in the same Windows session, discovers the existing owner, and subscribes to that owner's versioned state stream. It never claims ownership, launches app-server, resumes a dormant thread, or starts MCPs. The installed desktop inspected during development was 26.1007.2314.0. This internal desktop protocol is **experimental and not a public compatibility guarantee**. A separately launched official app-server would not provide the same live desktop session, so it is not used as a fallback.

Catalog refresh is every 30 seconds. Status rendering is every two seconds; event delivery is local IPC. At most 50 recent chats, the selected chat, and previously observed active chats are followed. Other chats are searchable but their unobserved state is not inferred to be idle. Opening a dormant chat in Codex first makes it available to the companion. An unavailable owner, disconnected pipe, unknown protocol or revision gap disables sending until fresh state is available.

Only the selected chat retains its full received state; others retain small status projections. The selected view shows recent user/assistant messages as selectable plain text. Tool outputs, attachments and full history remain in Codex. No prompts or transcripts are logged or included in resource exports. Drafts stay in process memory and disappear on exit; tray Exit warns before discarding drafts.

## Sending

Send / Ctrl+Enter is enabled only for a freshly observed ready chat. It discovers the owner again, rechecks state, supplies a unique message ID and invokes the desktop follower start-turn request once. Existing thread settings are inherited; no model, permission, sandbox or approval override is supplied. A confirmed turn ID is required before clearing the draft. Ambiguous delivery keeps the draft, blocks repeat sending in that app session and asks the user to check the official app. There are no automatic prompt retries. Approvals, active-turn steering and structured question replies remain in Codex for this first version.

`Open in Codex` launches only a validated UUID-based `codex://threads/<id>` URI. No prompt is put into that URI and no arbitrary URL or shell command can be launched through it.

The tray icon shows working chats at the bottom left (blue) and unseen finished chats at the bottom right (purple). Finishes are observed busy-to-ready transitions, not inferred from old history, and do not imply success. Viewing a finished chat acknowledges it locally; nothing changes the official app’s read state. The optional tray menu setting counts every observed finish since launch instead. Badges cap at 9+ with exact tooltip counts. The tray also shows observed Working / Needs attention counts and a menu of up to 12 active chat titles with projects, linking back to the companion view. Resource Pause controls only resource sampling; chat activity continues independently.

## Verification boundary

Tests cover state revisions, stale/unknown behavior, status projection, canonical message order, legacy project fallback, URI validation, fragmented pipe framing, Unicode send payloads, unchanged permissions and exactly one send against a disposable fake pipe server. Live verification reads the real catalog, owner, messages and state patches and exercises native WPF selection/search/draft preservation. It sends **no model prompt**. The first real message from the companion remains a user acceptance test; this preview must not be described as end-to-end message delivery validated across Codex versions.

Reference: OpenAI documents the separate [app-server integration surface](https://developers.openai.com/blog/codex-as-a-platform). The desktop follower adapter above is based on the locally installed desktop's protocol and is not presented as that public API.
