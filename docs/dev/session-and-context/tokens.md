# Token accounting

Three different numbers, deliberately:

| Number | Meaning | Written by |
|--------|---------|------------|
| `session.TotalTokens` | **Context position** — what the next request will cost | `AfUsageHelpers.CaptureUsage` (provider usage), `EstimateTokens` (heuristic while streaming), `EstimateContextTokens` (after compression) |
| `message.Timings.Tokens` | **Generation size** — the badge, reasoning included | `ChatService.CalcTimings` |
| `message.Timings.CachePercent` | **Cache share of THIS message's prompt** (0..100, `null` = not reported) — the badge, per message and PERSISTED | `ChatService.CalcTimings` from `CompletionsResult.PromptCache` |

Reasoning tokens are excluded from `TotalTokens` (they are not resent) and included in the badge (the
user asked how much was generated).

The header strip reads three more numbers, NOT part of this accounting and not persisted:
`session.UsageLimits` (provider quota of the last response), `session.PromptCache` (the cache hit
ACCUMULATED over the session — a `long` running total, a response without `cached_tokens` adds
nothing) and `session.CountToolCalls()` (the history, counted under the message lock without copying
the list — the header re-renders on every streamed delta). See
[usage.md](../llm-transport/usage.md#what-the-provider-reports-about-consumption).

`message.Timings.CachePercent` is the opposite case: persisted, so after a reload the badges survive
while the header gauge is gone — a badge describes one request, the gauge the current run.

`UsageInfo.TotalTokens` is the whole context, so `CaptureUsage` **assigns** `session.TotalTokens`
rather than accumulating; adding to it would double-count. Three things read it: the
context-consumption badge ("how full the context is"), the compression gate
(`TotalTokens > TokensToCompress`, in the main loop and in a branch) and `MaxTokensPerSubAgent`. The
last two agree — the sub-agent budget is a **context-size ceiling, not a spend counter**: twenty turns
at 9k against a 10k budget are never stopped, because a stop can only act on the size of the next
request. Compression re-arming the number is what lets a branch keep going after compacting
([limits.md](../agent-turn-loop/limits.md#the-three-limits-of-a-branch)).
