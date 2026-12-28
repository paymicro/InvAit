# Developer documentation

Deep documentation of the parts of this solution that are hard to reason about from a single file.
`AGENTS.md` carries the architecture map and the rules that must not be broken. These documents
carry the *why*: the invariants, the failure modes they prevent, and the traps that produced them.

The table below is the index: what each document answers, and which change requires which edit.
A **document may be a hub**: the same path carries a map of parts in a subdirectory of its name
(`llm-transport.md` -> `llm-transport/retry.md`). A hub holds no content of its own; link the PART
that owns the anchor. A part keeps the heading text of the section it was split from, because the
heading text IS the anchor other documents point at.

| Document | Answers | Update when |
|----------|---------|-------------|
| [agent-turn-loop.md](agent-turn-loop.md) | Who owns the LLM turn cycle, what happens between turns, what a `delegate_task` batch reports to its parent, the three limits of a branch, why a too-short answer buys another turn, and the post-execution UI side effects | Turn-loop shape, who calls `GetTurnCompletionsAsync`, between-turn mutations, how `ToolResult.Convert` picks the text of a tool message, the batch report, a sub-agent limit or its badge, `MinAnswerChars`, a post-execution side effect |
| [llm-transport.md](llm-transport.md) | Timeout ownership, retry policy, error classification, how images ride a request, what the provider reports about consumption, the UI trace of a failed turn, and how every ERROR becomes a technical note | Timeout ownership, retry budget, error classification, `LlmApiException`, the multimodal pipeline (`PrepareMessages`/`includeImages`, `AfMessageMapper`, `ImageEstimateChars`), the provider-quota channel (`ProviderUsageLimits`, `PromptCacheHit`, `UsageIndicatorBuilder` thresholds), the error-note duplication (`UiErrorLogger.EntryLogged`, `TechnicalNoteKind`) |
| [session-and-context.md](session-and-context.md) | `BuildWire`, how a call's arguments are replayed to the model, compression planning, the system-prompt cache, token accounting | `BuildWire` validation rules, the argument dictionary (`JsonUtils.ConvertJsonElement`, a JSON `null`), compression planning, the prompt cache key or what invalidates it, a disabled skill, `CaptureUsage`/`EstimateContextTokens`, what the sub-agent token budget measures, `SkillMetadata.FilePath` or the per-row open-file button |
| [chat-service.md](chat-service.md) | `IChatService` surface: what each member guarantees and who may call it | An `IChatService` member (add/remove/change a guarantee) |
| [session-storage.md](session-storage.md) | Where a session lives between runs: files instead of `localStorage`, the directory the two hosts share, the id → file-name mapping, the atomic write, the four `session_*` actions, the migration, and the workspace the session worked in | The storage location or format, the id validation or file-name mapping, the `session_*` actions, the migration, the retention rule, the workspace stamp or its comparison rules (`WorkspacePath`) |
| [message-window.md](message-window.md) | Why the transcript folds its middle, the protected set, the run pin, the auto-scroll on first overflow, the shared divider-row style, the plan action row, the command and message queues for a busy chat, and the accepted limitations | Who is materialised in the transcript, the protected set, a window constant, the auto-scroll watcher or its lifetime (`_pickerShown` / `SyncAutoScrollWatchAsync`), a divider style, the plan marker or its action row, the busy-chat queues (`_compressQueued` / `_messageQueued`, `DrainQueuedWorkAsync`) |
| [render-performance.md](render-performance.md) | What one streamed token costs: the per-message notification, the collapsed-`Details` body, the markdown and mermaid gates, the sub-agent throttles, the header usage strip, the two shared clocks and the three badges built on them | A change-detection path: `ShouldRender`/`HasChanges`, a render gate, a throttle or a tick interval, a shared clock helper, anything that runs per streamed token |
| [tool-timeout.md](tool-timeout.md) | Who limits how long a tool may run: the three clocks, the `timeoutMs` channel rule, the client grace, the per-tool defaults, how the process tree is killed without a PID, and why the pipes are drained and stdin closed | A tool timeout: who enforces it, the `timeoutMs` payload field, a new per-tool default, the client grace, the kill mechanism (`ProcessJob`, `KillProcessTree`), the stream reader or stdin handling |
| [bash-output.md](bash-output.md) | What the model sees of a bash command's output: why the temp-script path is stripped, the strip-by-identity rule, and why the sanitizer lives in the host | Bash output shaping: the temp-script path, `BashOutputSanitizer`/`bashOutput.ts`, the temp-file naming |
| [edit-matching.md](edit-matching.md) | How an `oldStr`/`newStr` becomes a file change: the single normalisation point, the matching/replacement semantics, why an ambiguous edit is refused, the batch orchestration, how the VS Code port is kept in step, how a malformed `edits`/`files` payload is refused, and the shape of the `read_files` and `grep` answers | Edit matching: how `oldStr`/`newStr` becomes lines, a matching/replacement rule, the ambiguity policy, the `edits`/`dryRun` schema, the shape refusals and their wording (`EditPayload`, `ReadFilesPayload`, `JsonShape`), the `read_files` dedup key and answer shape (`FileContentFormatter`), the shared `N:line` separator of `grep`, the `replaceAll`/`dryRun` badges, `EditBatch`, a rule ported to `diffMatch.ts`, a file-tool view's argument reading |
| [file-writes.md](file-writes.md) | How encoding and line endings are decided: `.editorconfig` resolution, the one file identity both file tools use, the majority line-break rule, byte-level `append`/`prepend`, and what the tool reports back | File writing and identity: a `.editorconfig` key or pattern rule, the encoding/line-ending policy, the identification ladder or its refusal, a write mode, its alias table (`FileWriteModeNames`, `parseMode`), the `mode` schema, the mode badge, the `Line endings:`/note-tail report, the read path (`decodeWorkspaceFileBytes`) |
| [version-sync.md](version-sync.md) | Where the product version lives, which files are written from it, why the rules are splices rather than re-serialisations, and why a rule that stops matching fails the build | A version site (`VersionFileRewriter.Sites`), a rewrite rule, a build hook (`SyncVersionFiles`, `prebundle`/`precompile`), or `Shared/Constants.cs` itself |
| [app-modes.md](app-modes.md) | The mode → tool-category matrix, why a hidden tool is also refused at execution, approval per category (and the three exceptions), and where a tool definition comes from | A mode, `ToolManager.EnableInMode`, an approval default or category, `BashCommandClassifier`, the tool-definition pipeline, a host's dispatch switch |
| [mcp.md](mcp.md) | The `mcp.json` roots and type aliases, `mcp__{server}__{tool}` naming, where disable state lives, per-server approval, and the out-of-process host | MCP config parsing (`McpSettingsFile`, `McpSettingsProvider`), tool naming or disable state, `McpOptions`, the pipe protocol, the registry or the supervisor |
| [skills-and-rules.md](skills-and-rules.md) | How skills are discovered, why only their metadata is in the prompt, where the rules and `agents.md` blocks come from, and the skills tab's loading state | Skill discovery order, depth limit, seen-set or frontmatter, `SkillService` prompt formatting, `read_skill_content`, the rules or `agents.md` access in a host, the skills settings tab loading state |
| [output-limits.md](output-limits.md) | Which end of an over-long output is kept by which layer, why the two differ, and the authoritative numbers | A size cap on tool output: `DefaultOutputLimit`, `TruncateOutput`, `MaxFileLines`, `MaxContentLength`, `MAX_OUTPUT` |
| [ui-components.md](ui-components.md) | The one multi-line input, the keydown contract it hands a consumer, and the scoped-CSS rule around it | `AutoGrowTextArea`, its scoped sheet, `KeyDownContext`, or a `::deep` rule aimed at it |
| [chat-component.md](chat-component.md) | Which partial file of `AiChat` owns what, what the shared state is, and where a member belongs when it could fit two files | A partial file of `AiChat` or the owner of a member inside it |
| [build-and-test.md](build-and-test.md) | One command that produces the VSIX, why `InvAit` needs MSBuild, how the suites and the integration gate are run, and how the test output is kept quiet | The build script, the restore rule, a test runner or filter flag, `IntegrationGate`, a CI job, or a test-output seam (`ConsoleUtils.Writer`, `ConsoleSeam`, `TestSetup`, `SilentJsRuntime`, `QuietMcpClientRegistry`) |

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
