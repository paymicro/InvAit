# The three clocks

Three clocks bound one tool call; only two are user-visible:

| Clock | Where | What it bounds |
|-------|-------|----------------|
| **Client** | `VsBridge.SendRequestAsync` | how long the UI waits for the host's answer |
| **Host** | `ToolExecutor` → `ProcessExecutor` | when the process tree is killed |
| **Process** | `Task.Delay` / `spawnSync({ timeout })` | the actual OS-level kill |

Before this design only the client clock followed `CommonOptions.ToolTimeoutMs` (`SettingsDialog`
slider); the other two were the literal `120_000` in `InvAit/Agent/ToolExecutor.cs` and
`VsCode/src/toolHandlers/bash.ts` — a waiting time, not a limit, wrong in BOTH directions:

| Setting | What happened |
|---------|---------------|
| `< 120 s` | the client gave up first: the user saw a timeout, the command kept running, and its output was read by nobody |
| `> 120 s` | the host killed the command on the second minute: long builds/tests failed although the user allowed more |

## Ownership

| Layer | File | Rule |
|-------|------|------|
| One rule, one place | `Shared/Contracts/ToolTimeout.cs` | `Resolve(requested, fallback)` and `ClientWait(setting, hostExtra, fallback)` |
| UI setting | `UIBlazor/Options/CommonOptions.cs` | `ToolTimeoutMs`, default `ToolTimeout.DefaultCommandMs` |
| Payload — command tools | `UIBlazor/Agents/BuiltInAgent.cs` (`WithToolTimeout`) | `bash`, `git_status`, `git_log` args get `timeoutMs` from the setting |
| Payload — MCP | `UIBlazor/Services/Settings/ToolManager.cs` | the same setting is written into the `mcp__{server}__{tool}` args |
| Client wait | `UIBlazor/VS/VsBridge.cs` (`ComputeWait`) | host chain + `ToolTimeout.ClientGraceMs`, MCP also `+ McpHostGraceMs` |
| VS host | `InvAit/Agent/ToolExecutor.cs` | reads `timeoutMs`, hands it to `ProcessExecutor`; the git tools forward it |
| Process | `ToolCore/ProcessExecutor.cs` | normalizes, then `Task.Delay(timeoutMs)` |
| VS Code host — command | `VsCode/src/toolHandlers/bash.ts` | reads `timeoutMs`, `spawnSync({ timeout })`; `git_status`/`git_log`/`git_diff` forward it |
| VS Code host — rule | `VsCode/src/toolHandlers/timeout.ts` | the Node copy of `Resolve`, shared by bash and MCP so a fix cannot land in one channel only |
| VS Code host — MCP | `VsCode/src/toolDispatcher.ts` (`resolveMcpTimeoutMs`) | the same channel rule, MCP fallback 600 s |

Both hosts get the value from ONE place — the UI setting — so these defaults are only the fallback for a
missing field (a directly called host):

| Tool | Fallback | Why this number |
|------|----------|-----------------|
| `bash` | `DefaultCommandMs` = 120 s | an interactive shell command; two minutes is already generous |
| MCP `call_tool` | `DefaultMcpCallMs` = 600 s | a direct MCP call may be a heavy remote operation (indexing, search), so its unguarded default is the largest. In the product the field is always present, so the effective MCP limit is the setting — also 120 s by default |
| `ProcessExecutor.ExecuteAsync` | `DefaultExecuteMs` = 30 s | direct executable run, not a user command |
