# Output limits

How much of a tool's output reaches the model, and why the two ends of a cut are kept by different
layers.

Owner of this topic: any change to a size cap on tool output — `ProcessExecutor.DefaultOutputLimit`,
`ToolExecutor.MaxOutputLength`/`TruncateOutput`, `ToolExecutor.MaxFileLines`,
`ToolResult.MaxContentLength`/`TruncateContent`, or `MAX_OUTPUT`/`truncateOutput` in the VS Code port
— belongs here in the SAME change.

## Which end is kept, and why it differs

| Layer | Cap | End kept | Owner |
|-------|-----|----------|-------|
| process stream reader | 30 000 chars PER STREAM, + 50 000 lines | BEGINNING | `ToolCore/ProcessExecutor.cs` `ReadStreamLimitedAsync` |
| VS host second pass | 30 000 chars per stream | END | `ToolExecutor.TruncateOutput` |
| tool result, every tool | 300 000 chars | END | `UIBlazor/Models/ToolResult.cs` `TruncateContent` |
| `read_files` default read | 2 000 lines | — (a window) | `ToolExecutor.MaxFileLines` |
| VS Code bash output | 30 000 chars | END | `MAX_OUTPUT` in `VSCode/src/toolHandlers/types.ts` |

The two ends differ because the layers know different things. `ProcessExecutor` must keep draining no
matter what it discards, so it has no reason to hold a sliding window: it fills the buffer, then
throws the rest away. The VS host knows that a command's errors and results land at the END, so its
second pass trades the head for the tail. Both announce the cut, and both announcements are needed —
without one the model reads a truncated output as complete.

## Bash output is capped per stream at the head

`ReadStreamLimitedAsync` receives `DefaultOutputLimit` (30 000) for stdout AND for stderr separately,
so the cap is per stream, not per command; `MaxOutputLines` (50 000) is the second cap and exists for
a command that prints many short lines.

Past the limit the reader sets a flag and DRAINS the remaining bytes instead of breaking out: a
reader that stops early leaves a full pipe, and a full pipe blocks the child, so the command would
hang until its timeout. The kept text gets `ProcessExecutor.TruncatedMarker` PREPENDED
(`sb.Insert(0, …)`) — the marker goes to the beginning of what was retained, since the cut is at the
end of it.

A second marker tells a different story: `ProcessExecutor.IncompleteMarker` is appended when the
drain was ABANDONED, i.e. the pipe stayed open after the process exited because a background child
inherited it (`npm run dev &`). There the missing bytes are at the END and nothing knows how many —
without the marker the model would trust an incomplete tail as the whole output.

The VS host then applies its own `TruncateOutput`: per stream, keep the last 30 000 characters, and
prefix `[... N characters truncated from the beginning ...]`. The bash command's output is the only
one that passes through BOTH caps, which is why a very long command can show two different
announcements at once.

## A tool result is capped at the tail

`ToolResult.MaxContentLength` is 300 000 CHARACTERS (its comment calls that ~300 KB) and
`TruncateContent` keeps the TAIL, prefixing the same kind of announcement. It is applied in `Convert`,
so it covers every tool, not only bash.

The failure it prevents: one large file read fills the whole context window, and the next request is
rejected outright by the provider rather than merely expensively truncated — losing a turn instead of
a line.

## read_files has a line cap of its own

`read_files` caps a DEFAULT read at 2 000 lines (`ToolExecutor.MaxFileLines`, applied only when
`lineCount` is non-positive, so an explicit count is honoured as sent and the 300 000-character result
cap is what stops it). The cap sets `TotalLines` and the answer's `N:line` shape and its hints — see
[edit-matching/read-files.md](edit-matching/read-files.md), which owns that.

## Links

- [bash-output.md](bash-output.md) — the other thing done to bash output: the temp-script path strip.
- [tool-timeout.md](tool-timeout.md) — the TIME limit, a different field with its own doc.
- [tool-timeout/killing.md](tool-timeout/killing.md) — why the pipes are drained and stdin closed.
- [edit-matching/read-files.md](edit-matching/read-files.md) — the read answer's shape and hints.
- Index: [README.md](README.md)
