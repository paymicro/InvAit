# Traps

**Retry wraps one turn, never the run.** `HandleErrorAsync` (main) and the `catch` in
`RunBranchTurnAsync` (branch) re-enter the same request with a fresh message; recursing into the run loop
would start a second run whose token cancels the first. The branch routes ALL THREE failure kinds through
`TrySpendRetryAttemptAsync` (exception, empty turn, truncated turn), so the run-level counter is the only source of truth.

**A paused branch does not retry.** The pause gate sits at the loop HEAD, which a retry never reaches — a
retry re-enters the turn inside `RunBranchTurnAsync` — so `TrySpendRetryAttemptAsync` carries TWO gates: one
before the attempt is spent (pause during the failing turn), one after the backoff before the next LLM call
(pause during the 429 window). Without them a paused branch armed the retry badge, waited out the backoff and
issued the next call anyway — "pause" only meant "no new TURN", not "no new LLM call". The badge is disarmed
before the second gate, so a paused branch shows `Paused`, not a countdown.

**A message is closed in `finally`, always.** `ProcessStreamAsync` sets `IsStreaming = false` and stamps final
timings on cancellation and failure, not only success. A message left streaming is filtered out of
`BuildWire` and stays on screen as a frozen bubble.

**The per-turn message is created eagerly in BOTH loops.** The bubble exists from the moment the request goes
out: it hosts the Cancel button, the retry countdown (main agent) and the wait-for-first-token badge (both), and
a provider can take twenty seconds before its first byte — a lazily added bubble left the run looking hung. A
turn that ends without payload is REMOVED again (`Discard` in the branch, `RemoveMessage` in the main agent);
`CollectVisibleForWire` drops any empty assistant message regardless of who created it.

The branch used to materialize its turn LAZILY, on the first payload — that was the whole of the invariant. An
eager bubble enforces it by removal on every path that ends a turn without payload: the silent-model path, the
retry path, AND cancellation before the first token — the last one is easy to miss, because
`ProcessStreamAsync` closes the message in its own `finally`, so the run-level cleanup can no longer tell an
abandoned empty bubble from a finished one.

