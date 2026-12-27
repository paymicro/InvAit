# The symptom it fixes

WebView2 reported `RenderProcessUnresponsive` on sessions of several hundred messages. Three cost
centres, all linear in the message count, all on the **single WASM thread**:

| Blocking point | Owner | Why it blocks |
|----------------|-------|---------------|
| One synchronous `BuildRenderTree` pass over the whole transcript, one `ChatMessageView` per message | `MessageListView` | No `await` in the pass: the renderer never yields, so the browser gets no slice to answer the watchdog. |
| One JS interop per markdown block: `marked.parse` of the full text plus an `innerHTML` replacement | `MarkdownBlock` | Each hop is a cross-context call; the queue drains sequentially, so 500 blocks are 500 serialised round trips behind one render. |
| Eager presentation preparation over the whole history at load: tool display-name resolution, initial expand state | `MessagePresentation` | Pure CPU on the same thread, paid *before* the first paint of a session the user may only scroll to the bottom of. |

The three multiply. Windowing removes the first and third outright and the second for every folded
message: a message not in the plan is never a component.

The fourth cost — one parent re-render per token — was answered by `VisualChatMessage.Changed` letting
one bubble repaint itself: the window bounds *load* cost, the subscription *streaming* cost
([render-performance.md](../render-performance.md)).

## The layout

```mermaid
flowchart TD
    S[session snapshot] --> P[MessageWindowPolicy.Build]
    P --> H[head rows: first 10 messages]
    P --> G[one Group row for the middle]
    P --> T[tail rows: newest 30 plus revealed pages]
    H --> R[render]
    G --> R
    T --> R
    R --> A{user action}
    A -->|show more| M[expandedPages plus one]
    A -->|scrollToMessage| E[EnsureVisibleAsync]
    M --> P
    E --> P
```

`WindowRow` carries a **real** index into the session snapshot, never a window-relative one, so
positional decisions (`IsLast`, "is this the message the user edited") keep their meaning while the
middle is gone — what a naive `index`-based fold breaks.

### Why the head is always visible

The head is where a task starts and the only part of a long history read out of order; hiding ten
bubbles to save ten of render is a bad trade, and "show earlier" above it has nowhere to go.

### Why the middle is folded, not deleted

A silently missing block reads as data loss (already paid for on compression), so the fold states its
own size: `N messages · K tool calls · ~T tokens`, noting the model still receives them. The plaque
is a thin divider, not a bubble, so it never reads as assistant text.

### Why one plaque row

Per-message collapsing was rejected: N toggles instead of one statement, a scroll height depending on
N pieces of state, and N components still in the tree — the cost being removed.
