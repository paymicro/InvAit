# Developer documentation

Deep documentation of the parts of this solution that are hard to reason about from a single file:
the agent turn loop, the LLM transport (timeouts, retries, error classification), the session model,
the chat service contract, the transcript's render cost and why it folds its middle — and four
documents on the tool layer, where behaviour is invisible in the UI and expensive to get wrong twice,
once per host: how long a tool may run ([tool-timeout.md](tool-timeout.md)), what the model sees of a
bash output ([bash-output.md](bash-output.md)), which line an `edit_file` search lands on
([edit-matching.md](edit-matching.md)) and which bytes the file tools write and decode — over the one
file identity they share ([file-writes.md](file-writes.md)).

`AGENTS.md` carries the architecture map and the rules that must not be broken. These documents
carry the *why*: the invariants, the failure modes they prevent, and the traps that produced them.

| Document | Answers | Update when |
|----------|---------|-------------|
| [agent-turn-loop.md](agent-turn-loop.md) | Who owns the LLM turn cycle, what happens between turns, why the loop left the gateway, what a `delegate_task` batch reports back to its parent, what the three limits of a branch stop it for, why a too-short branch answer buys another turn, and what post-execution UI side effects (e.g. opening the edited file) fire after a successful tool call | Turn-loop shape, who calls `GetTurnCompletionsAsync`, between-turn mutations, how `ToolResult.Convert` picks the text of a tool message, the shape of the batch report, a sub-agent limit, its header badge or the way it is reported, the too-short-answer reminder (`MinAnswerChars`), a post-execution side effect |
| [llm-transport.md](llm-transport.md) | Timeout ownership, retry policy, error classification, how images ride a request (paste → wire → `image_url`/`input_image`, the compression strip, the flat estimate), what the provider reports about consumption (quota, cache hit, the `AdditionalProperties` channel, the indicator thresholds), the UI trace of a failed turn, and how every ERROR becomes a technical note | Timeout ownership, retry budget, error classification, `LlmApiException`, the multimodal pipeline (`PrepareMessages`/`includeImages`, `AfMessageMapper`, a transport's image serialization, `ImageEstimateChars`), the provider-quota channel (`ProviderUsageLimits`, `PromptCacheHit`, `UsageIndicatorBuilder` thresholds), the error-note duplication (`UiErrorLogger.EntryLogged`, `TechnicalNoteKind`) |
| [session-and-context.md](session-and-context.md) | `BuildWire`, how a call's arguments are replayed to the model, compression planning, the system-prompt cache, token accounting — including what `TotalTokens` means to its two consumers | `BuildWire` validation rules, the argument dictionary (`JsonUtils.ConvertJsonElement`, a JSON `null`), compression planning, prompt cache key, `CaptureUsage`/`EstimateContextTokens`, what the sub-agent token budget measures |
| [chat-service.md](chat-service.md) | `IChatService` surface: what each member guarantees and who may call it | An `IChatService` member (add/remove/change a guarantee) |
| [session-storage.md](session-storage.md) | Where a session lives between runs: why files instead of `localStorage`, the directory the two hosts share, the id → file-name mapping and its validation, the atomic write, the four `session_*` actions, the one-time migration, and the workspace the session worked in | The storage location or format, the id validation or file-name mapping, the `session_*` actions, the migration, the retention rule, the workspace stamp or its comparison rules (`WorkspacePath`) |
| [message-window.md](message-window.md) | Why the transcript folds its middle, the protected set, the run pin, the auto-scroll on first overflow (and why the watcher is detached while the recent-sessions picker fills the container), the shared divider-row style, the plan action row, and the accepted limitations | Who is materialised in the transcript, the protected set, a window constant, the auto-scroll watcher or its lifetime (`_pickerShown` / `SyncAutoScrollWatchAsync`), the plaque/note/plan-action divider style (including the note's `TechnicalNoteKind` accent), the plan marker or its action row |
| [render-performance.md](render-performance.md) | What one streamed token costs: the per-message notification, the collapsed-`Details` body, the markdown and mermaid gates, the sub-agent throttles, the header usage strip gate, the two shared clocks (`ClockText`, `TickingClock`) and the three badges built on them, and the measurements behind them | A change-detection path: `ShouldRender`/`HasChanges`, a render gate, a throttle or a tick interval, a shared clock helper, anything that runs per streamed token |
| [tool-timeout.md](tool-timeout.md) | Who limits how long a tool may run: the three clocks, the `timeoutMs` channel rule, the client grace, the per-tool defaults, how the process tree is killed without addressing it by PID, and why the pipes are drained and stdin closed | A tool timeout: who enforces it, the `timeoutMs` payload field, a new per-tool default, the client grace, the kill mechanism (`ProcessJob`, `KillProcessTree`, `KillProcessTreeUnix`), the stream reader or stdin handling |
| [bash-output.md](bash-output.md) | What the model sees of a bash command's output: why the temp-script path is stripped, the strip-by-identity rule, and why the sanitizer lives in the host and not in the UI | Bash output shaping: the temp-script path, `BashOutputSanitizer`/`bashOutput.ts`, the temp-file naming |
| [edit-matching.md](edit-matching.md) | How an `oldStr`/`newStr` becomes a file change: the single normalisation point, the trailing-newline rule, the matching/replacement semantics, why an ambiguous edit is refused, how the batch orchestration is kept testable, how the VS Code port is kept in step, how a malformed `edits` or `files` payload is refused in words the model can act on, and what shape the `read_files` and `grep` answers take for the model | Edit matching: how `oldStr`/`newStr` becomes lines, a matching/replacement rule, the ambiguity policy, the `edits`/`dryRun` schema, the `edits` shape refusals and their wording (`EditPayload`), the `read_files` shape refusals (`ReadFilesPayload`) and the wording helpers both share (`JsonShape`), the `read_files` dedup key and answer shape (`FileContentFormatter`: `N:line`, when a `### path` header and its `(lines X-Y)` suffix appear), the shared `N:line` separator of `grep` (`ToolExecutor.GrepSearchAsync`, `search.ts`), the `replaceAll`/`dryRun` badges, the batch orchestration in `EditBatch`, a rule ported to `diffMatch.ts` |
| [file-writes.md](file-writes.md) | How encoding and line endings are decided: `.editorconfig` resolution, the one file identity that `create_file` and `edit_file` use — BOM ladder, strict-UTF-8 probe, refusal — and that `read_files` decodes through with different consequences, the majority line-break rule, byte-level `append`/`prepend`, and what the tool reports back | File writing and identity: a `.editorconfig` key or pattern rule, the encoding/line-ending policy, the identification ladder or its refusal, a write mode, its alias table (`FileWriteModeNames` in `Shared`, `parseMode` in the VS Code host), the `mode` schema, the `create_file` mode badge, the `Line endings:`/note-tail report, the read path (`decodeWorkspaceFileBytes`) |
| [version-sync.md](version-sync.md) | Where the product version lives, which files are written from it, why the rules are splices rather than re-serialisations, and why a rule that stops matching fails the build | A version site (`VersionFileRewriter.Sites`), a rewrite rule, a build hook (`SyncVersionFiles`, `prebundle`/`precompile`), or `Shared/Constants.cs` itself |

## Conventions

- **Present tense, current behaviour.** A document describes what the code does today. Anything
  planned but not implemented lives in a section titled `## Proposed` and says so explicitly.
- **Every invariant names the failure it prevents.** "Do not do X" is unreviewable; "X was done and
  it broke Y" survives a refactor of the surrounding code.
- **Code wins.** If a document and the code disagree, the code is right and the document is a bug.
  Fix it in the same change that moves the behaviour.
- **No duplicated tables.** Parameters and their defaults have one authoritative table, in the
  document that owns them; other documents link to it.

## Keeping these current

A change needs a documentation edit when it touches the "Update when" column of that table. When two
rows seem to apply, the document that owns the RULE wins; the other one links to it.
