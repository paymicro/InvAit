# The channel rule

`timeoutMs` is the SAME field in both channels and must mean the same in both hosts:

> **Absent or non-positive → the tool default.** Never "no limit", never "kill instantly".

- `ToolTimeout.Resolve` implements it for C#; `resolveTimeoutMs` in `VsCode/src/toolHandlers/timeout.ts`
  mirrors it by hand, with a comment pointing at `ToolTimeout`. Both Node entry points (`bash.ts`, the MCP
  arm of `toolDispatcher.ts`) import that ONE function; keeping two copies was how a fix would have reached
  a single channel.
- The trap that forced it: `Task.Delay(0)` fires immediately (the process dies before printing) while
  `spawnSync({ timeout: 0 })` REMOVES the limit — one `0`, opposite meanings, neither the default.

Out-of-range values fall back to the tool default, not clamp — clamping gives one payload two limits and
resurrects the drift.

| Edge | What happens without the guard | Resolution |
|------|--------------------------------|------------|
| `> 2^31-1` | `int.TryParse` fails in C#; in Node `setTimeout` stores the delay as a 32-bit int, so the timer fires after a few milliseconds while the message claims a huge limit — an instant kill | fall back to the tool default on BOTH hosts |
| `> 2^53` (e.g. `1e21`) | not exactly representable, `spawnSync` throws `RangeError` | fall back to the tool default (`Number.isSafeInteger`) |
| `< 1000` on the MCP channel | the registry rewrites it to 1 s, so the limit differs from the one the client and the model were told about | `Math.max(1_000, …)` — the registry's own floor |
| `+45000` / `" 45000 "` | accepted by `int.TryParse` | accepted |
| `"30s"`, `"2 minutes"`, `"4.5"` | `parseInt` invents 30 / 2 / 4 ms out of prose | rejected, tool default |

`ClientGraceMs` = 30 s is the second half: **the client waits longer than the WHOLE host chain**, not its
last link.

```
bash:  client = setting            + ClientGrace
MCP:   client = setting + McpHost  + ClientGrace
```

Killing the tree, draining stdout/stderr and the WebView2 round trip take time, so a client waiting
exactly `setting` wins the race and replaces `Command timed out after N ms` with
`Transport failure: Request timed out` — the model then believes the tool never ran. The MCP chain is
longer, hence `McpHostGraceMs`: `ToolExecutor` waits `timeoutMs + McpHostGraceMs` for the McpHost process,
which owns the MCP server. It sits in TWO clocks on purpose — the host waits for McpHost to report the
timeout, the client for the host; collapsing them loses the race.

The sum is computed in `long` and saturated at `int.MaxValue`: in `int` a setting near the maximum
overflowed into a NEGATIVE `TimeSpan`, and `CancellationTokenSource` rejects a negative delay with
`ArgumentOutOfRangeException` — every tool call would throw. It comes from localStorage, not the slider,
so the markup does not bound it.

## Why the setting is injected in the tool delegate

`BuiltInAgent` copies the model's arguments into a new dictionary and sets `timeoutMs` AFTER the copy, so
a `timeoutMs` leaked from the model's own arguments is overwritten: the timeout is the user's decision,
not the model's.

The injection lives in the `ExecuteAsync` delegate because that string exists only until the request is
sent; mutating `ToolCall.Function.Arguments` would put the field into the transcript
(`ConversationSession.BuildWire` replays call arguments to the model) and into the rendered tool-call
block, as something the model wrote.