**A turn that produces nothing is an ATTEMPT, not an answer.** No content, no reasoning and no tool
call means the model answered with nothing — providers do that (an empty `delta` with `completion_tokens: 0` is
dropped by the mapper). Both loops retry such a turn on the SAME budget a thrown failure spends, otherwise the
run ended silently (main agent) or reported `(Sub-agent returned an empty response.)` to the parent
([retry.md](../llm-transport/retry.md#an-empty-turn-is-retried-too)); a reasoning-only turn counts as
payload. With the budget gone neither loop fabricates an answer: the branch reports the empty marker plus an
attempt count, the main agent leaves a terminal technical note. A visible assistant bubble was tried and rejected
— the model would read our diagnostic as its own last utterance.

**A turn cut off by the output token limit is an ATTEMPT too.** `finish_reason: "length"` ends the
stream normally and the turn HAS payload — a prefix of the answer — so `HasPayload` called it an answer
and the branch handed half a sentence to its parent with the retry budget untouched. The branch now
spends the same run-level budget on it, DISCARDS the prefix before the retry (the model would continue
from a cut sentence), and drops the turn's tool calls: their arguments were cut mid-JSON, so executing
them runs a half-written call and `assistant(tool_calls)` without matching results is a hard API 400.
When the budget is gone the deciding turn KEEPS its text — unlike an empty attempt there is work to
hand over — and a note says it is incomplete; a cut turn with no TEXT at all (a model that burned the
completion budget on reasoning) is taken back and reported as `(No output after N attempt(s).)`. The
run ENDS on that turn: the budget is spent, so neither a stall reminder nor an interject buys another
call — an interject typed during the cut turn stays unanswered in the branch session. The main agent
is deliberately unchanged: it keeps the partial answer and raises the `ErrorFinishByLength` toast
([retry.md](../llm-transport/retry.md#a-truncated-turn-is-retried-too)).

**A branch answer shorter than `MinAnswerChars` is a STALL, not an answer.** A model that loops inside its
reasoning ends on a turn with NO text at all and the branch ended there — the parent received
`(Sub-agent returned an empty response.)` for a run that had spent its whole budget thinking. The remedy is
another TURN, not another attempt: a hidden user reminder is appended and the loop continues, so the iteration
cap, the token budget, the pause gate and the compression gate all apply and no retry budget is spent. Three
rules are load-bearing:

- **A turn with no payload at all is NOT nudged.** It already spent the retry budget in
  `RunBranchTurnAsync`; a reminder would only buy two more calls from a model that just answered
  nothing.
- **A textless turn is DISCARDED before the reminder.** The wire carries only `Content`, so an
  assistant message with nothing in it would reach the provider as an empty turn. The discard happens
  only when a reminder follows: on the exhausted cap the branch ends and the reasoning stays on screen.
- **The reminders are CAPPED** (`MaxStallNudges = 2`), because `MaxIterationsPerSubAgent = 0` means
  unlimited: without a cap a model that keeps answering `OK` would be reminded forever. When the cap
  is spent the branch ends on its short answer and a note tells the parent that answer is not the
  deliverable.

The reminder is a hidden user message (`IsInterject = false`), so `SubAgentView` keeps it invisible like the
initial task message. A user interject wins: the message the user wrote is what the next turn answers. The main
agent is not affected — its short answers are visible, and its empty turns are already retried.

Two consequences:

- **A textless turn leaves two user messages in a row.** The turn is discarded, so the wire is
  `system, user(task), user(reminder)`. Keeping the turn would send an assistant message with
  empty `content` (reasoning is never replayed), which providers reject; a turn that DID answer
  shortly keeps its assistant message and alternates normally.
- **The default is 10, i.e. ON for every profile.** A branch that legitimately answers `Done.` or a
  bare path now buys up to two extra turns and reports the note. The failure it prevents (a branch that
  thought for its whole budget and delivered nothing) is silent and expensive; `0` turns it off for a
  profile that wants the old behaviour.

**Tool calls are read per turn.** `resultCapture.AccumulatedToolCalls` is reset at the start of every turn. The
main agent re-reads the capture after the stream, because the last delta and the capture can disagree when a
provider delivers the final arguments in the closing chunk.

**Nothing executes mid-stream.** A delta only accumulates arguments; the batch runs after the turn
has ended and the message is closed. Executing from a delta would fire on partial arguments and
then fire again for the same call.

**Approval gates are prepared once per batch, before the first execution.**
`ToolCallHandler.PrepareToolsForApprovals(calls)` sweeps expired early approvals, cancels the previous batch's
waiters and pre-registers a gate per pending call, so the calls of one batch can be approved in any order.
Calling it per call would cancel the gate of every sibling still waiting, discarding an approval given for the
second tool while the first one runs.

**Mode switches change the next turn, not the current one.** `switch_mode` executes between turns;
the next `BuildWire` call resolves tools from the session's *current* mode. A tool batch is split at
the switch so the remainder runs under the new mode — the handler receives one mode per call.

**Iteration caps are per caller and independent.** `MaxIterationsPerSubAgent` (default 50, `0` = unlimited)
applies to branches only; there is no cap on the main agent. A capped branch still executes the calls of its
final turn. The cap is one of three limits a branch runs under; how they stop it and what the parent is told is
in [the three limits of a branch](limits.md#the-three-limits-of-a-branch).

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

Only the two run loops own the terminal state: they catch OCE on the run token and stamp a result on every
remaining call of the batch (the API rejects an `assistant(tool_calls)` turn without matching tool messages).
Any transport that swallowed cancellation into `Success = false` broke that contract twice — the model received
"Transport failure: The operation was canceled." as the tool's answer, and the batch kept unwinding one call at
a time instead of stopping at the next check.

**Inline think blocks are parsed per DELTA, so slices go by first occurrence.** Kimi/DeepSeek send
the reasoning inside `Content` as `<think>…</think>`; `AfUsageHelpers.ProcessThinkBlocks` splits it
into `ReasoningContent` + `Content` and carries two flags across chunks. Two rules are load-bearing:

- **Slice, never `Replace`.** `Replace` removes every occurrence in the chunk, so a chunk that
mentions the tag twice lost text that belongs to the answer.
- **A chunk inside the block carries BOTH halves.** Everything before the first closer is
  reasoning, everything after it is the answer — putting the whole chunk into `Content` leaked the
  model's thoughts into the visible answer.

The opening tag may only open a block before the first chunk of the turn is classified, so the
helper SPENDS that window (`isStart = false`) instead of leaving it armed for the whole turn. Known
limitation: a tag split across two deltas (`"<thi"` + `"nk>"`) is not detected — that needs a
buffered seam in `AfDeltaMapper`, not a smarter pure function.
