# A collapsed `Details` is not in the DOM

`MessageContent` and `SubAgentView` pass `RenderContentWhenCollapsed="false"`, so a collapsed reasoning section renders **no body at all** — no `MarkdownBlock`, no `marked.parse`, no `innerHTML`. `grid-template-rows: 0fr` hides it visually but keeps it in the tree and updating it: every reasoning token became a full markdown parse plus a DOM replacement of the subtree (O(n²) per answer), and any text selection inside it was destroyed.

`Details` re-enables the body for `CollapseAnimationMs` (320 ms) after a collapse (`_bodyPinned`); unmounting at once kills the closing animation.

## Markdown is gated while streaming

`MarkdownBlock` renders on a hybrid gate while `IsStreaming` is set:

| Gate | Value | Reason |
|------|-------|--------|
| `StreamingRenderGrowthChars` | 100 | a growth-based gate keeps the visible tail fresh without parsing per token |
| `StreamingRenderMaxDelayMs` | 120 | the time-based half bounds latency, so a slow trickle still updates |

The last render before the stream ends is unconditional — `IsStreaming` going false always renders, or the closing tokens are lost.

A write that FAILED must not be remembered as done. "Rendered" is committed BEFORE the interop call (the call is asynchronous, so the gate must see the new baseline at once, or every token of a burst passes `DueForRender` while the round trip is in flight) and rolled back on a throw: left committed, the failure marked the text as on screen and `ShouldRender` vetoed every later render because `Content == _renderedContent`, so the tail stayed missing for good. The rollback goes to the last CONFIRMED text (two writes can fail in a row, and the second one's "previous" is the first one's unconfirmed claim) and is keyed by a generation counter, not the text, because two renders can carry the same string instance. Cancellation counts as a failure: the write did not happen either.

The scope is a THROWN call, not a missing element: the JS side returns silently when the element is not in the DOM (`if (!element) return`), so that case ends as a successful interop and is not rolled back. `ToolBashCommand` and `ToolCreateNewFile` keep the same highlight cache and roll it back to the previous value on a throw (no generation counter — their writes are serialised by the single WASM thread).

**The whole text is parsed, never a chunk.** Incremental chunked parsing was tried and rejected: numbered and nested lists break whenever a chunk boundary falls inside them, and a markdown document is not a concatenation of independently parseable pieces. The gate above replaces it, which is why `marked.parse` cost (0.7–4.4 ms for 2–128 KB) never had to be optimised.

## Mermaid is configured per theme, not per render

`markdown-renderer.js`:

- `ensureMermaidTheme()` calls `window.mermaid.initialize(...)` only when the theme actually changed (`mermaidThemeApplied`). It used to run on every render — once per token for any message with a diagram — reconfiguring the whole library.
- `querySelectorAll('.mermaid')` runs only when the text contains a mermaid fence: scanning the block is a full subtree query and the common streaming case has no diagram.
- Rendered SVGs are cached by content (`mermaidCache`), so re-rendering the same diagram is a lookup, not another `mermaid.render`.

## Sub-agent streams: coalesce at the source

A branch raises `SubAgentMessage.StateChanged` on every reasoning and content token, and every subscriber re-renders. Two exist (`SubAgentView` and the owning `ToolCallBlock`), so the cost doubled and drowned the WASM sync queue. The fix is layered, each layer needed:

1. **One `Throttle` per run, owned by the orchestrator** (`SubAgentUiIntervalMs` = 100 ms, leading mode): token-rate `NotifyStateChanged` calls coalesce into ~10 events/s for **all** subscribers at once. Structural changes — attach, finish, approval, retry — fire directly, never delayed.
2. **`ThrottledComponentBase` on `ToolCallBlock`** with a structural-only `HasChanges` (approval status, sub-agent count, result): a token mutation is vetoed, a structural change renders immediately.
3. **`@key="tc.Id"` on the `ToolCallBlock` loop in `SubAgentView`**: positional diffing otherwise attaches a block's component state to a different tool call when the list changes.
4. **`ToolCallBlock` re-keys its subscription in `OnParametersSet`** when the `ToolCall` parameter is replaced, so a block reused for a new call stops listening to the old one.

`Throttle` (`UIBlazor/Utils`) is the single trailing-guarantee primitive behind this, the settings autosave and `ThrottledComponentBase`. Its two load-bearing contracts: `Dispose`/`Reset` **drop** a scheduled trailing fire (the final state is not delivered), and only the trailing path of `FireTrailingAsync` owns the CTS (`Notify`/`Reset`/`Dispose` only `Cancel` it).
