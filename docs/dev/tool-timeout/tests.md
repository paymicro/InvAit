# Test seams

- `ToolCore.Tests/ProcessExecutorTests`: `timeoutMs: 0` still succeeds (fallback, not instant kill); the
  timeout message prints the effective limit; a verbose command past `outputLimit` completes instead of
  hanging (the volume must exceed the pipe capacity, or the test passes on the old reader too); a command
  reading stdin returns — and the REDIRECT ITSELF is asserted on `ProcessExecutor.CreateStartInfo`, since
  the behavioural half passes on the buggy code (the runner's own stdin is already closed, so the reader
  gets EOF without redirection); a background process holding the pipe does not hang the call — truncated
  AND with a SMALL output, `Error` checked too (it used to be replaced by the stub as well); a grandchild
  is dead after the timeout (a BASELINE check only — the intermediate parent is alive, so `taskkill /T`
  handles it too, and the test passes on the old code), and an ORPHANED grandchild too — the real proof the
  tree is addressed by job handle, not PID; a deliberately backgrounded process survives a normal exit.
  `IsGroupLeaderStat` is a pure function (the `comm` field may contain spaces and parens, so the parse must
  start at the LAST `)` — a naive split misreads `pgrp` and would authorise a group kill of the host).
- `UIBlazor.Tests/VS/VsBridgeTests`: `ComputeWait` is strictly greater than the setting (and the whole MCP
  chain), falls back on a non-positive one, and saturates instead of overflowing into a negative wait near
  `int.MaxValue` — no waiting, no flakiness.
- `UIBlazor.Tests/Agents/BuiltInAgentTests`: the setting rides in the payload and overrides the model's.
- `ToolTimeoutBadgeTests`: the clock is stamped on the model, not in the render cascade; the badge appears,
  switches to the measured duration and stops ticking without any parent render.
- `ToolCallBlockTests`: the same raise repaints the BLOCK — `ResultAssignedMidBatch_RepaintsWithoutParentCascade`
  (a call finishing while a sibling waits) and `ResultAssignedWithoutClockStamp_RepaintsToo` (the "can't
  execute" result, which carries no stamp).
- `VsCode/src/test/toolHandlers/bash.test.ts`: `timeoutMs` reaches `spawnSync`, falls back on a missing,
  non-positive, prose or unrepresentable value, is clamped to the timer range, the message reports the
  effective number, the partial output survives the kill, an `ENOBUFS` overflow is not called a timeout,
  and all three git tools forward it.
- `VsCode/src/test/toolDispatcher.test.ts`: the MCP channel forwards `timeoutMs`, applies the same
  non-positive fallback and the same range/floor clamps.
- `UIBlazor.Tests/Services/Settings/ToolManagerMcpTests`: the setting rides in the MCP args as well.
