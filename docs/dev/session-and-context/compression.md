# Compression

`CompressSessionAsync(session, capture, ct)` collapses a slice of the history into one LLM summary.
The shape is `[head window][summary][tail window]`: everything outside the collapsed slice stays
verbatim.

`PlanCompression` protects four things:

1. **Visible messages only** — an assistant turn without payload can never occupy a window slot.
2. **Live messages of the running turn are never collapsed** — the turn loop keeps streaming into
   those exact objects; removing them orphans the stream and the UI freezes.
3. **A short history is not compressed.** Under eight visible messages there is no middle to replace;
   the gate declines — a legitimate outcome, not a bug.
4. **The newest user message is not forced into the tail.** In a long tool-heavy run the task message
   is far behind the last turns; extending the tail back to it would empty the collapsed slice, so the
   gate would never compress the run it exists for.

The collapse is **in place** (`CollapseMessages`): only the planned slice is replaced by the summary
object, every other message keeps its identity. A whole-list replacement used to orphan the live
streaming message.

After a successful compression `TotalTokens` is re-armed from `EstimateContextTokens(messages, tools)`;
without it the mid-run gate sees "still over the limit" at every turn boundary and re-summarises the
already compressed history — one of the original bugs behind "compression fires constantly".

`EstimateContextTokens` counts message text, tool-call arguments, tool results **and the serialised
tool schemas** — the schemas ride along with every request (a strict-mode toolset is thousands of
tokens of constant overhead) and were missing from the estimate, so the re-armed value was
systematically lower than the provider usage it replaces.

Attached images count too, as a FLAT per-image figure (`ImageEstimateChars`, 4 000 chars ≈ 1 000
tokens): providers charge vision tiles with no predictable formula, so text-only counting meant a
session full of screenshots never tripped the gate at all.
