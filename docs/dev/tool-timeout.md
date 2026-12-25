# Tool timeout

Who limits how long a tool may run, which number reaches which layer, and why the client must wait
longer than the host kills.

Owner of this topic: any change to `CommonOptions.ToolTimeoutMs`, to the `timeoutMs` payload field,
to `ToolTimeout`, or to a `ProcessExecutor` limit belongs here in the SAME change.

## The three clocks

Three independent clocks bound one tool call, and only two of them are visible to the user:

| Clock | Where | What it bounds |
|-------|-------|----------------|
| **Client** | `VsBridge.SendRequestAsync` | how long the UI waits for the host's answer |
| **Host** | `ToolExecutor` → `ProcessExecutor` | when the process tree is killed |
| **Process** | `Task.Delay` / `spawnSync({ timeout })` | the actual OS-level kill |

Before this design only the client clock was driven by `CommonOptions.ToolTimeoutMs`
(`SettingsDialog` slider). The other two were the literal `120_000` in
`InvAit/Agent/ToolExecutor.cs` and `VsCode/src/toolHandlers/bash.ts`. The setting was therefore not
a limit at all — it was a waiting time, and it disagreed with the real limit in BOTH directions:

| Setting | What happened |
|---------|---------------|
| `< 120 s` | the client gave up first: the user saw a timeout, the command kept running, and its output was read by nobody |
| `> 120 s` | the host killed the command on the second minute: long builds/tests failed although the user allowed more |

## Ownership

| Layer | File | Rule |
|-------|------|------|
| One rule, one place | `Shared/Contracts/ToolTimeout.cs` | `Resolve(requested, fallback)` and `ClientWait(setting, hostExtra, fallback)` |
| UI setting | `UIBlazor/Options/CommonOptions.cs` | `ToolTimeoutMs`, default `ToolTimeout.DefaultCommandMs` |
| Payload — command tools | `UIBlazor/Agents/BuiltInAgent.cs` (`WithToolTimeout`) | `bash`, `git_status`, `git_log` args get `timeoutMs` from the setting |
| Payload — MCP | `UIBlazor/Services/Settings/ToolManager.cs` | the same setting is written into the `mcp__{server}__{tool}` args |
| Client wait | `UIBlazor/VS/VsBridge.cs` (`ComputeWait`) | host chain + `ToolTimeout.ClientGraceMs`, MCP also `+ McpHostGraceMs` |
| VS host | `InvAit/Agent/ToolExecutor.cs` | reads `timeoutMs`, hands it to `ProcessExecutor`; the git tools forward it |
| Process | `ToolCore/ProcessExecutor.cs` | normalizes, then `Task.Delay(timeoutMs)` |
| VS Code host — command | `VsCode/src/toolHandlers/bash.ts` | reads `timeoutMs`, `spawnSync({ timeout })`; `git_status`/`git_log`/`git_diff` forward it |
| VS Code host — rule | `VsCode/src/toolHandlers/timeout.ts` | the Node copy of `Resolve`, shared by bash and MCP so a fix cannot land in one channel only |
| VS Code host — MCP | `VsCode/src/toolDispatcher.ts` (`resolveMcpTimeoutMs`) | the same channel rule, MCP fallback 600 s |

Both hosts receive the value from ONE place — the UI setting — so the defaults below describe only
what a tool falls back to when the field is missing, i.e. when the host is called directly:

| Tool | Fallback | Why this number |
|------|----------|-----------------|
| `bash` | `DefaultCommandMs` = 120 s | an interactive shell command; two minutes is already generous |
| MCP `call_tool` | `DefaultMcpCallMs` = 600 s | a direct MCP call may be a heavy remote operation (indexing, search), so its unguarded default is the largest. In the product the field is always present, so the effective MCP limit is the setting — also 120 s by default |
| `ProcessExecutor.ExecuteAsync` | `DefaultExecuteMs` = 30 s | direct executable run, not a user command |

