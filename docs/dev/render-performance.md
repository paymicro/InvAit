# Render performance

What one streamed token costs, which gates keep that cost flat, and the measurements behind
them. Companion of [message-window.md](message-window.md): the window bounds the cost of a
**load**, this document bounds the cost of a **token**.

Both exist because the WebView2 renderer runs everything on a single WASM thread: a component that
renders on every delta does not just look slow, it stops the browser from answering, and WebView2
reports `RenderProcessUnresponsive`.

## The cost model

```mermaid
flowchart LR
    D[one delta] --> M[model mutation]
    M --> N[VisualChatMessage.Changed]
    N --> B[owning ChatMessageView]
    B --> G{collapsed Details}
    G -->|yes| X[no DOM no parse]
    G -->|no| K{MarkdownBlock gate}
    K -->|not due| S[skip parse]
    K -->|due| P[marked.parse whole text]
    P --> H[innerHTML replace]
    H --> W{mermaid block present}
    W -->|no| Z[done]
    W -->|yes| Q[render diagram]
```

The path has exactly one listener per token and every later stage may skip. Anything that adds a
listener on this path multiplies the token rate by the number of subscribers.

## Message-level notification, not a parent re-render

`VisualChatMessage.Changed` is raised on the mutated message and `ChatMessageView` subscribes to its
own message (`OnParametersSet`, reference-checked, unsubscribed in `Dispose`). A token therefore
repaints **one** bubble.

The failure this prevents is arithmetic: with the token going through the parent, every delta
re-rendered `AiChat` and called `ShouldRender` on **every** message in the transcript — ~24500
calls/s at 50 tokens/s over 490 messages, on the UI thread, plus a fresh copy of the message list
per render. The symptom was FPS 3–7 during scroll plus stream and clicks that froze.

Consequences when editing:

