# What the model sees

A killed command is a normal failed tool result: `Success = false` with
`Command timed out after {timeoutMs}ms.` appended — the number printed is the limit that actually fired;
a constant there would lie about the cause. NOT a transport error: the domain refusal stays a result, per
the MCP `CallToolResult { content, isError }` shape the bridge follows.

Both hosts keep the partial output (a long build's log is the costliest thing to lose): the VS host
returns stdout+stderr plus the note; the Node host joins stdout, stderr and the note, skipping empty ones.
Only the note is guaranteed.

On the Node host the note is NOT the only way a command can be killed; conflating the two lies about the
reason as the old constant did:

| `error.code` | Reported |
|--------------|----------|
| `ETIMEDOUT` | `Command timed out after N ms.` |
| `ENOBUFS` | output exceeded the buffer, killed — NOT a timeout |

The old check was `signal === 'SIGTERM'`, and an output overflow ALSO arrives with `SIGTERM`; only the
code differs, so the signal alone told the model a too-verbose command had timed out.

## The badge is display only

`ToolTimeoutBadge` reads the same setting but is NOT a limit: it draws a countdown from
`ExecutionStartedAtUtc` and shows the measured duration when the call finishes. A non-positive setting
hides the countdown there while the command still gets the tool default (`ToolTimeout.Resolve`): the badge
says how long is left, the limit when we kill.

Both stamps ride the one `ToolCall.Changed` notification, which the owning `ToolCallBlock` also subscribes
to: the clock is written outside the render cascade, and so is the result — a call finishing while a
sibling waited for approval repainted only its badge, keeping its block on the «still running» branch
until the batch ended
([cost-model.md](../render-performance/cost-model.md#message-level-notification-not-a-parent-re-render)).

`delegate_task` is the one call not using `CommonOptions.ToolTimeoutMs`: `ToolCallBlock.BadgeTimeoutMs`
passes `MaxExecutionTimePerSubAgent` — the branch has its own limit, and the delegating call's tool timeout
would describe a clock nobody enforces. That value yields no countdown anywhere (no countdown badge for this
tool; the header only reports the measured duration once it finished), so a branch's remaining time is the
`SubAgentTimeBadge` in the branch header. The m:ss digits of both come from `Utils/ClockText`
([clocks.md](../render-performance/clocks.md#the-two-shared-clocks-and-the-three-badges-built-on-them)).

## Accepted limitation

If the client's own wait expires (transport dead, JS bridge broken) the host's `ProcessExecutor` keeps the
process alive: it runs in `InvAit` with no per-call token from the UI, the request is already forgotten
UI-side, and nothing cancels it. A payload field cannot fix that; it needs per-call cancellation
(`todo.md`, the "Отмена тулзы в бейдже таймаута" item) — a prerequisite for a real cancel button, not a UI
task.
