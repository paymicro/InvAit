# The header usage strip is gated by a snapshot

`UsageIndicators` subscribes to `ChatService.SessionChanged`, and `TotalTokens` raises `PropertyChanged` on **every streamed delta**. Ungated, the strip rebuilt its list, formatted N tooltips and made Radzen recompute N SVGs per token.

It inherits `ThrottledComponentBase` and snapshots what it SHOWS (`UsageSnapshot`): the owner instance, `TotalTokens`, `TokensToCompress`, `ContextWindow`, the provider quota, the accumulated prompt-cache hit, the tool-call count, and — for a branch — the token budget and the iteration counters. A delta changing none of them renders nothing.

The SAME component serves the chat header and a sub-agent header (`SubAgent` parameter):

- **The owner is part of the snapshot.** Two branches may report identical numbers, so the `SubAgent` reference is compared separately — else the render is vetoed while the DOM still shows the previous branch.
- **A branch does NOT listen to the main session.** `ChatService.SessionChanged` is subscribed only while the strip reports on the main chat; a branch has its own session and its own `StateChanged`. In branch mode it would fire on every token of the main agent for a strip that cannot change.

Two details are load-bearing:

- **The strip is rebuilt in `OnRendered`, not in `HasChanges`.** The base class calls `OnRendered` only when the render is allowed, and there is no await between it and `BuildRenderTree`. A rebuild inside `HasChanges` is lost on the throttled path: the deferred render returns true without asking `HasChanges` again, so the tree would be built from a strip assembled from an older state while the snapshot claimed the newer one.
- **`OnInitializedAsync` builds it once.** The FIRST render never calls `ShouldRender` (`ComponentBase` short-circuits on `_hasNeverRendered`), so without it the header showed an empty div until the first session event.

The tool-call count is cached by the session INSTANCE plus `Revision` plus the trailing message's call count: `Revision` is per-instance, so a session loaded from a file starts at 0 again and a key without the reference answered the previous session's number. The trailing count itself is O(1) (`ConversationSession.GetLastMessageToolCallCount` reads `Messages[^1]`) — `GetLastOrDefaultMessage` with a constant predicate is a full walk of the list, so using it as the cache key would replace one per-token scan with another.

The strip renders with `@key` on a stable key (`compress`, `context`, `budget`, `iterations`, `cache`, `limit:{type}`, `ratelimit`, `tools`): the list changes COMPOSITION (provider quotas come and go with every response; the cache indicator appears once then only changes its numbers), so positional diffing would attach one gauge to a different indicator. The key must not carry the numbers — a tooltip-derived key changes on every render — nor the ARRAY INDEX: a provider that drops or reorders a quota hands `limit:0:request` to a different indicator. A repeated type gets `limit:{type}#2`, `#3`… two identical keys make Blazor throw.
