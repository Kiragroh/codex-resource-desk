# 0.2.5 optional message-search verification

- 90 fixture groups: visible messages, escaped Unicode, metadata plus message matching, archive scope, reasoning/tool exclusion, missing files, bounded records/excerpts, incremental hits and cancellation.
- 26 native demo UI checks, including opt-in default, content-only excerpts, archive scope, rapid query changes, disabling content search and Stop.
- Live read-only search: 639 chats, no unavailable files, three matches for VisionRT DLLs; the requested chat is among them. 237 histories contain oversized/malformed records and are reported as partly read. 147.5 seconds for the all-archive query; local catalog history totals about 50.3 GiB. A process sample showed about 89 MiB working set; this is not a peak-memory benchmark.
- Live native chat view: 639 rows, archive guards, empty-send/queue/steer guards, selection and draft restoration passed.
- Release build: zero warnings/errors. Native demo layout inspected. No prompts sent, chats restored or integration settings changed.

# 0.2.4 title/folder/archive search verification

- 74 fixture groups: existing checks plus title/project/path/multiword/archive matching and a temporary 501-chat SQLite fixture proving the old cutoff is removed, archived scope is correct and subagents stay excluded.
- 20 native demo UI checks passed, including archive checkbox behavior, folder/title search, clearing hidden selection and send guards.
- Live read-only catalog: 634 records, 354 archived at verification time. Archive selection/action guards and existing message/search/draft checks passed. No prompts sent, no chat restored.
- Release build: zero warnings/errors. Demo and live layout inspected. Search uses catalog metadata only; archived message history remains in the official app.

# 0.2.3 conversation layout verification

Presentation-only update: right-aligned blue user bubbles, left-aligned neutral replies and purple progress updates. Demo and real local chat rendering inspected, including wrapped text and bounded width. Release build had zero warnings/errors; the existing 65 fixture groups, 15 demo UI checks and live history/send-guard checks passed. No prompts sent and no new test suite added for this visual change.

# 0.2.2 queue and steering verification

- Release build: zero warnings/errors. 65 fixture groups passed: previous 54 plus eight outbox and three steering transport groups.
- Outbox tests cover ready gating, approval waits, duplicate messages, single dispatch reservation, cancellation guards, connection/owner changes and no retry after unconfirmed delivery.
- Fake named-pipe transport validates steering protocol/version, Unicode, exact owner targeting, message IDs, empty context/no permission overrides, acceptance checks and exactly one request per action.
- 7 resource and 8 chat native demo checks passed, including queue/steer visibility, disabled demo actions and animation behavior. Public demo includes a simulated queued follow-up.
- Live catalog/history and active send-mode guards checked without sending a prompt. Real queue/steer delivery remains a user acceptance test. Outbox is intentionally session-only.

# 0.2.1 activity view verification

- Release build: zero warnings/errors. 54 fixture groups passed, including active-turn metadata precedence, inherited settings, unknown/stale metadata, published-summary-only display, generic tool activity and idle/trimmed history boundaries.
- 7 existing resource UI checks and 7 new native chat checks passed: distinct states, NEW cue, model/speed chips, OS motion preference, hidden animation clock release/resume and read-only demo.
- Live native view: 281 catalog rows; selected live conversation, model/effort/tier, current command activity and elapsed time rendered. Message rendering, empty-send guard, search clearing and draft restoration passed. No prompts sent.
- Demo and private live WPF screenshots inspected. Public screenshot uses simulated conversations only. No MCP or startup settings modified.
- Sending remains fake-transport tested; a real message is still a user acceptance test. Tier display is requested/reported settings, not a throughput measurement. Desktop compatibility remains experimental.

# Chat preview verification — 14 October 2026

## 0.2.0 local chat test build

- Release build: zero warnings and errors.
- 45 fixture groups: existing 30 resource safety groups plus chat state, project mapping, validated deep links and fake desktop transport checks. Fragmented frames, Unicode and a single send with inherited settings passed.
- Seven existing resource UI checks and nine tray lifecycle checks passed.
- Real read-only desktop probe: 281 local chats, 93 project labels after legacy fallback, sorted activity, verified desktop process and existing owner, recent user/assistant messages, a streamed patch with no revision gap. No model prompt sent.
- Native WPF chat view: real list and messages, empty-send guard, search clearing the target, per-chat draft restoration. Private live screenshot inspected; only a simulated screenshot is included in the repository.
- Real sending, cross-version compatibility and every approval/status variant remain user acceptance tests. Do not describe fake-transport acceptance as a completed real model turn.

# Preview verification — 13 October 2026

## 0.1.2 tray update

30 safety fixture groups, seven native UI checks and nine lifecycle/discovery checks passed on the self-contained build. Lifecycle checks closed the window to the tray, observed new/disabled/removed entries from an app-created disposable TOML file using the real five-second timer, verified pause/resume and reopening, then exited and checked icon disposal. No live integration configuration was changed. All copied network release payloads are SHA-256 verified before activation. No Windows startup entry is created.

## 0.1.1 logo update

GPT Image logo embedded in UI, window and executable; seven ICO resolutions exported. Extracted executable icon and native demo screenshot visually checked. Release build and the same 30 fixture groups plus seven UI checks passed again. All 412 ZIP payload files verified against their SHA-256 manifest. Integration controls are unchanged.

Version 0.1.0, Windows x64, .NET 10.0.8 self-contained runtime.

- Release build: zero warnings, zero errors.
- 30 safety fixture groups passed: 17 config groups and 13 process groups.
- Seven native WPF checks passed with simulated data: disabled entries retained; mutations blocked in demo; physical-memory percentage; selection under disabled/running filters; empty search; read-only config-state fidelity.
- Self-contained executable rendered demo and live views, exited with code 0, and left the live config file hash unchanged.
- Actual live sample distinguished disabled Hostinger processes from enabled Unity. Private resident RAM and private committed memory were reported separately. Native memory counters were sanity-checked against the executing process.
- Two source reviews completed: specification review, then independent quality/safety review. Findings on asynchronous settings state, filtered selection, stale indicator, percentage scaling, read-only state and recovery races were corrected and re-reviewed.
- Screenshots inspected after the blue/purple theme change. Public illustration uses labelled simulated data.

No live integration was disabled or stopped while building/testing this preview. The user's first Unity switch and subsequent Codex reload behavior remain user acceptance tests. No claims of cross-machine compatibility or comprehensive project/plugin inventory have been validated. Real usage varies as other Codex work starts and stops.

An external writer that atomically replaces the config at the same instant remains a concurrency boundary: the displaced bytes are retained, a conflict is reported and no automatic recovery replacement is attempted.
