# The three limits of a branch

A branch runs under `MaxIterationsPerSubAgent`, `MaxTokensPerSubAgent` and
`MaxExecutionTimePerSubAgent` (`0` disables each), **snapshotted onto the `SubAgentMessage` when
the branch starts** (`IterationLimit`, `TokenBudget`, `TimeLimitSeconds`); the loop reads the
snapshot. `MinAnswerChars` is snapshotted the same way (`SubAgentMessage.MinAnswerChars`) but is NOT a
stop reason — it buys another turn (see the stall rule in [traps.md](traps.md)) and only the note it leaves
says so; a minimum length is no ratio, so no gauge. A live-profile badge describes the
current SETTING, not the run: editing a slider mid-flight, or later, would rewrite the history of a
branch that never obeyed the new number. Read live instead: `MaxRetries`, `TokensToCompress`,
`MaxSubAgentDepth` (behaviour, not a reported number) and `MaxExecutionTimePerSubAgent` in
`ToolCallBlock.BadgeTimeoutMs`, the one limit reaching the UI from the profile, feeding the
`delegate_task` tool badge whose countdown is not rendered for this tool (the branch clocks are the
`SubAgentTimeBadge`s).

| Limit | Where it fires | What the branch does |
|---|---|---|
| iterations | at the loop HEAD, before the LLM call | stops; the previous turn's tool batch was already executed |
| tokens | at the loop HEAD, after the compression gate | stops before the next LLM call |
| time | as a `CancelAfter` on the linked run token | the loop (mid-batch) or the outer catch stamps the reason; the branch completes |

Both boundary checks sit at the loop head — the one place every path returns to, including the interject
`continue` that sees no batch: a cap enforced after a batch let such a run issue a
turn past its own limit and report "2 of 1 turns used" to its parent.

The token budget used to be a post-mortem: the check sat after the loop and only appended a warning,
binding nothing. It now prevents work AFTER the compression gate: a compacted history is back under the budget and keeps
going.

**The budget is a CONTEXT-SIZE ceiling, not accumulated spend.** `ConversationSession.TotalTokens` is
the position of the next request (`CaptureUsage` *assigns* it, compression re-arms it), so twenty turns
at 9k with a 10k budget are never stopped while billing far more than 10k —
see [session-and-context.md](../session-and-context.md).

A limit that stops nothing is not reported: a branch crossing the budget on the turn that also finishes it
ended on its own answer, and labelling that run "stopped at its token budget" would be a
lie; numbers still show in the header badge.

A time limit that fires INSIDE a tool batch is reported too: the batch swallows the run token's
cancellation (it must — calls still need results) and stamps the reason on the way out; a run cut in
half otherwise looked like a plain completion to parent and UI.

**A stopped branch is COMPLETED, not failed** (`SubAgentStopReason` is separate from `SubAgentStatus`):
its answer stands, it is absent from the `N of M` line; a batch of stopped branches keeps
`Success = true`.

**The answer is the content of the last assistant message that carried any.** A branch CUT SHORT is the case: both boundary
stops fire right after a tool-call turn, so a model asking for tools without narrating them leaves a
contentless last message — reading *that* one reported "returned an empty response" for work that had already succeeded, on exactly the paths that add "its work may be
incomplete".

**A compression summary is not an answer.** An `Assistant` message with content, it is a candidate: a branch that compacted then hit a limit reported "Here is a summary of the
conversation so far…" as its deliverable. `VisualChatMessage.IsCompressedSummary` marks it; the lookup
skips it.

A branch cancelled from the UI is CANCELLED, not stopped at a limit. The run token fires for the time
limit, the parent's cancellation and that button; `SubAgentMessage.IsCancelledByUser` tells the
third apart: "stopped at its time limit: 1 of 0 seconds used" is nonsense for a run with no time limit
configured.

The report is the trailer every limit shares (`SubAgentStopReport.ToParentText`), e.g.
`(Sub-agent stopped at its token budget: 12340 of 10000 tokens used, so its work may be incomplete.)`.
The UI shows its own LOCALIZED sentence in the branch body from the same two numbers — wording
differs, never values. A trailer like the `N of M` summary (`ToolResult.TruncateContent` keeps the
tail): the time limit now reports the same way, its sentence used to be PREPENDED to the answer, which
that truncation threw away first. The run's notes (`(Tool batch failed: …)`,
`(No output after N attempt(s).)`) travel with the reason on every exit path: a cut-short branch keeps
them.

**The header shows current/max as a usage strip.** Iterations, tokens and tool calls are gauges of
`UsageIndicators` (the chat header's component, pointed at the branch via `SubAgent`): icon +
circular gauge per number, figures in the tooltip, thresholds of `UsageIndicatorBuilder` colouring
them. The clock stays a badge — a live ticker, not a ratio — and so do status, retry and compression, which
the strip cannot express.

A gauge exists only when its limit does: `MaxIterationsPerSubAgent = 0` means unlimited, and `3/0`
reads as an already blown limit. Except tokens: the gauge appears as soon as they
are spent — or a budget is configured, showing `0 / 10000` before the first turn — and without a
budget falls back to the profile's context window. A configured budget REPLACES it: two gauges for one
number would disagree the moment one lagged.

The branch's provider quota and prompt-cache hit come from the session the transport writes
(`SubAgentMessage.Session`) — for a branch its OWN, so the main chat's quota never shows on one; the
cache hit is a running total of that branch's own turns. The strip listens to the branch's
`StateChanged`, NOT `ChatService.SessionChanged`: the main agent keeps streaming while branches run;
that subscription would fire on every token of a strip that cannot change.

`ToolCallsUsed` counts WORK: a call counts when its execution clock was stamped, so a rejected approval
and a disallowed tool — both produce a result — do not count. The exception, `ask_user`, answers from its waiter before any tool body runs and never earns a stamp:
it counts when the answer arrived, not the waiter's cancellation.

None of it survives a reload: `ToolCall.SubAgents` is `[JsonIgnore]`, so a restored session has no
branch block at all (a whole branch is not persisted, its `Messages` least of all).

**The counters are part of `SubAgentView.HasChanges`.** A turn boundary bumps `Revision` and nothing
else — no new message, no status change, no token through a message — so leaving them out of the
structural verdict froze the header at its first value (see [render-performance.md](../render-performance.md)).
The strip has its own snapshot gate: it rebuilds only when a number it shows moved.