## The channel rule

`timeoutMs` is the SAME field in both channels, so it must mean the same thing in both hosts:

> **Absent or non-positive → the tool default.** Never "no limit", never "kill instantly".

- `ToolTimeout.Resolve` implements it for C#.
- `resolveTimeoutMs` in `VsCode/src/toolHandlers/timeout.ts` mirrors it by hand — the Node host shares
  no code with the C# one, so the constant and the rule are duplicated there with a comment pointing
  at `ToolTimeout`. Both Node entry points (`bash.ts` and the MCP arm of `toolDispatcher.ts`) import
  that ONE function; keeping two copies was how a fix would have reached a single channel.
- The trap that forced the rule: `Task.Delay(0)` fires immediately (the process dies before it prints
  anything), while `spawnSync({ timeout: 0 })` REMOVES the limit. The same `0` meant opposite things
  on the two hosts, and neither was "use the default".

Several numeric edges are traps on the Node side and are handled in that same helper. The
out-of-range ones are resolved the SAME way as the C# host does it — by falling back to the tool
default, not by clamping: clamping would give the same payload two different limits and resurrect
the drift this design kills.

| Edge | What happens without the guard | Resolution |
|------|--------------------------------|------------|
| `> 2^31-1` | `int.TryParse` fails in C#; in Node `setTimeout` stores the delay as a 32-bit int, so the timer fires after a few milliseconds while the message claims a huge limit — an instant kill | fall back to the tool default on BOTH hosts |
| `> 2^53` (e.g. `1e21`) | not exactly representable, `spawnSync` throws `RangeError` | fall back to the tool default (`Number.isSafeInteger`) |
| `< 1000` on the MCP channel | the registry rewrites it to 1 s, so the limit differs from the one the client and the model were told about | `Math.max(1_000, …)` — the registry's own floor |
| `+45000` / `" 45000 "` | accepted by `int.TryParse` | accepted |
| `"30s"`, `"2 minutes"`, `"4.5"` | `parseInt` invents 30 / 2 / 4 ms out of prose | rejected, tool default |

`ClientGraceMs` = 30 s is the second half of the rule: **the client waits longer than the WHOLE
host chain**, not longer than its last link.

```
bash:  client = setting            + ClientGrace
MCP:   client = setting + McpHost  + ClientGrace
```

Killing the process tree, draining the remaining stdout/stderr and the WebView2 round trip all take
time, so a client that waits exactly `setting` regularly wins the race and replaces the host's honest
`Command timed out after N ms` with its own `Transport failure: Request timed out`. The model then
believes the tool never ran.

The MCP channel needs the extra `McpHostGraceMs` because its host chain is longer: `ToolExecutor`
waits `timeoutMs + McpHostGraceMs` for the McpHost process, which owns the MCP server. Giving the MCP
request only the bash client wait would not fix the race — it would just move it into that channel.

`McpHostGraceMs` therefore appears in TWO clocks, and that is deliberate: the host spends it waiting
for McpHost to report the timeout, and the client spends it waiting for the host. Collapsing the two
would put the client back on the losing side of the race.

The sum is calculated in `long` and saturated at `int.MaxValue`. In `int` a setting near the maximum
overflowed into a NEGATIVE `TimeSpan`, and `CancellationTokenSource` rejects a negative delay with
`ArgumentOutOfRangeException` — every tool call would throw. The setting is loaded from
localStorage, not from the slider, so its range is not guaranteed by the markup.

## Why the setting is injected in the tool delegate

`BuiltInAgent` copies the model's arguments into a new dictionary and sets `timeoutMs` AFTER the copy,
so a `timeoutMs` that leaked out of the model's own arguments is overwritten: the timeout is the
user's decision, not the model's.

