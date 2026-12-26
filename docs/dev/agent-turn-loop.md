# Agent turn loop

How one agent run is driven: who calls the LLM, what happens between calls, and why the loop is
not inside the gateway.

## The single invariant

> Before every LLM turn the request is rebuilt from the session. There is no cached history.

`ChatService.GetTurnCompletionsAsync` does exactly four things:

1. `resultCapture.Reset()` — a turn starts from a clean per-call state.
2. `systemPromptBuilder.PrepareSystemPromptAsync(session.Mode)` — cached, see
   [session-and-context.md](session-and-context.md#system-prompt-cache).
3. `session.BuildWire(systemPrompt, contentFilter, live)` — the validated request history.
4. One gateway call, streamed outwards. **No tool execution.**

Everything that makes an agent "agentic" — approving a tool, running it, appending its result,
deciding to continue — belongs to the caller.

## Who is the caller

Two callers, same shape:

| Caller | Loop | Entry point |
|--------|------|-------------|
| Main agent | `AIChat.RunTurnsAsync` | user sends a message |
| Sub-agent branch | `AfSubAgentOrchestrator.RunBranchAsync` | `delegate_task` tool call |

Each iteration:

```
check compression → build wire → stream one turn → collect tool calls
      → approve + execute → append results → repeat
```

The main agent's iteration body is `RunSingleTurnAsync`; the branch's is `RunBranchTurnAsync`.
Both own a per-turn message, both own the retry protocol of that turn, and both close the message
in a `finally`.

```mermaid
flowchart TD
    A[check compression gate] --> B[build wire from session]
    B --> C[stream ONE turn]
    C --> D{tool calls}
    D -->|none| E{new user message}
    E -->|no| F[run ends]
    E -->|yes| A
    D -->|yes| G[approve and execute batch]
    G --> H[append results to session]
    H --> I{iteration cap}
    I -->|reached| F
    I -->|not reached| A
```

## What must not come back

Two shapes are forbidden, and both were shipped once:

1. **A frozen wire history.** If the caller builds a request list once per run and appends to it,
   then compression, message edit, message deletion and an interject become invisible to the model
   until the next run — they mutate the session, not the copy.
2. **Tool execution inside the gateway.** Approving, running and appending a result inside the same
   call that streams the turn forces every later mechanism to be indexed against the loop's own
   state: which calls were already executed, what the turn start was, whether the compression gate
   already fired, whether an empty placeholder was hidden. Each of those indices is a second source
   of truth against the session, and each one produced a user-visible bug when it drifted.

Rebuilding the request per turn removes the second source of truth instead of synchronising it.
Consequences worth knowing when editing:

- A mutation is picked up by the **next** turn. That is the contract, not a delay to work around.
- Nothing needs to be invalidated after an edit. If you find yourself writing invalidation logic,
  the cached thing should not be cached.
- `VisualChatMessage` objects are the single source of truth, and `BuildWire` **mutates them**
  (orphan tool-call stubs) so the UI shows the same stubbed result the model sees.

## Traps

**Retry wraps one turn, never the run.** `HandleErrorAsync` (main) and the `catch` in
`RunBranchTurnAsync` (branch) re-enter the same request with a fresh message. Recursing into the
run loop would start a second run whose token cancels the first. The branch routes BOTH failure
kinds through `TrySpendRetryAttemptAsync` (exception, empty turn), so the run-level counter stays
the only source of truth for how many attempts are left.

**A paused branch does not retry.** The pause gate sits at the loop HEAD, which a retry never
reaches — the retry re-enters the turn inside `RunBranchTurnAsync` — so `TrySpendRetryAttemptAsync`
carries TWO gates of its own: one before the attempt is spent (a pause that arrived while the
failing turn streamed) and one after the backoff, before the next LLM call (a pause that arrived
during a 429 window, which is minutes long). Without them a paused branch armed the retry badge,
waited out the backoff and issued the next call anyway — "pause" only meant "no new TURN", not
"no new LLM call". The badge is disarmed before the second gate, so a paused branch shows `Paused`
and not a countdown that has nothing left to count.

**A message is closed in `finally`, always.** `ProcessStreamAsync` sets `IsStreaming = false` and
stamps final timings on cancellation and on failure, not only on success. A message left streaming
is filtered out of `BuildWire` and stays on screen as a frozen bubble.

**The per-turn message is created eagerly in BOTH loops.** The bubble exists from the moment the
request goes out: it is the feedback that the run started, it hosts the Cancel button and the retry
countdown (main agent) and the wait-for-first-token badge (both), and a provider can take twenty
seconds before its first byte — a lazily added bubble left the run looking hung for that whole time.
The empty turn is still impossible to persist: a turn that ends without payload is REMOVED again
(`Discard` in the branch, `RemoveMessage` in the main agent), so neither loop can leave an empty
assistant turn in the wire or on screen. `CollectVisibleForWire` drops any empty assistant message
regardless of who created it.

The branch used to materialize its turn LAZILY, on the first payload, and that was the whole of the
invariant. With an eager bubble the invariant has to be enforced by removal on every path that ends
a turn without payload: the silent-model path, the retry path, AND cancellation before the first
token — the last one is easy to miss, because `ProcessStreamAsync` closes the message in its own
`finally`, so the run-level cleanup can no longer tell an abandoned empty bubble from a finished
one.

**A turn that produces nothing is an ATTEMPT, not an answer.** No content, no reasoning and no tool
call means the model answered with nothing — providers do that (an empty `delta` with
`completion_tokens: 0` is dropped by the mapper, so the stream just ends). Both loops retry such a
turn on the SAME budget a thrown failure spends, otherwise the run either ended silently (main
agent) or reported `(Sub-agent returned an empty response.)` to the parent
([llm-transport.md](llm-transport.md#an-empty-turn-is-retried-too)). Reasoning counts as payload: a
reasoning-only turn is a legitimate answer, not an empty one. When the budget is gone the two loops
part way, and neither fabricates an answer: the branch reports the empty marker plus an attempt
count to its parent, the main agent leaves a terminal technical note. A visible assistant bubble was
tried and rejected — it is ordinary assistant speech, so the model would read our diagnostic as its
own last utterance on the next turn.

**A branch answer shorter than `MinAnswerChars` is a STALL, not an answer.** Reasoning counts as
payload, so a model that loops inside its reasoning ends on a turn with NO text at all and the
branch ended there — the parent received `(Sub-agent returned an empty response.)` for a run that
had spent its whole budget thinking. The remedy is another TURN, not another attempt: a hidden user
reminder is appended and the loop continues, so the iteration cap, the token budget, the pause gate
and the compression gate all apply to it and no retry budget is spent. Three rules are load-bearing:

- **A turn with no payload at all is NOT nudged.** It already spent the retry budget in
  `RunBranchTurnAsync`; a reminder would only buy two more calls from a model that has just answered
  nothing.
- **A textless turn is DISCARDED before the reminder.** The wire carries only `Content`, so an
  assistant message with nothing in it would reach the provider as an empty turn. The discard happens
  only when a reminder actually follows: on the exhausted cap the branch ends and the reasoning stays
  on screen, which is the only trace of the work that was done.
- **The reminders are CAPPED** (`MaxStallNudges = 2`), because `MaxIterationsPerSubAgent = 0` means
  unlimited: without a cap a model that keeps answering `OK` would be reminded forever. When the cap
  is spent the branch ends on its short answer and a note tells the parent the answer it is about to
  read is not the deliverable.

The reminder is a hidden user message (`IsInterject = false`), so `SubAgentView` keeps it invisible
exactly like the initial task message. A user interject wins over it: the message the user wrote is
the one the next turn must answer. The main agent is not affected — its short answers are visible to
the user and its empty turns are already retried.

Two consequences worth knowing:

- **A textless turn leaves two user messages in a row.** The turn is discarded, so the wire is
  `system, user(task), user(reminder)`. That is the only shape the reminder can take: keeping the
  turn would send an assistant message with empty `content` (reasoning is never replayed), which
  providers reject. A turn that DID answer shortly keeps its assistant message and alternates
  normally.
- **The default is 10, i.e. ON for every profile.** A branch that legitimately answers `Done.` or a
  bare path now buys up to two extra turns and reports the note. That is the point of the setting —
  the failure it prevents (a branch that thought for its whole budget and delivered nothing) is
  silent and expensive — and `0` turns it off for a profile that wants the old behaviour.

**Tool calls are read per turn.** `resultCapture.AccumulatedToolCalls` is reset at the start of
every turn, so a turn cannot execute the calls of a previous turn. The main agent additionally
re-reads the capture immediately after the stream, because the last delta and the capture can
disagree when a provider delivers the final arguments in the closing chunk.

**Nothing executes mid-stream.** A delta only accumulates arguments; the batch runs after the turn
has ended and the message is closed. Executing from a delta would fire on partial arguments and
then fire again for the same call.

**Approval gates are prepared once per batch, before the first execution.**
`ToolCallHandler.PrepareToolsForApprovals(calls)` sweeps expired early approvals, cancels the
previous batch's waiters and pre-registers a gate per pending call, which is what lets the user
approve the calls of one batch in any order. Calling it per call instead would cancel the gate of
every sibling call still waiting, so an approval given for the second tool would be discarded while
the first one runs.

**Mode switches change the next turn, not the current one.** `switch_mode` executes between turns;
the next `BuildWire` call resolves tools from the session's *current* mode. A tool batch is split at
the switch so the remainder runs under the new mode — the handler receives one mode per call.

**Iteration caps are per caller and independent.** `MaxIterationsPerSubAgent` (default 50, `0` =
unlimited) applies to branches only; there is no cap on the main agent. A capped branch still
executes the calls of its final turn — their results belong in the history. The cap is one of three
limits a branch runs under; how they stop it and what the parent is told is covered in
[the three limits of a branch](#the-three-limits-of-a-branch).

**Cancellation is never translated into a tool result.** A `Cancelled` outcome means "the tool was
never finished", and it must stay an `OperationCanceledException` on the run token all the way up:

```mermaid
flowchart LR
    T[Cancelled token] --> B[VsBridge rethrows OCE]
    B --> H[ToolCallHandler no catch]
    H --> L[ExecuteToolBatchAsync catches OCE on run token]
    L --> E[EnsureToolResults stubs every call]
    L --> S[run stops]
    N[Old shape] --> F[Success false Transport failure cancelled]
    F --> M[model reads a fake tool failure]
    F --> W[ERROR log with a stack trace]
```

Only the two run loops own the terminal state: they catch OCE on the run token and then stamp a
result on every remaining call of the batch (the API rejects an `assistant(tool_calls)` turn without
matching tool messages). Any transport that swallowed cancellation into `Success = false` broke that
contract twice — the model received "Transport failure: The operation was canceled." as the tool's
answer, and the batch kept unwinding one call at a time instead of stopping at the next check.

**Inline think blocks are parsed per DELTA, so slices go by first occurrence.** Kimi/DeepSeek send
the reasoning inside `Content` as `<think>…</think>`; `AfUsageHelpers.ProcessThinkBlocks` splits it
into `ReasoningContent` + `Content` and carries two flags across chunks. Two rules are load-bearing:

- **Slice, never `Replace`.** `Replace` removes every occurrence in the chunk, so a chunk that
  mentions the tag twice (the model explaining the protocol) lost text that belongs to the answer.
- **A chunk inside the block carries BOTH halves.** Everything before the first closer is
  reasoning, everything after it is the answer — putting the whole chunk into `Content` leaked the
  model's thoughts into the visible answer.

The opening tag may only open a block before the first chunk of the turn is classified, so the
helper SPENDS that window (`isStart = false`) instead of leaving it armed for the whole turn. Known
limitation: a tag split across two deltas (`"<thi"` + `"nk>"`) is not detected — that needs a
buffered seam in `AfDeltaMapper`, not a smarter pure function.

## What the parent reads back

One `delegate_task` call produces ONE tool message, and `BuildWire` sends only its
`ToolResult.Content`: `Success` lives in the UI (the ❌/✅ badge) and never crosses the wire, so every
fact the parent has to act on must be in the text.

`ToolResult.Convert` owns that text, and the text is `Result` whenever it is non-empty — a
whitespace-only payload counts as none. `ErrorMessage` is the FALLBACK for a result that carries no
payload (the shape of `VsToolResult.Failed`). The older rule, `Success ? Result : ErrorMessage`, read
the flag as "which field is the answer", which held only while a failure had no payload: the first
tool that reported a PARTIAL outcome lost the payload entirely. That tool is `delegate_task`, and
what it lost was a whole batch — a parent that delegated three tasks and lost one received
`One or more delegated task(s) failed.` instead of the two finished answers.

`AfSubAgentOrchestrator.ComposeResult` builds the report, `FailedTasksSummary` the one line naming
the failed tasks:

| Batch | `Success` | What the model reads |
|---|---|---|
| one task, completed | true | the branch answer, plus whatever limit note it appended |
| one task, failed | false | `(Sub-agent branch failed: <reason>) Last response: <its last answer>` |
| several tasks, none failed | true | one `### Task N: <short task>` block per branch |
| several tasks, some failed | false | the same blocks, then `N of M delegated task(s) failed (Task …).` |
| no task parsed | false | `Result` is empty, so the `MissingTasksError` sentence |
| cancelled after some branches produced text | false | the blocks that exist, then `(Cancelled: the remaining branches did not finish.)` |

The summary is a TRAILER, not a header: `ToolResult.TruncateContent` keeps the TAIL of a result past
300 KB and drops the beginning, so a header would be the first thing a big batch lost — together
with the earliest tasks' blocks. Each block already names its own failure, so the summary is a
convenience, one that survives the cut.

A CANCELLED batch is its own outcome: `ComposeAnsweredBlocks` reports every branch that got as far as
producing text — an answer, a limit note or a failure report — and appends
`(Cancelled: the remaining branches did not finish.)`, because that text is the only work that
survives the run. A batch where nothing produced text yet still returns plain
`VsToolResult.Cancelled`. The notice says "cancelled", not "cancelled by the user": a nested batch
sees the OUTER branch's time limit on its own token, so no user is involved there.

**Only an exception makes a branch FAILED.** A branch that stopped at the time limit, the iteration
cap or the token budget counts as finished: its block carries the stop sentence, it is absent
from the `N of M` line, and the batch keeps `Success = true`. One failed branch is enough to turn the
batch into `Success = false`: the tool call completed, but not with what the parent asked for.

A branch that died mid-run keeps what it answered before — the answer is the last assistant message
WITH content, because a branch that answered and then issued a tool call ends on a contentless
tool-call turn. That partial answer is the only part the parent can still use, and the same helper
feeds the time-limit report and the plain answer of a stopped branch
(see [the three limits of a branch](#the-three-limits-of-a-branch)).

`ErrorMessage` always carries that same `N of M …` sentence — for a single failed task too, where
the report itself has no trailer. Nothing reads it for this tool (the payload exists, so `Convert`
never falls back), but a `VsToolResult` reporting failure with an empty reason is the shape
`VsResponse` forbids, and a future consumer of `Success` would otherwise see a failure with no words
at all.

Nested batches compose the same way one level down: the branch's model reads the same shape. And the
batch is composed even when the batch PLUMBING breaks (a UI subscriber throwing inside `Finish`):
`RunBatchAsync` catches that separately from cancellation and reports what finished, instead of
replacing the whole delegation with "The tool call was not executed".

## The three limits of a branch

A branch runs under `MaxIterationsPerSubAgent`, `MaxTokensPerSubAgent` and
`MaxExecutionTimePerSubAgent` (`0` disables each). All three are **snapshotted onto the
`SubAgentMessage` when the branch starts** (`IterationLimit`, `TokenBudget`, `TimeLimitSeconds`) and
the loop reads the snapshot. `MinAnswerChars` is snapshotted the same way
(`SubAgentMessage.MinAnswerChars`) but is NOT a stop reason: it buys another turn (see the stall
rule above) and only the note it leaves says so. It has no gauge — a minimum length is not a ratio
of anything. A badge rendered from the live profile would describe the current
SETTING rather than the run: editing a slider mid-flight, or later, would rewrite the history of a
branch that never obeyed the new number. `MaxRetries`, `TokensToCompress` and `MaxSubAgentDepth` are
still read live: they shape behaviour, not a reported number. So is `MaxExecutionTimePerSubAgent` in
`ToolCallBlock.BadgeTimeoutMs` — the one place where a limit still reaches the UI from the profile
rather than from the snapshot; it feeds the tool badge of the `delegate_task` call, whose own
countdown is not rendered for this tool (the branch clocks are the `SubAgentTimeBadge`s).

| Limit | Where it fires | What the branch does |
|---|---|---|
| iterations | at the loop HEAD, before the LLM call | stops; the previous turn's tool batch was already executed |
| tokens | at the loop HEAD, after the compression gate | stops before the next LLM call |
| time | as a `CancelAfter` on the linked run token | the loop (mid-batch) or the outer catch stamps the reason; the branch completes |

Both boundary checks sit at the loop head because that is the one place every path returns to,
including the interject `continue` that never sees a tool batch: a cap only enforced after a batch
let such a run issue a turn past its own limit and report "2 of 1 turns used" to its parent.

The token budget used to be a post-mortem: the check sat after the loop and only appended a warning,
so the setting bounded nothing. It now prevents work — and it sits AFTER the compression gate,
because a branch that has just compacted its history is back under the budget and must keep going.

**The budget is a CONTEXT-SIZE ceiling, not accumulated spend.** `ConversationSession.TotalTokens` is
the position of the next request (`CaptureUsage` *assigns* it, compression re-arms it), so twenty
turns at 9k with a 10k budget are never stopped while billing far more than 10k. What the setting
bounds is the size of one request, which is what a stop can act on —
see [session-and-context.md](session-and-context.md).

A limit that stops nothing is not reported. A branch that crosses the budget on the turn that also
finishes it ended on its own answer; labelling that run "stopped at its token budget" would be a lie
about why it stopped. The numbers still show in the header badge.

A time limit that fires INSIDE a tool batch is reported too. The batch swallows the cancellation of
its run token (it must — the calls still need their results), so the reason is stamped on the way
out: without that, a run cut in half looked like a plain completion to both the parent and the UI.

**A stopped branch is COMPLETED, not failed** (`SubAgentStopReason` is separate from
`SubAgentStatus`): its answer stands, it is absent from the `N of M` line and a batch of stopped
branches keeps `Success = true`. The status says what the branch IS, the reason says why it stopped
early.

**The answer is the content of the last assistant message that carried any.** For a branch that ends
on its own that is simply its last message. A branch CUT SHORT is the exception that matters: on the
tool-call path both boundary stops fire right after a tool-call turn, and a model that asks for tools
without narrating
them leaves a contentless last message — reading *that* one reported "returned an empty response" for
work that had already succeeded, on exactly the paths that add "its work may be incomplete".

**A compression summary is not an answer.** It is an `Assistant` message with content, so asking
"the last message that carried any" could return the summarizer's own prose — a branch that compacted
and then ran into a limit reported "Here is a summary of the conversation so far…" as its
deliverable. `VisualChatMessage.IsCompressedSummary` marks it and the lookup skips it.

A branch cancelled from the UI is CANCELLED, not stopped at a limit. The run token fires for the time
limit, for the parent's cancellation and for that button; `SubAgentMessage.IsCancelledByUser` tells
the third apart, because "stopped at its time limit: 1 of 0 seconds used" is a nonsense sentence for
a run with no time limit configured.

The report is the trailer every limit shares (`SubAgentStopReport.ToParentText`), e.g.
`(Sub-agent stopped at its token budget: 12340 of 10000 tokens used, so its work may be incomplete.)`.
The UI shows its own LOCALIZED sentence in the branch body, built from the same two numbers; only the
wording differs, never the values. It is a trailer for the same reason the `N of M` summary is one
(`ToolResult.TruncateContent` keeps the tail). The time limit now reports the same way — its sentence
used to be PREPENDED to the answer, which the tail-keeping truncation threw away first. Notes of the
run (`(Tool batch failed: …)`, `(No output after N attempt(s).)`) travel with the reason on every
exit path, so a cut-short branch keeps its diagnostics.

**The header shows current/max as a usage strip.** Iterations, tokens and tool calls are gauges of
`UsageIndicators` (the same component the chat header uses, pointed at the branch through its
`SubAgent` parameter): icon + circular gauge per number, the figures in the tooltip, and the
thresholds of `UsageIndicatorBuilder` colour them. The clock stays a badge — it is a live ticker,
not a ratio — and so do status, retry and compression, which the strip cannot express.

A gauge exists only when its limit does: `MaxIterationsPerSubAgent = 0` means unlimited, and `3/0`
reads as a limit that is already blown. The token gauge is the exception: it appears as soon as
tokens are spent — or a budget is configured, which shows `0 / 10000` before the first turn — and
without a budget it falls back to the profile's context window, because the size of the context
this branch carries is worth showing on its own. A configured budget REPLACES the context window
rather than joining it: the same numerator against a tighter denominator, and two gauges for one
number would disagree the moment one of them lagged.

The branch's provider quota and prompt-cache hit come from the session that mirrors its history
(`SubAgentMessage.Session`): the transport writes them into the session it streams into, and a
branch streams into its OWN session, so the main chat's quota is never shown on a branch. The cache
hit is a running total of that branch's own turns — it accumulates there exactly as it does in the
main chat. The strip
listens to the branch's `StateChanged` and NOT to `ChatService.SessionChanged` — the main agent
keeps streaming while branches run, and a subscription kept there would fire on every token of a
strip that cannot change.

`ToolCallsUsed` counts WORK: a call counts when its execution clock was stamped, so a rejected
approval and a tool that is not allowed in this mode — both of which produce a result — are not
included. `ask_user` is the one exception, because it answers from its waiter before any tool body
runs and never earns a stamp; it counts when the answer actually arrived, not when the waiter was
cancelled.

None of it survives a reload, and not because of the counters: `ToolCall.SubAgents` is `[JsonIgnore]`,
so a restored session has no branch block at all (a whole branch is not persisted, its `Messages`
least of all).

**The counters are part of `SubAgentView.HasChanges`.** A turn boundary bumps `Revision` and nothing
else — no new message, no status change, no token through a message — so leaving them out of the
structural verdict froze the header at its first value (see the change-detection rules in
[render-performance.md](render-performance.md)). The strip has its own snapshot gate on top of
that: it rebuilds only when one of the numbers it shows moved.

## Post-execution UI side effects

After a successful `edit_file` or `create_file` the UI may open the file in the editor.
This is a fire-and-forget side effect: the result is already committed to the session and
sent back to the model before the open starts, so a failure to reveal the tab (e.g. the file
was deleted between the write and the open) must not cancel the edit itself.

The gate is the tool's CATEGORY, not its name: `tool is { Category: ToolCategory.WriteFiles }`.
A tool that writes files but is filed under another category never opens anything, and a
test fixture that omits `Category` gets the `ReadFiles` default and silently exercises the
category gate instead of the behaviour it claims to test.

The setting `ToolSettings.OpenFileAfterEdit` (default `true`) controls this; the checkbox
lives in the Tools tab of `SettingsDialog`. A sub-agent handler (`AfSubAgentOrchestrator`)
has no `IVsBridge` and never opens files, regardless of the setting.

The open is fired from `ToolCallHandler.ProcessToolCallsAsync` (sequential batch), after
`toolCall.Result` is assigned but before `MarkExecutionFinished`. It is NOT fired for a
failed tool call (`result.Success == false`), and NOT for a `delegate_task` call — that
branch runs in the parallel loop, which has no open step.

Tests: `UIBlazor.Tests/Services/ToolCallHandlerOpenFileAfterEditTests.cs`.

## Related

- Transport, timeouts and retries: [llm-transport.md](llm-transport.md)
- What `BuildWire` validates, and what the token numbers mean: [session-and-context.md](session-and-context.md)
- What a rendered token costs, and why a counter must be in `HasChanges`: [render-performance.md](render-performance.md)
