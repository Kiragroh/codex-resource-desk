# 0.2.6 — shared GPUqueue resource monitor

Repeated WMI identity queries in Resource Desk could retry unreadable processes
every five seconds. Resource Desk now consumes GPUqueue's authenticated cached
native inventory. There is one collection every 15 seconds; reading the snapshot
does not trigger a scan. The System.Management dependency is removed.

The UI identifies GPUqueue as its resource source and reports unavailable/stale
central data explicitly. There is no local monitoring fallback or service start.
Private resident, working-set and committed RAM retain their distinct meanings.
Exact process birth timestamps survive serialization without floating-point loss.
Explicit stop actions verify live target/ancestor identities with native handles.

`--paused` starts without any resource requests. The local desktop shortcut uses
this option to preserve the user's monitoring pause during this update. The
previous running instance remains untouched so chat drafts/outbox state survive;
exit it through its tray menu and reopen the shortcut to use 0.2.6.

Validation on 26 October 2026:

- 107 Resource Desk fixture groups passed, including 17 central protocol and
  ancestry checks; no real integrations were stopped or modified.
- 20 GPUqueue collector/API/history tests passed, including authentication,
  stale data, private-field isolation, identity backoff and PID reuse.
- Seven native demo UI checks passed. The installed paused-start check passed
  with zero resource requests, and the build contains no System.Management.dll.
- A bounded six-snapshot native interoperability check parsed 2,485 processes
  in Resource Desk, attributed 643 Codex processes, and preserved private RAM
  semantics. Cached collection took approximately 158 ms in that snapshot.
  This is a point-in-time diagnostic, not a long-running CPU/WMI benchmark.
- GPUqueue Supervisor/Monitor stayed disabled/stopped and the disabled Tray task
  retained its existing running window. No background monitoring was resumed.

The new package is installed locally for this account. The shared network
release pointer and public GitHub release have not been changed.