The injection lives in the `ExecuteAsync` delegate because that string exists only until the request
is sent. Mutating `ToolCall.Function.Arguments` instead would put the field into the transcript —
`ConversationSession.BuildWire` sends the call arguments back to the model — and into the rendered
tool-call block, where `timeoutMs` would appear as something the model wrote.

## What the model sees

A killed command is a normal failed tool result: `Success = false` with
`Command timed out after {timeoutMs}ms.` appended to the output (the number printed is the limit that
actually fired — a constant there would lie about the cause). It is NOT a transport error: the domain
refusal stays a result, per the MCP `CallToolResult { content, isError }` shape the bridge follows.

Both hosts keep the partial output, because the log of a long build is the most expensive thing to
lose: the VS host returns stdout+stderr plus the note, the Node host joins stdout, stderr and the note
and skips the empty ones. Only the note is guaranteed to be there.

On the Node host the note is NOT the only way a command can be killed, and conflating the two lies
about the reason exactly as the old constant did:

| `error.code` | Reported |
|--------------|----------|
| `ETIMEDOUT` | `Command timed out after N ms.` |
| `ENOBUFS` | output exceeded the buffer, killed — NOT a timeout |

The old check was `signal === 'SIGTERM'`, and an output overflow ALSO arrives with `SIGTERM`; only
the code differs. Classifying on the signal alone told the model a too-verbose command had timed out.

## The badge is display only

`ToolTimeoutBadge` reads the same setting, but it is NOT a limit: it draws a countdown from
`ExecutionStartedAtUtc` and shows the measured duration when the call finishes. A non-positive
setting hides the running countdown there — while the command itself still gets the tool default
(`ToolTimeout.Resolve`). Two different questions, two different answers on purpose: the badge answers
"how much longer may this take", the limit answers "when do we kill it".

