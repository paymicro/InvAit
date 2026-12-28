# Retry policy

Two implementations, same numbers:

| Where | Budget | Delays |
|-------|--------|--------|
| `AiChat.HandleErrorAsync` (main agent, one turn) | `CommonOptions.MaxRetries`, default **10** | `RetryHandler.GetRetryDelay(attempt, statusCode)`: 2, 5, 10, then 20 s — or, on a **429**, 60 s × attempt with a 300 s ceiling |
| `AfSubAgentOrchestrator.RunBranchTurnAsync` (one branch, whole run) | same setting | same |

The status picks the schedule, so it must reach the handler: `HandleErrorAsync` passes `(ex as LlmApiException)?.StatusCode`, `TrySpendRetryAttemptAsync` passes `(failure as LlmApiException)?.StatusCode`; an attempt that ended without an exception (an empty turn, a truncated one) has none and keeps the short table. `IRetryHandler.GetRetryDelay` takes it as an OPTIONAL parameter, `null` meaning what it meant before.

An EMPTY turn and a TRUNCATED one spend the same budget — [below](#an-empty-turn-is-retried-too) and
[below](#a-truncated-turn-is-retried-too). The branch budget belongs to the **run**: N retries per turn would multiply the LLM calls and the tokens charged against `MaxTokensPerSubAgent`.

### What is retried

The budget goes only to a failure that can plausibly succeed on a repeat: `LlmApiException.IsRetryable`, from the HTTP status.

| Kind | Status | Retried | Why |
|------|--------|---------|-----|
| No status | `null` | yes | timeout, socket reset, an error event inside a successful stream — the cause is unknown |
| Success that still failed | `2xx` | yes | the request was accepted, the body was unusable: a broken relay |
| Provider failure | `5xx` | yes | the request was fine, the provider was not |
| Transient by definition | `408` `409` `425` `429` | yes | |
| Rejected request | other `4xx` | **no** | a wrong key, a missing model and a malformed payload answer identically every time |
| Anything that is not `LlmApiException` | — | **no** | a bug in our own code; the transport wraps everything it produces, so this is never a hiccup |

The last row matters most: before it existed, `RunSingleTurnAsync` caught `Exception` — everything — so a `NullReferenceException` burned ten attempts and nineteen minutes before showing the same stack trace.

A permanent failure is reported on the first attempt and omits the counter (`Error: ...` instead of `Error: ... [1/10]`) — the counter would claim nine attempts that never happen. The error toast matches.

### An empty turn is retried too

The policy above classifies EXCEPTIONS; a turn can fail without throwing. A provider answering with an empty `delta` (every field `null`, often with `completion_tokens: 0`) is dropped by `AfDeltaMapper.Map`, so the stream delivers nothing, `ProcessStreamAsync` closes the message, no exception is raised, and before this rule the run was over:

| Loop | Before | Now |
|------|--------|-----|
| `AiChat.RunSingleTurnAsync` | the empty bubble was dropped and the method returned `null` — the run ended silently, the user's prompt stayed unanswered with no explanation | one attempt of the same budget; each retried attempt leaves a technical note (`1/3 in 0:02 — empty response`), the deciding attempt a terminal one |
| `AfSubAgentOrchestrator.RunBranchTurnAsync` | the turn never materialized, the loop saw "no tool calls" and broke out, the parent received `(Sub-agent returned an empty response.)` | the same `TrySpendRetryAttemptAsync` a thrown failure uses; when the budget is gone the branch ends `Completed` with the empty marker plus a `(No output after N attempt(s).)` note |

Four properties are load-bearing:

- **The budget is shared, not added.** Empty turns and thrown failures draw from the SAME counter; billing counts CALLS, not tokens: `session.TotalTokens` is the context size rebased from the last request's usage.
- **Reasoning counts as payload.** A turn that produced only `reasoning_content` is NOT empty; a retry would burn the whole budget on a success.
- **The empty attempt leaves no turn behind.** Both loops add the bubble eagerly and REMOVE it when the turn ends without payload; the note is `IsTechnical` — never context, see [error-trace.md](error-trace.md).
- **Whitespace is emptiness.** `HasPayload` uses `IsNullOrWhiteSpace`, the rule `ConversationSession.IsEmptyAssistant` applies filtering the wire: a turn that streamed only a newline must be retried.

#### There is no retryability signal for silence

An exception carries `StatusCode`, so a `401` fails at once; silence carries nothing — the call succeeded, the model produced no output — so it looks like a hiccup and spends the WHOLE budget: with the default of 10, 137 s of backoff (`2+5+10+20×6`) for a silent model.

Deliberate, not an oversight: a shorter budget would need a second constant next to `MaxRetries`, and guessing wrong is asymmetric — cutting a genuine hiccup short loses the answer, a long wait stays visible and cancellable. Narrowing it belongs with the per-class budgets in [Remaining work](#remaining-work).

#### The deciding attempt is not silent — and is not assistant speech

A retried attempt leaves a technical note; the FINAL one cannot be left out — it decides the outcome.

It is a NOTE too: a diagnostic written into the last bubble would be an ordinary assistant message that `BuildWire` keeps (not `IsTechnical`, not `IsStreaming`, not empty), and the NEXT turn would read it as the model's own last utterance. Two amplifiers: an interject typed during the countdown starts a new turn whose wire BEGINS with it, and `PlanCompression` counts it as visible.

| Loop | Terminal outcome | Where it lives |
|------|------------------|----------------|
| Main agent | `Empty response from the model — retry budget exhausted (max N).` | technical note — visible, never context |
| Branch | `(Sub-agent returned an empty response.)` + `(No output after N attempt(s).)` | `ResultText` / `run.NoteText`, i.e. text for the parent agent, not for the branch wire |

The branch ends `Completed`, not `Failed`.

### A truncated turn is retried too

A third failure shape carries no exception and no silence: the provider stops on the output token
limit (`finish_reason: "length"`, `ChatFinishReason.Length` from both transports). The turn HAS
payload — a prefix of the answer — so `HasPayload` called it an answer, the loop saw no tool calls,
broke out, and the parent received half a sentence as the deliverable with the retry budget untouched.

| Loop | Behaviour |
|------|-----------|
| `AfSubAgentOrchestrator.RunBranchTurnAsync` | the cut turn is an ATTEMPT on the same run-level budget; the prefix is DISCARDED before the retry; when the budget is gone the deciding turn keeps its text plus a `(Answer cut off by the output token limit after N attempt(s).)` note — or, with no text at all, is taken back and reported as `(No output after N attempt(s).)` |
| `AiChat.RunSingleTurnAsync` | **unchanged**: the partial answer stays and `NotifyIfNeeded` raises the `ErrorFinishByLength` toast — the user sees the cut and can raise `MaxTokens` |

Three properties are load-bearing:

- **The prefix is not context.** A retried cut turn is removed like an empty one: the model would read a
  sentence that stops mid-word as its own last utterance and continue from it.
- **The deciding turn keeps its text.** Unlike an empty attempt there IS work to hand over, and the
  note is what says it is incomplete — the text itself cannot. The wording follows the TEXT, not
  `HasPayload`: reasoning counts as payload but is never replayed, so a model that burned the
  completion budget on thinking has nothing to hand over and gets the empty wording.
- **Its tool calls are dropped.** The arguments were cut mid-JSON, so executing them runs a
  half-written call, and `assistant(tool_calls)` without matching results is a hard API 400.

Repeating the identical request usually truncates again, so the budget is spent on a certain failure:
this is the same asymmetry as silence ([above](#there-is-no-retryability-signal-for-silence)) and
belongs with the per-class budgets in [Remaining work](#remaining-work).

The run ENDS on the deciding turn: the budget is spent, so the loop must not buy another turn for
that answer — a stall reminder or an interject would issue a call past the budget, with the prefix
still in the history.

### The status must survive the wrappers

The policy reads ONE field — `StatusCode` — so anything rebuilding an exception between transport and caller silently disables it: `StatusCode = null` reads as "cause unknown", i.e. retryable, so a `401` costs ten attempts and nineteen minutes — the defect the classification removes.

Both wrappers must let an already-classified exception through untouched — not rebuild it, even to "preserve the inner exception":

| Wrapper | Path it covers |
|---------|----------------|
| `AfCompletionsAdapter.AcquireUpdatesAsync` | the non-streaming acquire — a `4xx` arrives here as a thrown `LlmApiException` |
| `AfCancelRace.GuardAsync` | every streaming `MoveNext` — the status is thrown on the FIRST move, so it always passes through this wrapper |

Both use the catch filter `ex is not OperationCanceledException and not LlmApiException` — load-bearing: without the exclusion a `401` reaches the caller as `null`. `LlmApiStatusPropagationTests` pins both paths and fails with `Actual: null` if either filter loses it.

### Why the number 10 is not the problem

Ten attempts for a flapping relay or a transient `5xx` is what the budget is for; the defect was spending it on permanent failures, which the classification fixes — the window for transient trouble is not narrowed.

### Rate limits: a minute per attempt

`429` gets a schedule of its own: **60 s × attempt**, capped at 300 s (`RetryHandler.RateLimitCeilingSeconds`) — a minute, two, three, and five from the fifth on.

The 2/5/10/20 s table is for failures that recover on their own; a rate limit is not a hiccup — the endpoint refuses until its window rolls over. The ceiling is not decoration: with the default budget of 10, linear growth alone parks ONE turn for 1+2+…+9 = 45 minutes and a sub-agent branch the same; with it the worst case is 35 minutes (1+2+3+4+5+5+5+5+5) — still an attempt counter rather than a wall-clock budget: [Remaining work](#remaining-work) §3.

The minute schedule applies to a `429` that arrived as an HTTP STATUS; a `429` reported as an error event inside a successful stream is thrown with `StatusCode = null` (see [What is retried](#what-is-retried)) and keeps the short table: the transport never saw a status.

**Still not read: the provider's own limit headers.** `Retry-After` and `x-ratelimit-reset-*` are ignored — the code guesses the window instead of asking, deliberate, not an oversight; see [Remaining work](#remaining-work) §2.

### Cost of a retry is not only time

A stream that dies after 500 generated tokens loses them and pays again; no provider offers "resume from here". A retry costs money — the argument for a small budget on the most expensive class (`Timeout`).

## Remaining work

Implemented: error classification (§1) and the technical-note trace; the rest is a candidate list, not a plan.

### 1. Error classification — **DONE**

`LlmApiException.StatusCode` + `IsRetryable`, filled by the transport at every throw site ([What is retried](#what-is-retried)).

`LlmErrorKind` as a separate enum was considered and dropped: the status already carries the information, and a second representation kept in sync could silently change what gets retried.

### 2. `Retry-After` for rate limits — **deliberately not planned**

Provider-side limit behaviour is left to the user: considered once, never implemented — a feature request, not a defect.

If it is ever implemented: honour the header with a ceiling — a broken header must not freeze the UI for an hour — and let it override the computed delay; the fallback exists: 60 s per attempt, 300 s ceiling.

### 3. Budgets per class — candidate

One counter for everything is the imbalance: `429` and `Timeout` share the attempt count of a cheap `5xx`, though each costs different time.

| Kind | Budget | Rationale |
|------|--------|-----------|
| `Transport` / `5xx` | 10 attempts (current) | cheap, and it genuinely recovers |
| `RateLimited` | **time-based**, e.g. 5 min of total waiting | a limit lives for minutes; an attempt counter is meaningless |
| `Timeout` | 2–3 attempts | each one already costs a full window |
| `Permanent` | 0 (done in §1) | |

A weighted counter ("this attempt costs 2×") is worse: *how long I waited* and *how many times I tried* are different quantities; merging them makes behaviour unpredictable.

### 4. Jitter — candidate

`RetryHandler.GetRetryDelay` is deterministic: parallel branches fail together (one server) and retry in lockstep, re-creating the burst; ±20 % breaks the lockstep. Two lines, no behaviour change for a single run.

### 5. No retry storm across branches — depends on §3

A batch of N branches must not produce N × 10 retries against one endpoint: jitter (§4) spreads them, and the budget in §3 makes branches share wall-clock time instead of each holding its own counter.
