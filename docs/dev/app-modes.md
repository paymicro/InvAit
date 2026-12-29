# App modes, approval and the tool pipeline

What the app modes gate, what approval asks the user, and where a tool's schema and implementation
come from.

Owner of this topic: a change to `Shared/Contracts/AppMode.cs`, `ToolManager.EnableInMode`,
`ToolSettings.CategoryStates`, `ToolCallHandler.PrepareToolsForApprovals`/`ProcessToolCallsAsync`,
`BuiltInToolDefs.MapMethodToTool` or a host's tool switch belongs here in the SAME change.

## The mode matrix

`AppMode` is `Chat`, `Agent`, `Plan`. The mode is PER SESSION: `ConversationSession.Mode`, default
`AppMode.Chat`; its setter calls `MarkChanged`, so a switch is a structural mutation and rides the
normal autosave. Two writers set that one field — the `switch_mode` tool
(`InternalExecutor.ExecuteToolAsync` assigns `IChatService.Session.Mode`) and the mode dropdown in
`AiChatInput.razor`, which binds `ChatService.Session.Mode` directly.

`ToolManager.EnableInMode(tool, mode)` is the whole mode policy:

| Mode | Categories a tool may belong to |
|------|---------------------------------|
| `Chat` | `ReadFiles`, `ModeSwitch`, `Mcp` |
| `Plan` | `ReadFiles`, `ModeSwitch`, `Mcp` |
| `Agent` | every category — the `_ => true` arm |

`SystemPromptBuilder.BuildModeInstructions` and the input placeholder follow the mode too — text,
not gates.

## A hidden tool is not a refusal

`EnableInMode` is applied TWICE:

1. When the tool list is built for the request — `ToolManager.GetEnabledTools(mode)`, called from
   `ChatService.GetTurnCompletionsAsync` with the session's CURRENT mode — so a `WriteFiles`,
   `DeleteFiles` or `SubAgent` tool is not sent in `Chat` or `Plan`.
2. Again at execution time — `ToolCallHandler.ProcessToolCallsAsync` runs each call through
   `ToolCanExecute(tool, appMode)`, which repeats `EnableInMode`. A call that slipped through is
   refused BEFORE it runs: the result is `Tool <name> can't execute`, `Success = false`, and the
   approval wait is never reached. `UIBlazor.Tests/Services/ToolCallHandlerTests`
   (`ProcessToolCallsAsync_ToolCantExecute_ReturnsErrorResult`) pins it per category, including
   `AppMode.Plan` + `WriteFiles`, `DeleteFiles` and `SubAgent`.

So the Plan sentence "you should NOT make any changes to files" is prompt text, with the built-in
writers enforced twice on top of it — but the enforcement stops at the built-in categories.

**MCP is NOT filtered by mode.** `EnableInMode` whitelists `ToolCategory.Mcp` in every mode, so a
writing MCP server (filesystem, git, database) stays available in `Chat` and `Plan`. Plan is a
prompt instruction plus a built-in gate, not a sandbox; [mcp.md](mcp.md) owns that bypass.

## Approval is per category

`ToolCategory` is `ReadFiles`, `WriteFiles`, `DeleteFiles`, `Mcp`, `ModeSwitch`, `Execution`,
`SubAgent`; `ToolApprovalMode` is `Allow`, `Ask`, `Deny`. State lives per CATEGORY in
`ToolSettings.CategoryStates`; the defaults come from its initializer:

| Category | Default approval |
|----------|------------------|
| `ReadFiles`, `WriteFiles`, `Mcp`, `ModeSwitch` | `Allow` — the `ToolCategorySettings` default |
| `Execution`, `DeleteFiles`, `SubAgent` | `Ask` — set explicitly in `CategoryStates` |

`ToolManager.GetApprovalModeByToolName(name)` resolves a call; an unknown name resolves to `Allow`.
`PrepareToolsForApprovals` turns the mode into a status — `Ask` → `Pending` with a gate, `Deny` →
`Rejected`, else `Approved` — and only a resolved decision starts the execution clock.

Three tools are not decided by their category alone:

| Tool | Who decides | Rule |
|------|-------------|------|
| `mcp__*` | `GetApprovalModeByToolName` | per SERVER, from `McpOptions.ServerApprovalModes`, default `Allow`; the category state is never consulted |
| `bash` | `ToolCallHandler.GetBashApprovalMode` | per COMMAND via `BashCommandClassifier`, the category mode as ceiling: `Deny` category → all denied, `UserDenied` → `Deny`, `Destructive` → `Ask`, `Safe` → `Allow`, `Unknown` → the category mode |
| `ask_user` | `PrepareToolsForApprovals` | unconditionally `Pending` with an answer waiter, before any approval-mode lookup |

## Where a tool definition comes from

| Layer | File | Owner |
|-------|------|-------|
| the name | `Shared/Contracts/BuiltInToolEnum.cs`, or `BasicEnum.cs` for a UI-only action | `const string` |
| the schema | `UIBlazor/Agents/BuiltInToolDefs.cs` | `MapMethodToTool` reflects the method: `[DisplayName]` is the wire name, `[Description]` the text, `MapTypeToProperty` the types. Every parameter lands in `required` (`strict: true`); an optional one gets a `["type","null"]` union, never an omission |
| the Tool object | `UIBlazor/Agents/BuiltInAgent.cs` | `Tools` holds `Name`, `Category`, `NativeTool` (from `MapMethodToTool`), `ExecuteAsync` and an optional `Icon` — an OVERRIDE of the category icon, empty meaning "use the category's" ([tool-call-view.md](tool-call-view.md)) |
| the implementation | one switch per host | below |

Each host implements the tool in its own switch, with no shared code:
`InvAit/Agent/ToolExecutor.cs` (a switch expression on `vsRequest.Action`),
`VSCode/src/toolHandlers/index.ts` (`dispatchTool`), `StandaloneApp/PhotinoApp/Host/RequestDispatcher.cs`
(switch on `request.Action`), or `UIBlazor/Agents/InternalExecutor.cs` for the UI-only tools —
`switch_mode`, `ask_user`, `delegate_task`. A new tool must be implemented in EACH host that
should support it.

Known gap of that shape: `git_diff` is in `BuiltInToolEnum` and in both host switches but has no
`Tool` in `BuiltInAgent.Tools`, so the model never sees it.

## Adding a tool

1. Add the name to `BuiltInToolEnum.cs` (or `BasicEnum.cs` for a UI-only action).
2. Add a method to `BuiltInToolDefs.cs` with `[DisplayName]` and `[Description]` — its parameters
   are the schema.
3. Add a `Tool` to `BuiltInAgent.cs` with `Category`, `NativeTool` and `ExecuteAsync`. Set `Icon`
   only when the tool's glyph must differ from its category's — the category icon is the default.
4. Implement it in each host switch that must support it (VS, VS Code, standalone), or in
   `InternalExecutor` for a UI-only tool.

The argument rules this schema obeys — `required` everywhere, an optional value as the null
union — are in [edit-matching/arguments.md](edit-matching/arguments.md#schema-and-arguments).

## Links

- [edit-matching/arguments.md](edit-matching/arguments.md#schema-and-arguments) — schema and arguments.
- [mcp.md](mcp.md) — MCP approval and the mode bypass.
- [agent-turn-loop.md](agent-turn-loop.md) — when a `switch_mode` takes effect.
- [tool-timeout.md](tool-timeout.md) — the `timeoutMs` field `BuiltInAgent.WithToolTimeout` injects
  into a tool's own delegate.
- Index: [README.md](README.md)
