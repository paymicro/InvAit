# MCP servers and tools

Owner of this topic: any change to `Shared/Contracts/Mcp/McpModels.cs`,
`UIBlazor/Services/Settings/McpSettingsProvider.cs`, `UIBlazor/Options/McpOptions.cs`, the MCP arm
of `ToolManager`, `McpHost/`, or the `GetMcpSettingsPath` / `read_mcp_settings_file` access in
either host belongs here in the SAME change.

## The config file

| Host | Path | Read by |
|------|------|---------|
| VS | `%USERPROFILE%\.agents\mcp.json` | `ToolExecutor.GetMcpSettingsPath` (`InvAit/Agent/ToolExecutor.cs`) |
| VS Code | `~/.agents/mcp.json` | `read_mcp_settings_file` in `VSCode/src/toolDispatcher.ts` |

The UI never touches the file: `McpSettingsProvider.LoadMcpFileAsync` reads it through the
`BasicEnum.ReadMcpSettingsFile` action, and both hosts answer with the raw text. A missing file
answers `{"mcpServers":{}}`, not an error. Reading and writing both call `stop_all` first, so a
server whose launch parameters just changed cannot keep serving the old binary.

**One file may carry BOTH roots** — OpenCode-style `"mcp"` and Claude/Cursor-style `"mcpServers"`.
`McpSettingsFile.GetServers` adds the `"mcp"` entries first, then an `"mcpServers"` entry only
when the name is not present, so `"mcp"` wins a conflict; `McpSettingsProvider` logs a warning per
overlapping name, without which the `mcpServers` copy a user edited dies silently.

`McpServerJsonEntry` is classified by `type` in `McpSettingsProvider`:

| `type` | Group | Required |
|--------|-------|----------|
| absent, `""`, `"local"`, `"stdio"` | local, spawned as `stdio` | `command` |
| `"remote"`, `"http"`, `"streamable-http"` | remote, HTTP/SSE | `url` |

- Absent `type` WITH a `url` is REMOTE: a Cursor/Claude entry carrying only a URL is a remote
  server, and calling it local would fail on a missing `command` for nothing.
- `command` is a string OR an array (`StringOrStringArrayConverter`); elements after the first are
  arguments, concatenated with `args` (`EffectiveArgs`). Optional: `headers`, `enabled`,
  `env`/`environment` (`EffectiveEnv`, `env` first).
- `"oauth": true` is REFUSED — `OAuth MCP servers are not supported yet. Use static headers
  instead.` The server is skipped with that text in `McpOptions.ServerErrors`; accepting it would
  surface as an opaque connect failure later.
- An unknown `type`, or a local entry with no `command`, is refused with the accepted values; a
  `url` on a local entry is logged and ignored. A JSON typo lands on `ServerErrors["__global__"]`
  with its line number.

## Tool naming and disable state

`ToolManager.BuildMcpTools` yields one `Tool` per tool of every enabled server, named
`mcp__{server}__{tool}` (`DisplayName` is the bare tool name, `Server` the server).
`GetApprovalModeByToolName` parses that name back by stripping `mcp__` and splitting on the FIRST
`__`, so a server name containing `__` would misattribute its tools.

