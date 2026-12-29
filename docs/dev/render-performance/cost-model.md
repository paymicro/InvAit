# The cost model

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

One listener per token, every later stage skippable; a listener added here multiplies the token rate by its subscribers.

## Message-level notification, not a parent re-render

`VisualChatMessage.Changed` is raised on the mutated message; `ChatMessageView` subscribes to its own (`OnParametersSet`, reference-checked, unsubscribed in `Dispose`), so a token repaints **one** bubble.

Through the parent, every delta re-rendered `AiChat` and called `ShouldRender` on **every** message — ~24500 calls/s at 50 tokens/s over 490 messages, plus a fresh copy of the message list per render; FPS 3–7.

- **Never raise a session-level "changed" event per token** — those are for structural changes (add, remove, collapse), keyed by `ConversationSession.Revision`, and the transcript snapshot cache's key ([rendering.md](../message-window/rendering.md#the-transcript-snapshot-cache)).
- **A `ShouldRender` override must include everything the component shows.** The transcript snapshot bug (regenerate: `RemoveMessage` + `AddMessage` in one batch leaves the count unchanged) is the same failure a level up.
- **View state is part of change detection.** A click changing no model field must still render: `SubAgentView` keeps `_viewStateChanged` (reset in `OnRendered`) in `HasChanges`, raised by `RequestViewRender()`. A model-only verdict showed the interject input only on the branch's next token — the old workaround bumped `Revision` for a pure view change, lying to the model.
- **So is every number the component DISPLAYS, even when no message carries it.** The sub-agent badges (`IterationsUsed`, `ToolCallsUsed`, `TotalTokens`) and stop line (`StopReason`) change at a turn boundary, bumping `Revision` only: `HasChanges` saw no new message or status change, so `ShouldRender` vetoed. Same for the markers `ChatMessageView` compares (a tool call's `ApprovalStatus`, whether it has a result, `ArgumentsOpen`, the arguments LENGTH) and badge visibility (`IterationsUsed`/`IterationLimit > 0`, `TotalTokens`/`TokenBudget`, `ToolCallsUsed > 0`, `TimeLimitSeconds > 0`). `Timings` and `Model` are NOT in that list, though `ChatMessageView` shows both: plain properties with no notification, repainted only because a timings write always happens while `IsStreaming` (or in the `finally` that clears it); a mutation outside a stream needs its own comparison.
- **The snapshot comes from the state the render tree is BUILT from, never from `OnAfterRender`.** The DOM update is an `await`, so a delta landing there is already in the model: `OnAfterRender` snapshotted the NEW content and the CLOSED stream, cleared the one-shot flags (`_renderRequested`, `VisualChatMessage.IsShouldRender`), and `ShouldRender` vetoed the requested render. Unrecoverable: `MarkdownBlock` takes its text as a parameter, so a parent render that never happens leaves the block on the old text — the main agent's last chunks missing while the session file was complete. `ChatMessageView.CaptureRenderedState` therefore runs from `ShouldRender` (only on a "render" verdict): no `await` before `BuildRenderTree`, so it cannot see a mutation the tree did not, and a notification arriving AFTER the build sets the flags again. `ThrottledComponentBase` subclasses (`ToolCallBlock`, `SubAgentView`) work this way: `HasChanges`/`OnRendered` run synchronously inside `ShouldRender`. The FIRST render never asks `ShouldRender` (ComponentBase skips it while the component is unrendered), so the snapshot is taken once from `OnParametersSet` too; else the first parent cascade after mount re-renders every bubble of the window. Trade-off: a render aborted by an exception in `BuildRenderTree` has consumed the snapshot and the flags — the bug this rule prevents.
- **A field written OUTSIDE the render cascade needs its own notification, not a better `ShouldRender`.** `HasChanges` is consulted only when something renders the component, and a parent cascade delivers nothing mid-batch: `ToolCallHandler` writes results from the batch loop and `ExecuteToolBatchAsync` renders in its `finally`, after the WHOLE batch. A call finishing while a sibling still waited for approval had no render — its `ToolCallBlock` stayed on the «still running» branch (spinner and countdown in its header) while `ToolTimeoutBadge` showed the measured duration. `ToolCall.Changed` is that notification, raised by the `Result` setter and the two clock stamps; the owning block and the badge both subscribe — as in `ToolCall.SubAgentsChanged` (the renderer skips unchanged-parameter components). A notification on a mutation the component does not show is harmless but must stay gated: a start stamp raises it and `HasChanges` vetoes. A payload snapshot compares the **instance**, not "is it present": compression replaces a long `ToolResult` with a note, and the old `Result is not null` flag made that render a no-op.
- **A header line built from the arguments must reuse the parse the block already paid for.** `ToolCallBlock` keeps one `JsonDocument` per distinct arguments string (`ArgsDocument`) for its own argument reads; the collapsed header's summary (`ToolCallSummary.Build(toolName, root)`) reads that SAME root. Going through `JsonUtils.DeserializePartialAnonymousType` instead would repair and parse a 100 KB `content` a second time on every streamed chunk, for a line the CSS may well be ellipsing away. The string overload exists for callers with no document (`JsonUtils.RepairPartial` + one `JsonDocument.Parse`), not for the view.

## Testing a view-state render: bUnit JSInterop is Strict

`SubAgentView` finishes the reveal in `OnAfterRenderAsync` (`scrollSubAgentToBottom` on new messages, `focusSubAgentInput` on the interject reveal). bUnit's `BunitJSInterop` defaults to `JSRuntimeMode.Strict`, so **every** identifier a component calls needs a `SetupVoid`. A missing setup throws `JSRuntimeUnhandledInvocationException` out of the render pipeline; `WaitForAssertionAsync` races it against its predicate, passing locally and failing on CI (`Interject_InputAppearsOnClick_WithoutAnyBranchActivity`).

- **Register the whole cosmetic surface of the component in the fixture constructor.** `JSInterop.Mode = JSRuntimeMode.Loose` is the alternative for pure cosmetics (`MessageListViewTests`, `ToolBashCommandTests`); a fixture that *does* assert invocations stays Strict.
- **Assert the interop you registered.** A setup nobody asserts turns a dropped call into a silent pass: the reveal test also asserts `focusSubAgentInput` once with the branch id, so removing the focus call fails the test.
