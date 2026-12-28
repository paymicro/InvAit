## Architecture

VS Extension (VSIX) embedding Blazor WebAssembly UI in WebView2. This is the map; the *why* and
the invariants live in [`docs/dev/`](docs/dev/README.md).

```mermaid
flowchart LR
  UI[UIBlazor WASM in a WebView2] <-->|VsRequest JSON-RPC| VS[InvAit VS host]
  VS --> TC[ToolCore in-process]
  VS -->|pipe length-prefixed JSON| MH[McpHost net10 exe]
  MH -->|MCP SDK| SRV[MCP servers stdio or HTTP-SSE]
  UI <-->|HTTP SSE| LLM[OpenAI API]
```

One UI, one bridge per host: **VS** over WebView2 JSON-RPC, **VS Code** over `postMessage`
(plus a local static HTTP server), **Photino** over WebMessage. `Shared` is the contract layer every
arrow above agrees on (`VsRequest`, `AppMode`, `ToolMetadata`, `Mcp*`, `FrameCodec`).

### Projects

- **`InvAit`** — VS backend (net48 + VS SDK). `ToolExecutor` dispatches every `VsRequest.Action` in
  one switch expression; `ChatControl` hosts WebView2 and routes JSON-RPC; `ContextPublisher` pushes
  code context (throttled 500 ms); `SolutionStructure` builds the tree the prompt shows.
- **`UIBlazor`** (net11.0) — Blazor WASM frontend: `ChatService` (sessions, SSE streaming),
  `BuiltInAgent` + `BuiltInToolDefs` (tools and their reflected schemas), `VsBridge`, `ToolManager`,
  `SystemPromptBuilder`, `InternalExecutor` (UI-only tools).
- **`ToolCore`** (netstandard2.0) — reusable, tested tool logic: file reads, writes and edits.
- **`Shared`** (netstandard2.0) — contracts.
- **`McpHost`** (net10 exe, `InvAit.McpHost.exe`) — out-of-process MCP client host on the official
  `ModelContextProtocol` SDK; one per VS instance, lazily starting stdio or HTTP/SSE servers.
  [mcp.md](docs/dev/mcp.md)
- **`invaitcode`** — VS Code extension (TypeScript) hosting the same UI in a webview panel through a
  local static HTTP server. `toolHandlers/` re-implements the tools in Node, `extension.ts` owns
  dispatch, context publishing and the network proxy (SSE through `postMessage`), and localStorage
  is proxied to `globalState`.
- **`StandaloneApp/PhotinoApp`** — desktop host on Photino: the same UI over a WebMessage bridge,
  sharing `ToolCore` and the session folder.
- **`VersionSync`** — rewrites every version site from `Shared/Constants.cs`; a build hook on both
  hosts, `--check` in CI. [version-sync.md](docs/dev/version-sync.md)

### Agent turn loop

**The turn loop lives in the CALLER, not in a gateway.** `ChatService.GetTurnCompletionsAsync`
streams exactly ONE LLM turn — it rebuilds the request from the session, resolves the tools of the
session's CURRENT mode and makes one gateway call; it executes no tools. Orchestration belongs to
`AiChat.RunTurnsAsync` (main agent) and `AfSubAgentOrchestrator.RunBranchAsync` (sub-agent branch),
which share one shape: check compression → build wire → stream one turn → collect tool calls →
approve and execute → append results → repeat.

Two consequences before you touch anything near it: the wire is rebuilt from the session every turn,
so a between-turn mutation (compression, edit, delete, interject, `switch_mode`) reaches the model on
the NEXT turn; and the system prompt is cached by `(Mode, canDelegate, revision)`, so a rebuild breaks
the provider prompt cache.

**Owners:** [agent-turn-loop.md](docs/dev/agent-turn-loop.md) (limits, traps, batch report),
[llm-transport.md](docs/dev/llm-transport.md) (timeout ownership, retry budget, errors, images),
[session-and-context.md](docs/dev/session-and-context.md) (`BuildWire`, compression, token accounting).

### Where the detail lives

[**`docs/dev/README.md`**](docs/dev/README.md) is the index: every document, what it answers, and
which change requires which edit. Read the relevant one before changing a subtle area and update it
in the SAME change. A large topic is a HUB (`llm-transport.md`) whose parts live in a subdirectory of
its name (`llm-transport/retry.md`): link the PART that owns the anchor, not the hub. **Code wins** —
when a document and the code disagree, the document is a bug.

## Communication

JSON-RPC over WebView2. UI → VS: `VsRequest` (Action, Payload, CorrelationId). VS → UI: `VsResponse`
or `VsMessage` (a push, e.g. `UpdateCodeContext`).