Both stamps ride the one `ToolCall.Changed` notification, which the owning `ToolCallBlock` subscribes
to as well: the clock is written outside the render cascade, and so is the result itself — a call that
finished while a sibling still waited for approval repainted only its badge and kept its block on the
progress line until the batch ended (see
[render-performance.md](render-performance.md#message-level-notification-not-a-parent-re-render)).

The one call that does not use `CommonOptions.ToolTimeoutMs` is `delegate_task`:
`ToolCallBlock.BadgeTimeoutMs` passes `MaxExecutionTimePerSubAgent` instead, because the branch has
its own limit and the tool timeout of the delegating call would describe a clock nobody enforces. That
value produces no countdown anywhere — the progress line is not rendered for this tool, and the result
header only reports the measured duration — so a branch's remaining time is the
`SubAgentTimeBadge` in the branch header, not a tool badge. The m:ss digits of both come from
`Utils/ClockText` ([render-performance.md](render-performance.md#the-two-shared-clocks-and-the-three-badges-built-on-them)).

## Accepted limitation

If the client's own wait expires (transport dead, JS bridge broken), the host's `ProcessExecutor`
keeps the process alive: the request is already forgotten on the UI side, and nothing cancels it —
`ProcessExecutor` runs in `InvAit` with no per-call token from the UI. A field in the payload cannot
fix that; it needs per-call cancellation (`todo.md`, the "Отмена тулзы в бейдже таймаута" item),
which is why that item is a prerequisite for a real cancel button, not a UI task.

## Killing the tree without addressing it by PID

A timeout or a cancellation must kill the WHOLE tree the command spawned. Addressing that tree by
number is unsafe in two ways, and both were real:

| Trap | What happened |
|------|---------------|
| The tree is walked by a SNAPSHOT of parent ids | a grandchild whose intermediate parent already exited is unreachable — the walk starts from the shell's PID and the link is gone — so it outlived the timeout |
| The number may be REUSED | `taskkill /T /F /PID` / `pkill -9 -P` after the process exited can hit an unrelated tree |

The two platforms answer this differently:

| Platform | Mechanism | Why not the alternative |
|----------|-----------|-------------------------|
| Windows | Job Object (`ToolCore/ProcessJob.cs`): `CreateJobObject` + `AssignProcessToJobObject` right after `Start()`, `TerminateJobObject` on timeout | the kernel holds process HANDLES, so PID reuse is impossible and an orphaned grandchild stays in the job |
| Unix | the shell is launched through `setsid -w`, so it becomes the LEADER OF ITS OWN GROUP; `kill -9 -PID` then addresses exactly that tree | without `setsid` the group is inherited from the host, so `kill -9 -PID` either does nothing or hits the wrong group; `pkill -P` after the parent exited finds nobody or somebody else's children |

`setsid -w` is what makes the group kill safe: `-w` keeps the wrapper alive until the shell exits,
so the PID we track IS the group leader. Without `-w` the wrapper forks and exits, and the PID we
watch would belong to a process that is already gone.

Two independent guards stand between us and a group kill of the wrong tree:

| Guard | What it rules out |
|-------|-------------------|
| the "own group" fact is a PARAMETER from the launch site, not probed with `ps` | without `setsid` the shell's PID can coincidentally equal the host's PGID, and a probe would answer "leader", authorising a kill of the host |
| `IsOwnGroupLeader` reads `/proc/{pid}/stat` and requires `pgrp == pid` | `setsid` FORKS when it is already a group leader, so the PID we watch would be the parent of the group leader and `kill -9 -PID` would address the HOST's group |

The `/proc` probe is the second guard, not a replacement for the first: the parameter says "we asked
for our own group", the probe says "the kernel agrees this PID leads it". Where `/proc` does not
exist (macOS) the probe answers "not a leader" and the group kill is never used — the `pgrep -P`
fallback below takes over instead.

When `setsid` is unavailable, the code falls back to a top-down `pgrep -P` walk while the parent is
still alive — which cannot reach an orphaned grandchild, and that is the accepted cost of that
fallback. The walk has ONE budget for the whole tree (`DescendantWalkBudgetMs`), not a timeout per
node: a hung `pgrep` over an N-node tree would otherwise stretch the timeout path by 6·N seconds and
eat the client grace. If `pgrep` is missing too (minimal images), only the direct child is killed and a WARNING
names the reason: a silent fallback would look like the tree was handled.

The job is LOCAL to one call. A shared job would make one timed-out call kill its siblings: a batch
of three bash calls would lose two.

`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` is deliberately NOT set: closing the handle also happens on a
normal exit, and a background process the user started on purpose (`npm run dev &`) must not die with
the shell. Killing happens ONLY on timeout or cancellation.

When the job cannot be assigned (nested jobs are refused, no rights), the code falls back to
`taskkill /T /F /PID` and logs a WARNING — a silent fallback would look like the tree was handled.
After a kill the process is checked once more; a survivor is logged with its PID, so a leak stops
being invisible.

Known window on Windows: `AssignProcessToJobObject` enrols the process itself, not the descendants
it already created, so a grandchild forked between `Start()` and the assignment stays outside the
job. Closing that needs `CREATE_SUSPENDED` + assign + resume, which `Process.Start` does not offer.

## The pipes are drained, and stdin is closed

Two defects made a healthy command look like a timeout:

| Defect | What happened |
|--------|---------------|
| The reader stopped at the output limit | the child blocked in `write()` on a full pipe and never exited, `Exited` never fired, and the call waited out the whole timeout — reporting `Command timed out` about a command that was fine |
| stdin was inherited from the host | a command reading stdin (`cat` with no arguments, `read`, `ssh`) blocked forever, and no timeout can tell that from work |

So `ReadStreamLimitedAsync` limits the BUFFER, not the read loop: past the limit the excess is drained
and dropped. The drain is bounded ONLY after the process exits (`PostExitDrainGraceMs`): while the
command is still running it may be as slow as it likes, but a background process that inherited
stdout (`npm run dev &`) keeps the pipe open forever, and an unbounded drain would hang the call and
replace the whole output with `[Stream reading timed out]`. The bound races the READ itself, not a
check after it — a background process that stays silent never completes a read at all.

The bound applies to BOTH paths, truncated and not: a small output behind a background pipe holder
lost the whole text to `[Stream reading timed out]` just as a large one did.

`RedirectStandardInput` is on and stdin is closed right after `Start()`, which is
the same principle as `NonInteractiveEnv` (`TERM=dumb`, `GIT_TERMINAL_PROMPT=0`): interactivity is
impossible in this channel, and silently waiting for input is not an answer.

## The Node host still kills only the direct child

`spawnSync` returns only after the child has exited, so by the time `ETIMEDOUT` is reported the PID
is already dead and reusable — `taskkill /T /F /PID` on it answers "not found" and `pgrep -P` finds
nothing. Killing the tree there needs an async `spawn` with `detached: true` and a group kill, which
changes `dispatchTool` from sync to async and touches every caller and test. That is a separate
change, not a timeout knob; until then the divergence is real and documented here rather than
pretended away.

## Test seams

- `ToolCore.Tests/ProcessExecutorTests`: `timeoutMs: 0` still succeeds (fallback, not instant kill);
  the timeout message prints the effective limit; a verbose command past `outputLimit` completes
  instead of hanging (the volume must exceed the pipe capacity, or the test passes on the old
  reader too); a command reading stdin returns — and the REDIRECT ITSELF is asserted directly on
  `ProcessExecutor.CreateStartInfo`, because the behavioural half passes on the buggy code (the test
  runner's own stdin is already closed, so the reader gets EOF without any redirection); a background
  process holding the pipe does not hang
  the call — both with a truncated and with a SMALL output, and `Error` is checked too (it used to be
  replaced by the stub as well); a grandchild is dead after the timeout (a BASELINE check only — the
  intermediate parent is alive there, so `taskkill /T` handles it too and the test passes on the old
  code), and an ORPHANED grandchild (whose intermediate parent already exited) is dead as well — that
  one is the real proof that the tree is addressed by job handle and not by PID; a deliberately
  backgrounded process survives a normal exit. `IsGroupLeaderStat` is tested as a pure function
  (the `comm` field may contain spaces and parens, so the parse must start at the LAST `)` — a
  naive split misreads `pgrp` and would authorise a group kill of the host).
- `UIBlazor.Tests/VS/VsBridgeTests`: `ComputeWait` is strictly greater than the setting (and than the
  whole MCP chain), falls back on a non-positive one, and saturates instead of overflowing into a
  negative wait on a value near `int.MaxValue` — no waiting, so no flakiness.
- `UIBlazor.Tests/Agents/BuiltInAgentTests`: the setting rides in the payload and overrides the value
  the model supplied.
- `ToolTimeoutBadgeTests`: the clock is stamped on the model, not in the render cascade; the badge
  appears, switches to the measured duration and stops ticking without any parent render.
- `ToolCallBlockTests`: the same raise repaints the BLOCK — `ResultAssignedMidBatch_RepaintsWithoutParentCascade`
  (a call that finishes while a sibling waits) and `ResultAssignedWithoutClockStamp_RepaintsToo`
  (the "can't execute" result, which carries no stamp at all).
- `VsCode/src/test/toolHandlers/bash.test.ts`: `timeoutMs` reaches `spawnSync`, falls back on a
  missing, non-positive, prose or unrepresentable value, is clamped to the timer range, the message
  reports the effective number, the partial output survives the kill, an `ENOBUFS` overflow is not
  called a timeout, and all three git tools forward the field.
- `VsCode/src/test/toolDispatcher.test.ts`: the MCP channel forwards `timeoutMs`, applies the same
  non-positive fallback and the same range/floor clamps.
- `UIBlazor.Tests/Services/Settings/ToolManagerMcpTests`: the setting rides in the MCP args as well.
