# bug0796-tests — G2 units + G1 stand for the WebSocketOsEngine cancel teardown fix

Branch-only test payload for `test/0796` (cut from `fix/bug-0796` @ 96b77594).
Never merged into `fix/bug-0796` or the PR. Per test-stand plan plan-20261204-001 (partial verdict).

Units (`--unit U8|U4|U5|U6|S1a1|S1a2|S1b|S1c --expect fixed|unfixed`), exit 0 = phase behaved as expected:

- U8 — regular Connect, `CloseAsync()` from the OnOpen handler (shared `_cts` cancel). A/B pair:
  base RED (ReadyState=Open in the lie window, wire zombie live=1), fix GREEN (close frame, live=0 <=6s, ReadyState=Closed).
- U4 — fix-only race stress N=50: concurrent `Close()` vs `CloseCancelledClient`, peer delays the close-handshake answer.
  No hang (watchdog 90s), teardown <=6s per iteration, ReadyState=Closed, 0 unobserved.
- U5 — fix-only contract: OnClose=0 on the cancel branch and on the OnOpen-throw branch; OnError payload carries the original exception.
- U6 — fix-only: fire-and-forget `ConnectAsync()` + immediate `CloseAsync()`; after 6s ReadyState=Closed, 0 unobserved.
- S1 — non-responsive TCP peer boundary (closeCts 5s then unconditional Abort): S1a1 Close-trigger bounded <=6.5s;
  S1a2 single-helper expiry ~5s; S1b peer RSTs instead of answering; S1c answer at 4s.
  Live socket count (`GetActiveTcpConnections`) returns to baseline; base shows the zombie in the same counter.

Driver: `run-0796-g2.ps1 -Rev <engine rev> -Expect fixed|unfixed -Cases ...` — builds OsEngine in a detached
worktree, vendor/sha gates, harness against that dll, runs cases, logs EXITCODE per case.
