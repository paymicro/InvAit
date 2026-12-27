# The single invariant

> Before every LLM turn the request is rebuilt from the session. There is no cached history.

`ChatService.GetTurnCompletionsAsync` does exactly four things:

1. `resultCapture.Reset()` — a turn starts from a clean per-call state.
2. `systemPromptBuilder.PrepareSystemPromptAsync(session.Mode)` — cached, see
   [prompt-cache.md](../session-and-context/prompt-cache.md#system-prompt-cache).
3. `session.BuildWire(systemPrompt, contentFilter, live)` — the validated request history.
4. One gateway call, streamed outwards. **No tool execution.**

Everything that makes an agent "agentic" — approving a tool, running it, appending its result,
deciding to continue — belongs to the caller.

## Who is the caller

Two callers, same shape:

| Caller | Loop | Entry point |
|--------|------|-------------|
| Main agent | `AIChat.RunTurnsAsync` | user sends a message |
| Sub-agent branch | `AfSubAgentOrchestrator.RunBranchAsync` | `delegate_task` tool call |

Each iteration:

```
check compression → build wire → stream one turn → collect tool calls
      → approve + execute → append results → repeat
```

The main agent's iteration body is `RunSingleTurnAsync`; the branch's is `RunBranchTurnAsync`.
Both own a per-turn message, both own the retry protocol of that turn, and both close the message
in a `finally`.

```mermaid
flowchart TD
    A[check compression gate] --> B[build wire from session]
    B --> C[stream ONE turn]
    C --> D{tool calls}
    D -->|none| E{new user message}
    E -->|no| F[run ends]
    E -->|yes| A
    D -->|yes| G[approve and execute batch]
    G --> H[append results to session]
    H --> I{iteration cap}
    I -->|reached| F
    I -->|not reached| A
```

## What must not come back

Two shapes are forbidden, and both were shipped once:

1. **A frozen wire history.** A caller that builds a request list once per run and appends to it
   makes compression, message edit, message deletion and an interject invisible to the model until
   the next run — they mutate the session, not the copy.
2. **Tool execution inside the gateway.** Approving, running and appending a result inside the call
   that streams the turn forces every later mechanism to be indexed against the loop's own state:
   which calls were already executed, what the turn start was, whether the compression gate already
   fired, whether an empty placeholder was hidden. Each index is a second source of truth against
   the session, and each one produced a user-visible bug when it drifted.

Rebuilding the request per turn removes the second source of truth instead of synchronising it.
Consequences when editing:

- A mutation is picked up by the **next** turn. That is the contract, not a delay to work around.
- Nothing needs to be invalidated after an edit. If you find yourself writing invalidation logic,
  the cached thing should not be cached.
- `VisualChatMessage` objects are the single source of truth, and `BuildWire` **mutates them**
  (orphan tool-call stubs) so the UI shows the same stubbed result the model sees.
