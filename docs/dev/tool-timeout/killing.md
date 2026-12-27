# Killing the tree without addressing it by PID

A timeout or cancellation must kill the WHOLE tree; addressing it by number is unsafe in two ways, and
both were real:

| Trap | What happened |
|------|---------------|
| The tree is walked by a SNAPSHOT of parent ids | a grandchild whose intermediate parent already exited is unreachable — the walk starts from the shell's PID and the link is gone — so it outlived the timeout |
| The number may be REUSED | `taskkill /T /F /PID` / `pkill -9 -P` after the process exited can hit an unrelated tree |

Per platform:

| Platform | Mechanism | Why not the alternative |
|----------|-----------|-------------------------|
| Windows | Job Object (`ToolCore/ProcessJob.cs`): `CreateJobObject` + `AssignProcessToJobObject` right after `Start()`, `TerminateJobObject` on timeout | the kernel holds process HANDLES, so PID reuse is impossible and an orphaned grandchild stays in the job |
| Unix | the shell is launched through `setsid -w`, so it becomes the LEADER OF ITS OWN GROUP; `kill -9 -PID` then addresses exactly that tree | without `setsid` the group is inherited from the host, so `kill -9 -PID` either does nothing or hits the wrong group; `pkill -P` after the parent exited finds nobody or somebody else's children |

`-w` keeps the wrapper alive until the shell exits, so the tracked PID IS the group leader; without it the
wrapper forks, exits, and that PID is gone.

Two guards prevent a group kill of the wrong tree:

| Guard | What it rules out |
|-------|-------------------|
| the "own group" fact is a PARAMETER from the launch site, not probed with `ps` | without `setsid` the shell's PID can coincidentally equal the host's PGID, and a probe would answer "leader", authorising a kill of the host |
| `IsOwnGroupLeader` reads `/proc/{pid}/stat` and requires `pgrp == pid` | `setsid` FORKS when it is already a group leader, so the PID we watch would be the parent of the group leader and `kill -9 -PID` would address the HOST's group |

The `/proc` probe is the second guard, not a replacement: the parameter says "we asked for our own group",
the probe "the kernel agrees this PID leads it". Absent `/proc` (macOS) answers "not a leader" — no group
kill, `pgrep -P` takes over.

Without `setsid` the fallback is a top-down `pgrep -P` walk while the parent is alive; it cannot reach an
orphaned grandchild — the accepted cost. ONE budget covers the whole tree (`DescendantWalkBudgetMs`), not a
timeout per node: a hung `pgrep` over N nodes would stretch the timeout path by 6·N seconds and eat the
client grace. Missing `pgrep` too (minimal images): only the direct child dies, with a WARNING naming the
reason — a silent fallback would look handled.

The job is LOCAL to one call — a shared one would make a timed-out call kill its siblings: a batch of
three bash calls would lose two. `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` is deliberately NOT set: the handle
also closes on a normal exit, and a background process started on purpose (`npm run dev &`) must not die
with the shell. Killing happens ONLY on timeout or cancellation.

When the job cannot be assigned (nested jobs refused, no rights) the fallback is `taskkill /T /F /PID`
with a WARNING for the same reason. After a kill the process is checked once more; a survivor is logged
with its PID, so a leak stops being invisible.

Known window on Windows: `AssignProcessToJobObject` enrols the process itself, not descendants it already
created, so a grandchild forked between `Start()` and the assignment stays outside the job; closing that
needs `CREATE_SUSPENDED` + assign + resume, which `Process.Start` does not offer.

## The pipes are drained, and stdin is closed

Two defects made a healthy command look like a timeout:

| Defect | What happened |
|--------|---------------|
| The reader stopped at the output limit | the child blocked in `write()` on a full pipe and never exited, `Exited` never fired, and the call waited out the whole timeout — reporting `Command timed out` about a command that was fine |
| stdin was inherited from the host | a command reading stdin (`cat` with no arguments, `read`, `ssh`) blocked forever, and no timeout can tell that from work |

So `ReadStreamLimitedAsync` limits the BUFFER, not the read loop: past the limit the excess is drained and
dropped. The drain is bounded ONLY after the process exits (`PostExitDrainGraceMs`) — a background process
that inherited stdout (`npm run dev &`) keeps the pipe open forever, and an unbounded drain would hang the
call, replacing the whole output with `[Stream reading timed out]`. The bound races the READ itself, not a
check after it (a silent background process never completes a read), and covers BOTH paths: a small output
behind a background pipe holder lost the whole text too.

`RedirectStandardInput` is on and stdin is closed right after `Start()`, the same principle as
`NonInteractiveEnv` (`TERM=dumb`, `GIT_TERMINAL_PROMPT=0`): interactivity is impossible here, and waiting
for input is no answer.

## The Node host still kills only the direct child

`spawnSync` returns only after the child has exited, so when `ETIMEDOUT` is reported the PID is already
dead and reusable — `taskkill /T /F /PID` on it answers "not found" and `pgrep -P` finds nothing. Killing
the tree there needs an async `spawn` with `detached: true` and a group kill, which changes `dispatchTool`
from sync to async and touches every caller and test — a separate change, not a timeout knob. Until then
the divergence is documented here, not pretended away.
