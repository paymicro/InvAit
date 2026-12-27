# Constants

| Constant | Value | Rationale |
|----------|-------|-----------|
| `HeadWindowCount` | 10 | Holds the task message and the first exchange; below ~6 the head stops containing a question plus its answer. |
| `TailWindowCount` | 30 | One screen of work — the last tool batch of a run plus its assistant reply, visible without touching the plaque. |
| `GroupPageSize` | 30 | Equal to the tail on purpose: one click moves the boundary by exactly one screen, so "scroll up" never lands the reader mid-gap. |
| `MinHiddenCount` | 20 | Below this the plaque costs more attention than it saves; a 28-message chat renders whole. |

`MinHiddenCount` composes with the fold gate, easy to misread: the fold appears at
`HeadWindowCount + TailWindowCount + MinHiddenCount` = 60 messages, not 30 — until the tail window is
full there is nothing to hide.

## The protected set

`IsProtected` answers one question: **would the user have to do something inside this bubble for the
system to make progress?** If yes, the bubble stays in the DOM whatever the window maths says.

| State | Why it must stay visible |
|-------|--------------------------|
| `IsStreaming` | The user is watching the answer being written; folding it mid-run replaces live text with a plaque. |
| `ApprovalStatus == Pending` | The approve button lives in the block; folded, the run waits forever behind a plaque that does not say it is waiting. |
| `ToolCall.IsExecuting` | A running tool owns the only progress signal (the elapsed/timeout badge) the user has. |
| `ask_user` without a `Result` | The answer widget is the block; the run is parked on it. |
| Sub-agent branch `Pending` / `Running` / `NeedAction` / `Paused` | The branch is a live process rendered *inside* the parent bubble; `NeedAction` and `Paused` additionally wait for the user. |

**An approval behind the plaque is an invisible hang**: the protected scan runs *before* the
statistics — it walks from the head, stops at the first protected message and cuts the group there, so
that message becomes the first tail row. It composes with `MinHiddenCount` rather than overriding it: a
cut leaving fewer than `MinHiddenCount` hidden rows means no group and the whole history renders —
"never hide a gate" outranks "always hide the middle". Only the hidden range is scanned, so a protected
message already in the tail changes nothing — which is why `EnsureVisibleAsync` can return `true`
without expanding: a protected message pins the boundary and is already materialised. It returns
`false` only for an unknown id.

## Hysteresis: the pin around a run

`DesiredTailStart` grows monotonically with the message count, so an unpinned boundary **moves forward
and hides more** as messages arrive. During a streaming run that is wrong — the boundary would swallow
the bubble the user is reading and the scroll position would jump with it. `MessageListView` therefore
pins it at the start of a run:

1. `IsLoading` turns true → `pinnedTailStart = DesiredTailStart(count, expandedPages)`.
2. `Build` takes `min(pin, desired)`: a pin can only ever **reveal**, never hide, so a stale pin is
   always safe.
3. `IsLoading` turns false → the pin is dropped and the normal boundary applies.

### The one-page jump compromise

A run growing more than `TailWindowCount + GroupPageSize` (60 messages) beyond the pin re-pins forward
— a compromise between two failures:

- **Never re-pin** → an unbounded tail during long runs; a 300-message run ends up fully materialised,
  defeating the window exactly when it matters most.
- **Re-pin every message** → the boundary creeps forward under the reader, the original jump.

One jump per page is less disruptive than a freeze that never ends, and predictable: the reader stays
within one page of the boundary they watched.

Scroll anchoring is explicit (`captureChatScrollHeight` / `restoreChatScrollHeight`):
`.rz-chat-message` and the plaque opt out of `overflow-anchor`, so revealing rows *above* the viewport
would otherwise leave the scroll position pointing at different content.
