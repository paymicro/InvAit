# Main session only

Sub-agent branches are **not** windowed. They render inside `SubAgentView`, which owns their lifetime,
their head (the task) and their live tail; an orchestrator iteration cap bounds their growth, and the
user watches a branch precisely where the window would divide it. Windowing a branch would hide the
two ends it consists of.

If a branch ever grows unbounded, give `SubAgentView` its own plan — do **not** reuse
`MessageListView`: its `_prepared` set is keyed by message id and assumes sole ownership of the
presentation state of the messages it renders.

## Lazy presentation preparation

`PrepareMaterialised` runs `MessagePresentation.Prepare` only over `MaterialisedIndices(plan)`,
tracked in a `_prepared` set of message ids, never twice for the same message. Two load-bearing
invariants follow:

- **`Prepare` must stay idempotent.** A message revealed later is prepared on its first render; a
  revealed message must look exactly like the same message did at the tail.
- **`Prepare` must never be re-run.** It resets `IsExpanded`, silently collapsing a bubble the user
  expanded — the cheapest place to break "one long answer stays collapsed" without touching chat code.

`ToolResult.DisplayName` resolution lives here (not at load time) for the same reason: after a reload
`DisplayName` is empty because it is `[JsonIgnore]`, and a revealed message must not render a blank
result header. A `SessionId` change clears `_prepared`, the revealed pages and the pin.

## The transcript snapshot cache

`AiChat.GetMessagesSnapshot` caches the list it hands to `MessageListView`, keyed by
`(session instance, ConversationSession.Revision)`. The list is otherwise copied on every frame — a
measurable cost at 500 messages, and it makes the windowed view look like a different list per pass.

**The key must be the revision, never the message count.** A count cannot distinguish a replacement
from a no-op, and Blazor batches every `StateHasChanged` of one event handler into a single render:

```mermaid
flowchart LR
    C[click Regenerate] --> R[RemoveMessage old answer]
    R --> A[AddMessage new turn]
    R --> B[batched render sees N - 1]
    A --> B
    B --> K{key = count}
    K -->|equal N| S[stale list old answer stays]
    K -->|Revision grew| F[fresh list correct]
```

Regenerate is that shape: the last assistant message is removed and the new turn message added in one
handler, so the render sees "N messages" before and after. With a count key the cache answers with the
pre-change list — the deleted answer stays on screen while the response streams into a bubble not in
the DOM, and the transcript catches up only on the *next* structural change (the "+1 message" a user
observes). `Revision` is monotonic and bumped by every structural mutation (`AddMessage`,
`RemoveMessage`, `SetMessages`, `CollapseMessages`, `UpdateMessage`, `PurgeLegacyEmptyTurns`), so a
net-zero replacement still invalidates.

Content changes are deliberately NOT in the key: they mutate `VisualChatMessage` in place, the cached
list holds the same instances, and per-token repaints go through `VisualChatMessage.Changed` (see
[lazy presentation preparation](#lazy-presentation-preparation) and `ChatMessageView`). A new cache of
the same kind must use a monotonic version too — a size, a count or a timestamp of "what got added" is
the bug above.
