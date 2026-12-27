# The session is the only history

`ConversationSession` holds `List<VisualChatMessage>`; no second, wire-shaped history exists — see
[agent-turn-loop.md](../agent-turn-loop.md).

`Revision` is a monotonic counter bumped by every structural mutation (`AddMessage`,
`RemoveMessage`, `SetMessages`, `CollapseMessages`, `UpdateMessage`); callers detect a change between
turns without diffing. A plain increment under `_messagesLock`, not atomic: mutations are already
serialised there.

## `BuildWire` — the single entry point

`BuildWire(systemPrompt, contentFilter, live)` returns `(List<WireMessage>, VisualChatMessage?)` —
the request history and the last surviving user message. The **only** place a request history is
assembled; it validates as it builds:

| Rule | Failure it prevents |
|------|---------------------|
| No orphaned `tool_calls` — every call without a `Result` gets a stub | `assistant(tool_calls)` with no matching `tool` message → hard `400` |
| No empty assistant messages (no text, no reasoning, no calls) | providers reject an empty turn |
| Streaming messages never leak in, wherever they sit | a live turn would be sent as if complete |
| Dedupe by **reference**, first wins | the same object added twice (mirror attach, overlapping snapshots) |
| The caller's own `live` message is excluded by reference | a turn must not see itself |

`Id` is **not** used for deduplication: `VisualChatMessage.Id` is `[JsonIgnore]`, generated in the
constructor, so every message loaded from storage has a new one.

`BuildWire` does NOT choose the text of a `tool` message: it sends `ToolCall.Result.Content`, which
`ToolResult.Convert` chose at construction — `Result` unless it carries nothing (empty or whitespace),
`ErrorMessage` only then ([parent-reads-back.md](../agent-turn-loop/parent-reads-back.md#what-the-parent-reads-back)).

Stubbing an orphan call mutates the session object deliberately — the UI must show the same "not
executed" result the model sees; the mutation is idempotent. A call with an empty `Id` cannot be
stubbed (`PrepareMessages` cannot pair it with a `tool` message); only the source can fix it (every
real API supplies an id).

### Argument values are REPLAYED, not just displayed

`ToolCall.Function.Arguments` is a transcript: stored in the session, rendered in an approval card,
replayed to the model on every later turn. `AfMessageMapper.ParseArguments` turns it into a dictionary
(`JsonUtils.DeserializeParameters` → `ConvertJsonElement`); each transport serialises it again on the
way out (`AfChatCompletionsClient.ConvertMessages`, `AfResponsesClient.ConvertMessages`), so the round
trip must be lossless for JSON values:

| Rule | Failure it prevents |
|------|---------------------|
| A JSON `null` stays `null` (`JsonUtils.ConvertJsonElement`) | it used to become `string.Empty`, so a correct first call (`"startLine": null`) was replayed as `"startLine": ""`; the model copied its own call and the host refused it — `received the string ""` — from the second turn on |
| An empty string stays `""` | `""` is a VALUE the host reads and refuses; folding it into "absent" would answer with the whole file instead of saying the spelling is wrong |
| The KEY survives an explicit `null` | `startLine`/`lineCount` sit in the nested `required` list (strict mode), so a replayed call without them violates the schema the tool was declared with |
| Rebuilding a payload (`WithToolTimeout`) keeps both | the helper copies the model's arguments and adds `timeoutMs` for the HOST (never for the transcript), so a fold there would send the host a call the model did not make |

Arguments that do not parse (truncated at save) take a second path,
`DeserializePartialAnonymousType` — System.Text.Json, which preserves `null` on its own.

A CONTRACT, not a display nuance: `int?` → `["integer","null"]` lets the model say "no range" without a
sentinel; both hosts collapse `null`, `0` and a negative value to ONE normalised number for
`startLine`/`lineCount` (`ReadFilesPayload.TryParse`, `fileOps.ts`), while a negative `approximateLine`
is still a hint. Anything rewriting arguments through the UI keeps `null` a `null` — the two rewriters
are `JsonUtils.ConvertJsonElement` and `SchemaProcessor.ConvertValueBySchema` (the MCP channel, which
folded `null` into `""` for `"string"`-typed properties, sending an MCP server an empty string where
the model had said null).
