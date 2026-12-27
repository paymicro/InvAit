# IChatService

The boundary between the UI/orchestration layer and the LLM stack. Two callers depend on it: the
main agent (`AIChat`) and the sub-agent orchestrator (`AfSubAgentOrchestrator`).

## Members

### `Session`

The session the user is currently looking at. A **run never reads this property**: a run is pinned
to the session it started in, and `NewSessionAsync` is blocked while a run is active. Everything
that mutates during a run takes a `ConversationSession` argument instead.

### `GetTurnCompletionsAsync(session, live, tools, capture, ct)`

Streams exactly **one** LLM turn. See [agent-turn-loop.md](agent-turn-loop.md).

- `live` — the message the caller is about to write into; excluded from the request by reference.
- `tools` — explicit tool list (a sub-agent branch always passes its own). `null` resolves the
  enabled tools of the session's **current** mode, which is what makes a `switch_mode` take effect
  on the next turn.
- `capture` — reset at entry, filled during the turn.
- Executes **no** tools. Tool calls flow outwards through `capture.AccumulatedToolCalls`.

### `ProcessStreamAsync(message, deltas, callbacks..., capture, ct)`

Applies the deltas of one turn to one message: content and reasoning appended monotonically, tool
calls mirrored, timings stamped, and the message **always closed** (`IsStreaming = false`) — on
success, on cancellation and on failure. A message left streaming is filtered out of `BuildWire`
and freezes on screen.

Callbacks: `onToolCallsUpdate` (calls are ready to render), `onStateChange` (something changed,
re-render). `onStateChange` also fires for updates with no payload (a usage-only chunk, a legacy
turn marker), where nothing else is rendered. A reasoning-only delta IS payload-bearing: it takes
the normal path and reaches the UI through the same callback - that is the only signal it
produces. There is no per-delta content callback: the service accumulates `Content` itself and the
message renders straight from it.

### Timings of a turn

All timing maths lives in `MessageTimingsCalculator.Apply(timings, capture, elapsedMs, firstTokenMs)`
and nowhere else. The badge is the user's only evidence of model speed, so the contract is explicit
and unit-tested (`MessageTimingsCalculatorTests`):

- `Total` — wall clock of the whole turn, including the wait for the first token.
- `FirstToken` — that wait alone. It is latency, not generation: a provider that queues for 3 s did
  not generate anything for 3 s.
- `Tokens` — the FULL generation (answer **and** reasoning). How much of it lands in the context is
  `ConversationSession.TotalTokens`, which excludes reasoning.
- `TokensInSec` — `Tokens` over the **generation window** (first token → last token). The rule that
  keeps the number meaningful: **the tokens counted must be the tokens timed**. The window starts at
  the first token of any kind, so reasoning tokens are covered by the time they actually took.
- The window has a floor of 50 ms only to keep the division finite when the whole answer arrives in
  one delta. A floor of one second used to under-report every sub-second answer by exactly the token
  count, and short answers are the common case.