- **Never raise a session-level "changed" event per token.** Session-level events are for structural
  changes (add, remove, collapse) — `ConversationSession.Revision` is the monotonic key for those,
  and it is what the transcript snapshot cache is keyed on
  ([message-window.md](message-window.md#the-transcript-snapshot-cache)).
- **A `ShouldRender` override must include everything the component shows.** The transcript snapshot
  bug (regenerate: `RemoveMessage` + `AddMessage` in one batch leaves the count unchanged) is the
  same class of failure on the parent side.
- **View state is part of change detection.** A click that changes no model field must still render:
  `SubAgentView` keeps a `_viewStateChanged` flag (reset in `OnRendered`) that participates in
  `HasChanges`, raised by `RequestViewRender()`. Deriving the verdict from the model alone made the
  interject input appear only when the branch emitted its next token — and the old workaround lied
  to the model by bumping `Revision` for a pure view change.
- **So is every number the component DISPLAYS, even when no message carries it.** The sub-agent
  limit badges (`IterationsUsed`, `ToolCallsUsed`, `TotalTokens`) and its stop line (`StopReason`)
  change at a turn boundary, which bumps `Revision` and nothing else: `ShouldRender` ran `HasChanges`
  on the slow path, found no new message and no status change, and vetoed the render — the badge kept
  its first value until an unrelated token happened to arrive. The same rule covers the markers
  `ChatMessageView` compares (a tool call's `ApprovalStatus`, whether it has a result,
  `ArgumentsOpen`, the arguments LENGTH) and the visibility conditions of a sub-agent badge
  (`IterationsUsed`/`IterationLimit > 0`, `TotalTokens`/`TokenBudget`, `ToolCallsUsed > 0`,
  `TimeLimitSeconds > 0`).

  `Timings` and `Model` are NOT in that list, although `ChatMessageView` shows both: they are plain
  properties with no notification, and they repaint only because a timings write always happens while
  `IsStreaming` (or in the `finally` that clears it). Any future mutation outside a stream — a
  recomputed timing, a regenerate path reusing a message — needs its own comparison first.

- **The snapshot is taken from the state the render tree is BUILT from, never in `OnAfterRender`.**
  The DOM update is an `await`, so a delta that lands in that window is already in the model when
  `OnAfterRender` runs: it snapshotted the NEW content and the CLOSED stream, cleared the one-shot
  flags (`_renderRequested`, `VisualChatMessage.IsShouldRender`) and the render the delta had
  requested was then vetoed by `ShouldRender`. Nothing could recover it — `MarkdownBlock` receives its
  text as a parameter, so a parent render that never happens leaves the block on the old text. The
  symptom was the last chunks of the main agent's answer missing from the bubble while the session
  file was complete. `ChatMessageView.CaptureRenderedState` is therefore called from `ShouldRender`
  (only when the verdict is "render"): there is no `await` between it and `BuildRenderTree`, so the
  snapshot cannot observe a mutation the rendered tree did not see, and a notification arriving AFTER
  the tree was built sets the flags again and guarantees another render. `ThrottledComponentBase`
  subclasses (`ToolCallBlock`, `SubAgentView`) already work this way — `HasChanges`/`OnRendered` run
  synchronously inside `ShouldRender`.

  The FIRST render never asks `ShouldRender` (ComponentBase skips it while the component has never
  rendered), so the snapshot is taken once from `OnParametersSet` as well — otherwise every field
  stays at its default and the first parent cascade after mount re-renders every bubble of the
  window for nothing. The trade-off is deliberate: a render aborted by an exception in
  `BuildRenderTree` has already consumed the snapshot and the flags, so that change is lost — the
  alternative (snapshot after the render) is the bug this rule exists to prevent.

- **A field written OUTSIDE the render cascade needs its own notification, not a better `ShouldRender`.**
  `HasChanges` is only consulted when something renders the component, and a parent cascade is not a
  delivery mechanism mid-batch: `ToolCallHandler` writes the results from the batch loop and
  `ExecuteToolBatchAsync` renders in its `finally`, i.e. after the WHOLE batch. So a call that finished
  while a sibling still waited for approval had no render at all — its `ToolCallBlock` stayed on the
  progress line (the `Result is null` branch) while `ToolTimeoutBadge` inside it already showed the
  measured duration, and the result appeared only once the sibling was approved or finished.
  `ToolCall.Changed` is that notification, raised by the `Result` setter and by the two clock stamps;
  both the owning block and the badge subscribe — the same pattern as `ToolCall.SubAgentsChanged`,
  whose comment already says why a cascade cannot be relied on (the renderer skips unchanged-parameter
  components). Corollary: a notification fired on a mutation the component does not show is harmless
  but must stay gated — a start stamp raises it, changes nothing the block renders, and `HasChanges`
  vetoes the render.
  The snapshot of a payload compares the **instance**, not "is it present": compression replaces a long
  `ToolResult` with a note while the block shows it, and the old `Result is not null` flag made that
  render a no-op — the removed text stayed on screen.

### Testing a view-state render: bUnit JSInterop is Strict

`SubAgentView` finishes the reveal in `OnAfterRenderAsync` (`scrollSubAgentToBottom` on new
messages, `focusSubAgentInput` on the interject reveal). bUnit's `BunitJSInterop` defaults to
`JSRuntimeMode.Strict`, so **every** identifier a component calls must have a `SetupVoid`, not only
the ones an assertion checks. A missing setup throws `JSRuntimeUnhandledInvocationException` out of
the render pipeline; `WaitForAssertionAsync` races that exception against its predicate, so the test
passes or fails depending on which wins — it passed locally and failed on CI
(`Interject_InputAppearsOnClick_WithoutAnyBranchActivity`).

Two rules follow:

- **Register the whole cosmetic surface of the component under test in the fixture constructor.**
  `JSInterop.Mode = JSRuntimeMode.Loose` is the alternative the repo uses where the calls are pure
  cosmetics and nothing asserts them (`MessageListViewTests`, `ToolBashCommandTests`); a fixture that
  *does* assert invocations stays Strict and lists them.
- **Assert the interop you registered.** A setup nobody asserts turns a dropped call into a silent
  pass: the reveal test now also asserts `focusSubAgentInput` was invoked once with the branch id,
  so removing the focus call fails the test instead of leaving an unused handler behind.

## The two shared clocks and the three badges built on them

`ToolTimeoutBadge`, `SubAgentTimeBadge` and `FirstTokenWaitBadge` answer different questions — time
LEFT before a tool is killed, time SPENT against a branch limit, and how long the bubble has been
waiting for its first token — so they stay three components. What they share has exactly one home
each:

- **`Utils/ClockText.Format`** — the m:ss digits. Two copies would round differently (ceil for a
  countdown, round for a measurement) and the same second would read as two different quantities in
  two badges sitting next to each other.
- **`Utils/TickingClock`** — an interval plus "re-render only when the string changed". The snapshot
  it compares must encode EVERYTHING the badge shows, style flags included: a countdown frozen at
  `0:00` keeps the same digits while the badge turns red, and a wait badge whose first token lands
  inside the same rounded second keeps the same digits while it must disappear. Its callback is
  wrapped like its snapshot, because a throw on a thread-pool thread does not fail a render — it
  takes the runtime down.

None of the three inherits `ThrottledComponentBase`: the subclassing gate is driven by
`HasChanges`, and a clock that must tick while the rest of the block is idle cannot live behind a
verdict about the model. That is also why the wait badge owns its ticker instead of being driven by
`ChatMessageView` / `SubAgentView`: those repaint on message EVENTS, and there are none while the
model is silent — exactly the situation the badge exists for.

The wait badge is the one clock whose VALUE is not a duration of something that happened: it counts
up from `VisualChatMessage.FirstTokenWaitStartedAtUtc` (stamped by `CreateStreaming`) and is shown
only while `IsAwaitingFirstToken` holds — streaming, not retrying, and carrying nothing yet
(`ConversationSession.IsEmptyAssistant`, the same rule the wire filter uses). The first payload ends
it, and the component is disposed with the badge.

## A collapsed `Details` is not in the DOM

`MessageContent` and `SubAgentView` pass `RenderContentWhenCollapsed="false"`, so a collapsed
reasoning section renders **no body at all** — no `MarkdownBlock`, no `marked.parse`, no
`innerHTML`.

This is the difference between "hidden" and "absent". `grid-template-rows: 0fr` hides the body
visually but keeps it in the tree and keeps updating it, which turned every reasoning token into a
full markdown parse plus a DOM replacement of the whole subtree (O(n²) per answer) and destroyed
any text selection inside it.

`Details` re-enables the body for `CollapseAnimationMs` (320 ms) after a collapse (`_bodyPinned`),
because unmounting the body at once kills the closing animation.

## Markdown is gated while streaming

`MarkdownBlock` renders on a hybrid gate while `IsStreaming` is set:

| Gate | Value | Reason |
|------|-------|--------|
| `StreamingRenderGrowthChars` | 100 | a growth-based gate keeps the visible tail fresh without parsing per token |
| `StreamingRenderMaxDelayMs` | 120 | the time-based half bounds latency, so a slow trickle still updates |

The last render before the stream ends is unconditional: `IsStreaming` going false always renders,
otherwise the closing tokens would be lost.

A write that FAILED must not be remembered as done. The "rendered" state is committed BEFORE the
interop call — the call is asynchronous, so the gate must see the new baseline immediately or every
token of a burst would pass `DueForRender` while the round trip is in flight — and rolled back when
the call throws: left committed, the failure marked the text as already on screen and `ShouldRender`
then vetoed every later render because `Content == _renderedContent` — the tail stayed missing for
good. The rollback goes to the last CONFIRMED text (two writes can fail in a row, and the second
one's "previous" is the first one's unconfirmed claim) and is keyed by a generation counter, not by
the text, because two renders can carry the same string instance. Cancellation counts as a failure:
the write did not happen either.

The scope is a THROWN call, not a missing element: the JS side returns silently when the element is
not in the DOM (`if (!element) return`), so that case still ends as a successful interop and is not
rolled back. `ToolBashCommand` and `ToolCreateNewFile` keep the same highlight cache and roll it back
to the previous value on a throw (no generation counter — their writes are serialised by the single
WASM thread in practice).

**The whole text is parsed, never a chunk.** Incremental chunked parsing was tried and rejected:
numbered and nested lists break whenever a chunk boundary falls inside them, and a markdown
document is not a concatenation of independently parseable pieces. The gate above is the
replacement for it, and it is why `marked.parse` cost (0.7–4.4 ms for 2–128 KB) never had to be
optimised.

## Mermaid is configured per theme, not per render

`markdown-renderer.js`:

- `ensureMermaidTheme()` calls `window.mermaid.initialize(...)` only when the theme actually
  changed (`mermaidThemeApplied`). It used to run on every render — i.e. once per token for any
  message containing a diagram — and it reconfigures the whole library.
- `querySelectorAll('.mermaid')` runs only when the text contains a mermaid fence. Scanning the
  block is a full subtree query and the common streaming case has no diagram at all.
- Rendered SVGs are cached by content (`mermaidCache`), so re-rendering the same diagram is a
  lookup, not another `mermaid.render`.

## Sub-agent streams: coalesce at the source

A branch raises `SubAgentMessage.StateChanged` on every reasoning and content token, and every
subscriber re-renders. Two subscribers exist (`SubAgentView` and the owning `ToolCallBlock`), so the
cost doubled and drowned the WASM sync queue.

The fix is layered, and each layer is needed:

1. **One `Throttle` per run, owned by the orchestrator** (`SubAgentUiIntervalMs` = 100 ms,
   leading mode): token-rate `NotifyStateChanged` calls are coalesced into ~10 events/s for **all**
   subscribers at once. Structural changes — attach, finish, approval, retry — fire directly and are
   never delayed.
2. **`ThrottledComponentBase` on `ToolCallBlock`** with a structural-only `HasChanges`
   (approval status, sub-agent count, result). A token mutation is vetoed; a structural change
   renders immediately.
3. **`@key="tc.Id"` on the `ToolCallBlock` loop in `SubAgentView`**: positional diffing otherwise
   attaches a block's component state to a different tool call when the list changes.
4. **`ToolCallBlock` re-keys its subscription in `OnParametersSet`** when the `ToolCall` parameter
   is replaced, so a block reused for a new call does not keep listening to the old one.

`Throttle` (`UIBlazor/Utils`) is the single trailing-guarantee primitive behind all of this, the
settings autosave and `ThrottledComponentBase`. Its two load-bearing contracts: `Dispose`/`Reset`
**drop** a scheduled trailing fire (the final state is not delivered), and only the trailing path of
`FireTrailingAsync` owns the CTS (`Notify`/`Reset`/`Dispose` only `Cancel` it).

## The header usage strip is gated by a snapshot

`UsageIndicators` subscribes to `ChatService.SessionChanged`, and `TotalTokens` raises
`PropertyChanged` on **every streamed delta**. Ungated, the strip rebuilt its list, formatted N
tooltips and made Radzen recompute N SVGs per token — the exact anti-pattern this document exists
to prevent.

It now inherits `ThrottledComponentBase` and snapshots what it SHOWS (`UsageSnapshot`): the owner
instance, `TotalTokens`, `TokensToCompress`, `ContextWindow`, the provider quota, the accumulated
prompt-cache hit, the tool-call count, and — for a branch — the token budget and the iteration
counters. A delta
that changes none of them renders nothing.

The SAME component serves the chat header and a sub-agent header (`SubAgent` parameter). Two
consequences:

- **The owner is part of the snapshot.** Two branches may report identical numbers, so the
  snapshot alone cannot tell them apart — the `SubAgent` reference is compared separately, or the
  render would be vetoed while the DOM still showed the previous branch.
- **A branch does NOT listen to the main session.** `ChatService.SessionChanged` is subscribed only
  while the strip reports on the main chat; a branch has its own session and its own
  `StateChanged`. Keeping the main subscription in branch mode would fire on every token of the
  main agent for a strip that cannot change — the listener multiplication this document warns
  about.

Two details are load-bearing:

- **The strip is rebuilt in `OnRendered`, not in `HasChanges`.** The base class calls `OnRendered`
  only when the render is actually allowed, and there is no await between it and
  `BuildRenderTree`. A rebuild inside `HasChanges` would be lost on the throttled path: the
  deferred render returns true without asking `HasChanges` again, so the tree would be built from
  a strip assembled from an older state while the snapshot claimed the newer one.
- **`OnInitializedAsync` builds it once.** The FIRST render never calls `ShouldRender`
  (`ComponentBase` short-circuits on `_hasNeverRendered`), so without that call the header showed
  an empty div until the first session event.

The tool-call count is cached by the session INSTANCE plus `Revision` plus the trailing message's
call count: `Revision` is a per-instance counter, so a session loaded from a file starts at 0
again and a key without the reference answered the previous session's number. The trailing count
itself is O(1) (`ConversationSession.GetLastMessageToolCallCount` reads `Messages[^1]`) —
`GetLastOrDefaultMessage` with a constant predicate is a full walk of the list, so using it as the
cache key would have replaced one per-token scan with another.

The strip renders with `@key` on a stable key (`compress`, `context`, `budget`, `iterations`,
`cache`, `limit:{type}`, `ratelimit`, `tools`): the list changes COMPOSITION (provider quotas come
and go with every response; the cache indicator appears once and then only changes its numbers),
and positional diffing would attach one gauge widget to a
different indicator. The key must not carry the numbers — a tooltip-derived key would change on
every render — and it must not carry the ARRAY INDEX either: a provider that drops or reorders a
quota would hand `limit:0:request` to a different indicator. A repeated type gets
`limit:{type}#2`, `#3`… because two identical keys make Blazor throw.

## Measurements

Session of 490 messages / 170k context, DevTools, before the gates:

| State | FPS |
|-------|-----|
| Idle | 120 |
| Scroll, no stream | 30 |
| Stream running (reasoning) | stalls, clicks freeze |
| Scroll + stream | **3–7** |

| Measurement | Result | Conclusion |
|---|---|---|
| DevTools profile, 2500 ms | rendering 1400, scripting 700, system 300 | fix DOM rebuild, not call frequency |
| `marked.parse` on 2 / 8 / 32 / 128 KB | 0.71 / 0.57 / 1.29 / 4.35 ms | parsing is cheap; it was never the stall |
| `content-visibility: auto` on messages | FPS unchanged (30), scroll broke | the cost was not off-screen layout |

## Rejected: `content-visibility`

`content-visibility: auto; contain-intrinsic-size: auto 200px` on `.rz-chat-message` was tried and
is closed. It keeps every component in the tree and every markdown block still runs its interop —
the actual blocking cost is paid in full — while the fixed `contain-intrinsic-size` fights
`overflow-anchor`: before the first measurement the element is a 200 px placeholder, after it the
real height, and the anchor recomputes on every such change. With message heights that vary by
markdown, code and diffs the scroll jumped. Off-screen elements also stop existing for
`scrollToMessage`, `querySelector` and Ctrl+F.

The window ([message-window.md](message-window.md)) is the variant that removes work instead of
hiding it.

## Known remaining costs

Not fixed, and each needs a measurement before it is worth code:

- **`message.Content = response.ToString()` per delta** — O(n²) allocations in WASM; the fix is an
  incremental append.
- **Tool-call arguments are processed 3× per chunk** — string concat (`MapDelta`), parse per chunk,
  re-serialise (`AccumulateToolCall`), then parse again in the loop.
- **Lazy allocations** — `ChatDelta` per update even when the update maps to null, `List<AIContent>`
  per chunk including ignored Responses events.

## Related

- Load-time cost, the fold, the transcript snapshot cache: [message-window.md](message-window.md)
- Where a token comes from, and who closes the message: [agent-turn-loop.md](agent-turn-loop.md)