InvAit ↔ McpHost: length-prefixed JSON over the named pipe `invait.mcp.{guid}`; the supervisor pings
and restarts a lost host with backoff.

**Flow:** LLM tool_call → UIBlazor → VsBridge → WebView2 → ToolExecutor → McpHostSupervisor → pipe →
McpHost → MCP server.

## App Modes

| Mode | Categories |
|------|------------|
| Chat / Plan | `ReadFiles`, `ModeSwitch`, `Mcp` |
| Agent | All |

Per-session, switched by the `switch_mode` tool or the mode dropdown.

**MCP tools are NOT filtered by mode.** `ToolManager.EnableInMode` whitelists `ToolCategory.Mcp` in
every mode, so a writing MCP server (filesystem, git, database) stays available in Chat and Plan.
Built-in writers are the opposite: filtered out of the tool list AND refused at execution time
(`ToolCallHandler.ToolCanExecute`). So the Plan-mode "do not change files" sentence holds for
built-ins only — a mode gates built-ins, never MCP. Do not call Plan a sandbox.

[app-modes.md](docs/dev/app-modes.md) owns the matrix, the approval policy and the tool pipeline.

## Tools

A tool is an enum name (`BuiltInToolEnum`, or `BasicEnum` for a UI-only action), a schema reflected
from its C# method in `BuiltInToolDefs`, a `Tool` in `BuiltInAgent`, and an implementation per host
(`ToolExecutor` in VS, `InternalExecutor` for UI-only, a switch in the VS Code and standalone hosts).
Approval is per category — Allow (default), Ask, Deny, with Ask for `Execution`/`DeleteFiles`/
`SubAgent`. MCP tools come from `~/.agents/mcp.json` as `mcp__{server}__{tool}` and are approved per
server. → [app-modes.md](docs/dev/app-modes.md), [mcp.md](docs/dev/mcp.md)

## Skills & Rules

`*SKILL.md` with YAML frontmatter, at most 3 folders below the search root
(`{solutionDir}/.agents/skills/{name}`): local first, then from `~/.agents`. Only metadata enters
the prompt and the content is loaded on demand by `read_skill_content`. Rules: global
`~/.agents/rules.md` plus local `.agents/rules.md`, concatenated.
→ [skills-and-rules.md](docs/dev/skills-and-rules.md)

## Sessions

One JSON file per session in `%LOCALAPPDATA%\InvAitChatWebView2\sessions` (shared by the VS and
VS Code hosts), the last 15 kept, reached through the four `session_*` `VsRequest` actions and never
through MCP. Compression when tokens exceed the threshold. → [session-storage.md](docs/dev/session-storage.md),
[session-and-context.md](docs/dev/session-and-context.md)

## Development

**Build (VSIX):** `InvAit\scripts\buildRelease.cmd` — one command, produces
`InvAit\bin\Release\InvAit.vsix`. **`InvAit` builds ONLY through MSBuild. Use `dotnet` for everything else.

**Test:** `dotnet test --project UIBlazor.Tests/UIBlazor.Tests.csproj` and
`dotnet test --project ToolCore.Tests/ToolCore.Tests.csproj` (MTPv2; `--filter-class "*"` narrows).
`INVAIT_SKIP_INTEGRATION=1` runs the fast unit suite — `ProcessExecutorTests` is NOT gated and still
spawns real shells. → [build-and-test.md](docs/dev/build-and-test.md)

**Conventions — the short list, each pointing at its owner:**

- **Diff (`edits`)** — fuzzy matching, the `approximateLine` window first, refusal over a guess,
  `replaceAll` per edit: [edit-matching.md](docs/dev/edit-matching.md).
- **File writes (`create_file`)** — `.editorconfig` resolution, one file identity per host, never a
  silent re-encode: [file-writes.md](docs/dev/file-writes.md).
- **Tool-call arguments** — strict schemas, the null union, a JSON `null` that must survive the UI,
  how the file-tool views read a call: [edit-matching.md](docs/dev/edit-matching.md).
- **Output limits** — which end of an over-long output each layer keeps, and the numbers:
  [output-limits.md](docs/dev/output-limits.md).
- **Tool timeout** — the `timeoutMs` channel rule, the client grace, the kill:
  [tool-timeout.md](docs/dev/tool-timeout.md).
- **Shared UI components** — the one multi-line input and the keydown contract it hands a consumer:
  [ui-components.md](docs/dev/ui-components.md).
- **`InvAit` stays logic-free** — real logic belongs in `ToolCore`, where `ToolCore.Tests` covers it;
  `InvAit.Tests/` is an EMPTY scaffold, not a guard:
  [edit-matching/batch.md](docs/dev/edit-matching/batch.md#the-batch-lives-in-toolcore).