Disable state lives in `localStorage` ONLY, under the `McpSettings` key of `BaseSettingsProvider`
(`McpOptions`): `ToolDisabledStates` keyed `server:tool`, `ServerEnabledStates` keyed by server
(overrides the file's `enabled`), `ServerApprovalModes` keyed by server.

`mcp.json` is NEVER rewritten with UI state — the file is shared with other agents, and a rewrite
would drop their comments and field order. The only writer (`ToolExecutor.WriteMcpSettingsAsync`,
`write_mcp_settings` in `toolDispatcher.ts`) stores the raw text the user typed, as UTF-8 without
BOM (a BOM breaks strict JSON parsers on the reading side). State of servers removed from the file
is pruned on load (`PruneOrphanedStates`), otherwise a re-added server comes back disabled.

## Approval is per server

MCP approval is one `ToolApprovalMode` per SERVER (`McpOptions.ServerApprovalModes`), not per tool
or per category — the server is the unit a user trusts. The default is `Allow` when no entry exists
(`GetApprovalModeByToolName`, `MCPSettingsTab.GetMcpServerApprovalMode`): an empty map must not gate
every MCP call behind a prompt.

**MCP tools are not filtered by app mode.** `ToolManager.EnableInMode` returns `true` for
`ToolCategory.Mcp` in `Chat` and `Plan` as well as `Agent`, and `GetEnabledTools` concatenates the
MCP list OUTSIDE the mode filter (gated only by `McpOptions.Enabled` and `ToolDisabledStates`). A
filesystem or git MCP server stays callable in Chat/Plan, where "do not change files" is a PROMPT
rule, not an enforced one. See [app-modes.md](app-modes.md).

## The host process

`McpHost/` is a `net10.0` console project, `AssemblyName` `InvAit.McpHost`, on the official
`ModelContextProtocol.Core` SDK. The UI never talks to a server: `VsBridge` → `ToolExecutor` →
`McpHostRuntime.Supervisor` → pipe → `McpHost` → server.

| Property | Value | Source |
|----------|-------|--------|
| One host per VS instance | `Lazy<McpHostSupervisor>` singleton | `InvAit/Agent/McpHostRuntime.cs` |
| One connection at a time | `maxNumberOfServerInstances: 1` | `McpHost/PipeServer.cs` |
| Pipe name | `invait.mcp.{guid}` | `McpHostSupervisor` |
| Framing | 4-byte little-endian length + UTF-8 JSON, 8 MB cap, protocol `1.0` | `Shared/Ipc/FrameCodec.cs`, `Shared/Contracts/McpHost/McpHostProtocol.cs` |
| Wire methods | `ping`, `status`, `shutdown`, `list_tools`, `call_tool`, `stop_server`, `stop_all` | `McpHost/RequestDispatcher.cs` |

Those seven are the only methods; an unknown one answers `Unknown method '<x>'`.

The registry's log is written through two constructor delegates (`log` gets a ready `[registry] …`
line, `logError` a `[mcp:{serverId}] …` one); the default writes to `Console`, which is what the
spawned host needs because the supervisor drains its stdout/stderr into the supervisor log.
`ToolCore.Tests` passes no-ops, so an integration test spawning a dozen servers does not print a
dozen `[registry]` lines (see [build-and-test.md](build-and-test.md#quiet-test-output)).

Servers start **lazily and by fingerprint**: `McpClientRegistry.BuildFingerprint` concatenates the
launch parameters (URL, command, args in order, working directory, env, headers — key-sorted
case-insensitively), so identical parameters reuse the live connection and a changed one restarts
the server instead of serving a stale process. The same entry spawns `stdio` or connects HTTP/SSE.
Idle servers are reaped after 10 minutes (`McpClientRegistry.IdleLifetime`, tick 1 minute) —
otherwise every server a session touched holds a process for the life of the IDE.

The supervisor pings every 5 s and, after `PingFailureThreshold` (3) consecutive failures, restarts
the host with exponential backoff: `RestartBaseDelay` 1 s doubling to `RestartMaxDelay` 30 s
(`McpHostSupervisor.ScheduleRestart`). Without the bound a host that cannot start is respawned in a
tight loop; without the threshold one slow ping kills a healthy host.

Each MCP call carries `timeoutMs` from `CommonOptions.ToolTimeoutMs`; the channel rule and the MCP
client grace belong to [tool-timeout.md](tool-timeout.md).

## Links

- [tool-timeout.md](tool-timeout.md) — the `timeoutMs` channel the MCP call rides.
- [app-modes.md](app-modes.md) — what a mode does and does not gate.
- Index: [README.md](README.md)