- `CachePercent` — the prompt-cache share of **this turn's** request (0..100), or `null` when the
  provider reported no `cached_tokens`. It is read from the turn's staging slot
  (`CompletionsResult.PromptCache`), so the LAST usage report of the turn wins and a regenerated
  message cannot keep the previous attempt's number. Per MESSAGE, not per session: the session keeps
  its own accumulated total (`ConversationSession.PromptCache`, a `long` running sum — see
  [usage.md](llm-transport/usage.md#what-the-provider-reports-about-consumption)).
  `ChatMessageView` renders it as a badge only when it is **> 0**: a provider answering "0 cached
  tokens" says "the cache did not help", and a 0% badge on every message would read as "this
  provider does not report it at all". The badge is deliberately NOT under the first-token gate the
  other timing badges sit behind: a fully cached prompt is exactly what produces the shortest TTFT,
  so gating it there would hide the badge precisely where it is most informative. Its tooltip uses
  its own resource (`UsageCachedTokensMessage`) because the header gauge shows a DIFFERENT quantity
  — the session total — and the two must not be labelled identically.

### `NeedsCompression(session)` / `CompressSessionAsync(...)`

`NeedsCompression` is a pure check: `TokensToCompress > 0 && session.TotalTokens > TokensToCompress`.
The caller decides *when* to ask; the service does not compress on its own.

`CompressSessionAsync` has three overloads — current session, explicit session (branches), and a
capture-taking variant. All collapse the history in place and re-arm `TotalTokens`. Details:
[compression.md](session-and-context/compression.md#compression).

### `CompressionStarted` / `CompressionCompleted`

`CompressionStarted` fires before the summary request; `CompressionCompleted` fires after the
history was rewritten, for **every** path (manual `/compress`, the mid-run gate, a sub-agent branch).
The main chat has no other indicator for the invisible paths, so a missing event looks like a frozen
UI.

### `GetCompletionsAsync(capture, ct)`

Convenience wrapper over `GetTurnCompletionsAsync` for the current session, no live message, tools
resolved from the mode. The caller still owns the turn cycle.

### `SaveSessionAsync` / `LoadSessionAsync` / `NewSessionAsync` / `DeleteSessionAsync`

Persistence. Autosave is an invariant of the session model, not a duty of callers: structural
mutations mark the session dirty and a coalescing pump writes it. `SaveSessionAsync` forces an
immediate flush. A session is one JSON file (see [session-storage.md](session-storage.md)); the
service serialises it and hands the string to `ISessionStore`, so the file format and the session
format cannot drift apart. A failed write leaves the session dirty **and re-arms the pump**: the
debounce that led to the write is already cancelled, so a dirty flag alone would wait for the next
user action. The retry is bounded and backed off (750 ms → 12 s, `MaxSaveRetries` = 5) — a
permanently broken storage must not turn the pump into a busy loop. A successful write or a real
mutation resets the streak.

`LoadSessionAsync` also runs `PurgeLegacyEmptyTurns`, so a session written by a build that left
empty turn bubbles behind is cleaned on the way in. The purge happens in memory only: the cleaned session is
persisted by the autosave pump, never by a synchronous full re-serialisation inside the load path.
A multi-megabyte `setItem` on the single WASM thread was one of the blocking points behind
`RenderProcessUnresponsive` (see [message-window.md](message-window.md)).

### `GetRecentSessionsAsync(count)`

Recent session summaries, cached in memory, ordered by `CreatedAt` — the date of the session's FIRST
MESSAGE (not the moment the chat was opened; see
[session-storage.md](session-storage.md#the-date-shown-in-the-list-is-the-first-message-not-the-moment-the-chat-was-opened)).
A session is removed only when it has **no messages at
all** — NOT when it has no user message: compression collapses the start of the conversation into an
assistant summary and the user can delete their own first message, so a session with work in it can
have no `user` message left (that condition used to destroy real history). The preview is the first
user message with text, else the first message of any role with text, technical notes skipped —
computed by ONE helper (`BuildPreview`) shared with `UpdateSessionCache`, so a save cannot overwrite
the preview a listing just produced. Each summary also carries `Workspace` — the folder the session
worked in, copied from the session file (empty for old files). Both this and `LoadSessionAsync` run
the one-time `localStorage`
→ file migration first (idempotent, no flag: the signal is the presence of `session_*` keys). See
[session-storage.md](session-storage.md#what-counts-as-a-session-worth-keeping).

### `CurrentWorkspace` and `WorkspaceChanged`

The folder the IDE is working in RIGHT NOW: `WorkspacePath.Normalize` over
`IContextService.CurrentContext.SolutionPath`, empty while the context has not arrived. It is the
IDE's folder and NOT the current session's `Workspace` field — a session may have been started in
another solution, and highlighting the list by the session's own value would lie after a switch.

The event is raised only on a REAL change, compared by `WorkspacePath.ComparisonKey` (separators
and case folded): the context is pushed on every document switch, and a same-folder push spelled
`C:\Repo` and `C:/Repo` must not repaint the picker. `ChatService` also stamps the workspace into
the current session on every context push (`StampWorkspace`, three gates — see
[session-storage.md](session-storage.md#the-workspace-the-session-worked-in)).

### `Options`

The active `ConnectionProfile`. A getter over `IProfileManager.ActiveProfile`.

## Invariants

| Invariant | Why |
|-----------|-----|
| A run never reads `Session` | a run must not follow the user into another session mid-flight |
| `ProcessStreamAsync` closes the message in `finally` | an open message vanishes from the wire and freezes in the UI |
| `GetTurnCompletionsAsync` executes no tools | the tool loop inside the gateway is what made between-turn mutations invisible |
| `TotalTokens` is assigned from provider usage, never accumulated | provider usage is the whole context, so adding double-counts |
| Compression events fire for every path | the invisible paths have no other UI signal |

## Test seams

Two `internal` properties let a test replace the transport without re-implementing the service:

- `ChatGateway` — the per-turn seam.
- `CompressionGateway` — the summary request.

Both default to the same `AfCompletionsAdapter`. Tests that observe a *request* set these; tests
that observe a *failure* keep the real adapter and point the profile at a fake endpoint
(`WireScriptedChatService`, `ScriptedChatService`, `RecordingChatService` in `UIBlazor.Tests`).
