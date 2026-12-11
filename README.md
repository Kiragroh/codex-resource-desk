# Resource Desk for Codex

<img src="src/ResourceDesk.App/Assets/logo.png" alt="Resource Desk logo" width="100" align="right" />

A native Windows companion for Codex resources and local chats: see memory use, control configured MCP integrations, and keep conversations organized by recent activity and project.

**0.2.8 — click the model name to switch (local preview).** Independent software; not affiliated with OpenAI. No remote telemetry, added background service, browser server, administrator prompt or automatic startup entry. Resource monitoring now requires the updated GPUqueue Monitor on this Windows account.

[Download the published resource-monitor preview (v0.1.2)](https://github.com/Kiragroh/codex-resource-desk/releases/tag/v0.1.2) · [Report an issue](https://github.com/Kiragroh/codex-resource-desk/issues) · [MIT license](LICENSE)

![Resource Desk showing physical memory, Codex private resident RAM, process counts and disabled Unity and Hostinger integrations](launch/02-app-screenshot.png)

*Actual app capture from one workstation, 13 October 2026. A point-in-time view, not a benchmark or a claim about typical Codex usage. The separate [demo screenshot](docs/images/demo.png) uses clearly labelled simulated data.*

## Run the portable app

Extract the entire Windows x64 ZIP into a folder, then open **ResourceDesk.exe**. Keep the bundled files together. The .NET runtime is included; no installation is needed. Closing the window hides it in the Windows notification area. Monitoring continues until you choose **Exit** from the tray menu.

Double-click the tray icon or choose **Open Resource Desk** to restore the window. The menu also offers **Refresh now** and **Pause/Resume monitoring**; hover to see the current Codex memory/process summary and live/paused/stale state. Windows may place the icon under its hidden-icons arrow. Reopening the app activates the existing instance for your Windows user/session. If it is already running, select a different config in Settings.

Start with `--tray` to keep the window hidden initially, `--paused` to start without resource requests, or `--no-tray` for exit-on-close behavior. These options add no Windows autostart. Monitoring is entirely local and does not call an AI model. Only an explicit chat Send requests agent work through Codex.

## Local chats (experimental preview)

Choose **CHATS** in the left rail. Search local chat titles, project names or folder paths, read recent messages, and use **Send message** or **Ctrl+Enter** in a ready chat. **Open in Codex** jumps to the same conversation in the official app. Your messages appear on the right in blue bubbles; Codex replies appear on the left, with purple-tinted progress updates. Text remains selectable and wraps within the conversation. Your existing chat settings stay in effect. Drafts survive switching chats during this Resource Desk session; they are not saved on disk.

Keep the official Codex app running. A dormant chat must be opened there once before Resource Desk can send to it. Approvals and structured questions stay in the official app. The tray icon has two counters: **bottom left, blue = working**; **bottom right, purple = newly finished and not yet viewed**. Opening a finished chat clears its unread finish badge. The tray menu can alternatively count all finishes since Resource Desk started. Badges show `9+` above nine; the tooltip shows exact counts. A finish means an observed transition from busy to ready, not a guarantee of task success. Counts cover the chats being monitored, not all historical chats. The menu lists active and unseen finished chats. The resource Pause button does not pause chat activity.

While a chat is working, **Queue** waits until it is ready and **Steer now** sends a correction into the current work. `Ctrl+Enter` queues during work; `Ctrl+Shift+Enter` steers. There is one waiting message per chat, shown above the composer with a **Remove** button. Removing returns it to an empty composer. Keep Resource Desk running: this outbox is local to the app session, not Codex's persistent queue. It pauses on connection/state/owner changes and never retries uncertain delivery. Exit warns before discarding queued messages. Queued sending and steering have fake-transport coverage; their first real use remains a user acceptance test.

**Activity at a glance:** working chats have a blue spinning ring; unseen finishes have a purple card, checkmark and **NEW** label. Ready chats are quiet, while requests for input have an attention icon. Recent-activity ordering stays unchanged. Windows' animation preference is respected, and hidden indicators stop animating.

**Change the model:** click the current **model name** or **Thinking** chip at the top of the chat. Its dropdown opens directly. Choose a model/thinking level and **Apply to chat**. Close discards unapplied changes. Resource Desk changes only this chat's model/effort for the next turn and verifies the saved values with Codex. Current work and **Steer now** retain the active model. The choices come from Codex's local model catalog (at most 24 hours old), with supported thinking levels for each model. Use **Reload** to discard unapplied choices and reread settings. If the catalog is unavailable, refresh model choices in Codex first. Archived chats and other providers are read-only. Remove a queued message before changing that chat's model, then queue it again. Settings conflicts and unconfirmed updates require Reload; there are no automatic retries or global configuration writes.

The selected chat shows its model, thinking effort and reported **Turbo / Fast** setting, with an elapsed timer while working. Hover over the chips for the source and limitations: turn settings take precedence over chat settings; missing or stale values stay unknown. This is the requested mode, not measured tokens per second or a guarantee of actual service tier. A live activity panel displays the current work type and the latest published thinking summary or progress update. Raw internal reasoning and command/tool output are not displayed. An unseen finish is cleared only when its fresh conversation is actually visible in the active window.

The search covers the complete local chat catalog, without the previous 500-entry cutoff. **Include archived** extends results to archived chats, clearly marked **Archived**. Multiple search words must all match somewhere in the title, project name or full folder path; slash direction and letter case do not matter. Each result shows its project and folder, with the complete path on hover. The result count and an empty-state hint explain the current scope. Archived chats can be opened in Codex for history/restoration; Resource Desk does not restore them or enable Send/Queue/Steer. **Search message text** optionally adds local saved user/Codex messages, with a short excerpt per match. It is off by default. Search runs once after typing stops; **Stop** cancels it and keeps matches already found, and **Refresh chats** runs it again. Archive scope applies to both searches. Each word must occur in the metadata and/or one message. Tools, private reasoning, normal ChatGPT and remote history are not searched. Missing histories and skipped oversized/malformed records are reported. No persistent full-text index or AI call is used. Normal ChatGPT and remote chats are excluded. Status monitoring covers 50 recent chats plus the selected chat and already-observed active chats. The catalog refreshes every 30 seconds and status is displayed every two seconds. Only the selected conversation retains its full received state; other chats retain small status records.

**Compatibility:** this is an experimental adapter to the running Windows desktop's internal follower protocol, not a stable public OpenAI API. It starts no additional Codex or MCP server. A missing owner, unsupported protocol or lost connection blocks sending. An uncertain send is never retried automatically; check the official app before trying again. Tested against desktop 26.1007.2314.0. Real catalog, messages and status were verified; sending was tested with a fake transport. The first real message is still a user acceptance test.

![Local chat view with clearly labelled simulated conversations](docs/images/chats-demo.png)

[Connection design and boundaries](docs/chat-design.md)

## Automatic discovery

Every five seconds, Resource Desk rereads the selected `config.toml` and GPUqueue's cached process snapshot, even while its window is hidden. GPUqueue performs the actual native Windows collection once every 15 seconds for both applications. Resource Desk no longer uses WMI or a separate process/memory inventory. Newly added global MCP entries appear automatically, disabled entries remain visible, and removed entries disappear. A search or the Running/Disabled filter can hide entries; choose **All** and clear Search to see them. **Pause** suspends automatic refresh. Project-level overrides and plugin-managed entries outside that config are not comprehensively discovered. No automatic configuration change or process termination runs in the background.

The fixed `127.0.0.1:11437/v1/resource-snapshot` endpoint requires the current account's GPUqueue control token. Command lines and executable paths are transferred only through this authenticated endpoint, kept in memory, and excluded from public monitoring/history. Snapshots older than 45 seconds are refused. When GPUqueue is paused or unavailable, the UI says **Waiting for GPUqueue** and disables process controls; no fallback polling or automatic service start occurs. The initial identity cache warms in bounded batches, with incomplete attribution labelled. Unreadable identities are retried at most every five minutes. Configuration and chat features retain their existing local behavior.

The English interface uses blue `#008AC9` with purple `#8064A2` accents. It opens in read-only monitoring mode: configuration edits and process termination require your explicit interaction.

## Your first test

1. Select a configured local MCP integration you want to pause. Check its process count and private resident RAM in the inspector.
2. Switch it off. The confirmation offers **Also stop … verified processes now**. Stopping disconnects that integration from active chats.
3. Check that its configuration reads **Disabled** and whether its process count reaches zero.
4. To restore it, switch it on. This changes configuration; Codex starts the server on a subsequent connection. Existing Codex hosts may retain old settings. A new chat or a Codex restart after ongoing work finishes may be needed.

Disabled integrations remain listed, including Hostinger. Configured Hostinger entries are grouped into one switch. **Disabled · processes still running** is a meaningful state: turning off configuration and terminating an existing process are different actions. **Stop this integration** does only the latter; an enabled or stale host can start it again. Resource Desk does not run a kill loop.

## Reading the dashboard

- **System memory:** total physical RAM, used and available. Hover for system commit and kernel pools.
- **Codex resident RAM:** private resident pages in the verified Codex process tree. Shared pages are excluded, so this is a conservative attributable amount, not all physical memory touched by Codex.
- **Committed:** private committed bytes, which can include paged-out memory. Do not add this number to resident RAM.
- **Processes:** verified Codex roots and descendants, assigned to exactly one group. The inspector shows PID, age and private RAM.
- **Breakdown:** hover for RAM and count; click a segment or legend entry to select its group.
- **Pause:** freezes automatic five-second reads, not Codex or any integration. Refresh reads the central cache; it does not trigger a system scan.

Configured integrations appear first, then protected/shared helpers. Many processes can be legitimate: independent Codex sessions may each have their own MCP connection, runtime, proxy or browser. Multiplicity alone does not prove a memory leak or that a project is unused.

## Configuration and safeguards

By default the app reads `config.toml` under `CODEX_HOME`, or `%USERPROFILE%\.codex`. **Settings** selects another file. Only explicit global `[mcp_servers.name]` sections with supported local configurations are editable. Unsupported TOML layouts are refused rather than rewritten. Remote, protected, ambiguous and built-in helpers are read-only in this preview.

Every switch preserves comments and unrelated settings, validates TOML and semantic changes, checks the displayed file version, and creates an adjacent `.resourcedesk.*.bak` backup. **Undo last switch** works within this app session only while both current config and backup still match. It does not restart processes. Backups may contain credentials: keep them private.

Writes by cooperating Resource Desk instances are serialized. External atomic writers cannot be locked out completely: if one races replacement, its displaced bytes are retained in the backup and a conflict is reported. Reconcile the backup before editing again. No automatic recovery overwrites another version.

Stopping rechecks the live configuration and selected group against a fresh central snapshot. Before termination it additionally verifies the selected process and its Codex ancestry using native Windows handles, exact creation times and executable identities. These targeted checks occur only on an explicit stop action. Termination binds to the exact checked handle. Uncertain processes remain running. Core, Node REPL, shared browser helpers and unattributed work cannot be stopped here.

## Preview boundaries

- Windows x64 only; tested on the author's Windows machine. The executable is unsigned.
- Global MCP configuration only. Project overrides, plugins, managed policy and remote-machine resources are not comprehensively inventoried or controlled.
- Codex detection currently recognizes the standard Windows OpenAI Codex install locations. Other layouts and orphaned/reparented helpers can be omitted. Unknown descendants remain in **Other Codex work**, read-only.
- No CPU/GPU profiler, process suspension, Windows startup manager, budget enforcement or automatic idle shutdown in this version.
- A saved switch is not proof that every already-running Codex host has reloaded it. The live count remains the check.
- Automated verification uses temporary configs and synthetic process trees. Startup and live sampling have been exercised. Current workstation snapshots show Unity and Hostinger disabled with zero attributed processes; this is not a cross-machine lifecycle guarantee.

## Privacy

Monitoring stays local. Command lines and executable paths are read in memory to identify processes; they are not displayed or included in snapshot exports. Exports contain integration names and aggregate measurements, with no credentials, paths, command lines, hostnames or document titles. Review names before sharing. The app uses a local named pipe for desktop chat integration and does not start an agent server. Sending a message explicitly asks the existing Codex app to process it using that chat’s account, tools and settings. Chat titles, project names and recent messages are visible in the chat UI and tray; keep screenshots private unless reviewed. No chat content is added to resource exports.

## Build and verify

Requires .NET 10 SDK on Windows for building, not for running the portable package.

```powershell
dotnet run --project tests/ResourceDesk.Tests -c Release
dotnet run --project tests/ResourceDesk.Tests -c Release -- --sample
dotnet build src/ResourceDesk.App/ResourceDesk.App.csproj -c Release
dotnet publish src/ResourceDesk.App/ResourceDesk.App.csproj -c Release -r win-x64 --self-contained true -o artifacts/ResourceDesk-0.2.0-win-x64
```

## Sessions and Free RAM (0.3.0)

**Sessions** finds where a topic was discussed across local Claude Code sessions and Codex chats (title,
folder, recap, optionally message text). **Free RAM…** stops idle Claude sessions (they reopen when selected),
orphaned MCP helpers, Codex leftovers and windowless Explorer processes after showing the plan. Details and
safety rules: `docs/release-v0.3.0.md`. Checks: `--sessions-check "<query>" [--message-text]` and
`--ram-preview <png>` (plan only, never stops anything).

The fixture suite covers TOML round trips, comments and quoted keys, protected entries, stale versions, backup tampering, process ancestry, PID reuse, ambiguous attribution and stop authorization. `--sample` reads the live machine without modifying integrations. App options: `--demo` for clearly labelled simulated read-only data; `--config <path>` to choose a config; `--screenshot <png>` to render the app's own window and exit; `--chats` to open the chat view. `--demo --ui-check --screenshot <png>` checks the resource view; `--chat-check --chats --screenshot <private-png>` checks the real local chat UI read-only. Screenshots of real chats may contain private content. `dotnet run --project tests/ResourceDesk.Tests -c Release -- --chat-probe` verifies a live read-only desktop connection.

Feedback and reproducible bug reports are welcome. Review snapshots before posting them; never attach your raw Codex configuration or its backups.
