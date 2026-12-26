# Session and context

The session model, the one function that turns it into a request, and the caches that keep a long
run affordable.

## The session is the only history

`ConversationSession` holds `List<VisualChatMessage>`. There is no second, wire-shaped history
anywhere in the application — see [agent-turn-loop.md](agent-turn-loop.md) for why that is the
design and not an accident.

`Revision` is a monotonic counter bumped by every structural mutation (`AddMessage`,
`RemoveMessage`, `SetMessages`, `CollapseMessages`, `UpdateMessage`). Callers use it to detect "the
user changed something between two turns" without diffing the list. It is a plain increment under
`_messagesLock`, not an atomic operation — all mutations are already serialised by that lock.

## `BuildWire` — the single entry point

`BuildWire(systemPrompt, contentFilter, live)` returns `(List<WireMessage>, VisualChatMessage?)`:
the request history and the last surviving user message.

It is the **only** place a request history is assembled, and it validates as it builds, because
providers reject shapes that look fine to us:

| Rule | Failure it prevents |
|------|---------------------|
| No orphaned `tool_calls` — every call without a `Result` gets a stub | `assistant(tool_calls)` with no matching `tool` message → hard `400` |
| No empty assistant messages (no text, no reasoning, no calls) | providers reject an empty turn |
| Streaming messages never leak in, wherever they sit | a live turn would be sent as if complete |
| Dedupe by **reference**, first wins | the same object added twice (mirror attach, overlapping snapshots) |
| The caller's own `live` message is excluded by reference | a turn must not see itself |

`Id` is **not** used for deduplication: `VisualChatMessage.Id` is `[JsonIgnore]` and generated in
the constructor, so every message loaded from storage has a new one.

One thing `BuildWire` does NOT decide: which field of a result becomes the text of a `tool` message.
It sends `ToolCall.Result.Content`, and `ToolResult.Convert` chose that string when the result was
constructed — `Result` unless it carries nothing (empty or whitespace), `ErrorMessage` only then
([agent-turn-loop.md](agent-turn-loop.md#what-the-parent-reads-back)).

`BuildWire` mutates the session objects when it stubs an orphan call. That is deliberate: the UI
must show the same "not executed" result the model sees. The mutation is idempotent — a call that
already has a `Result` is never touched.

A tool call with an empty `Id` cannot be stubbed: `PrepareMessages` cannot pair it with a `tool`
message. It stays orphaned. Only the source can fix it (every real API supplies an id).

### Argument values are REPLAYED, not just displayed

`ToolCall.Function.Arguments` is a transcript: the same string is stored in the session, rendered in an
approval card, and sent back to the model on every later turn. `AfMessageMapper.ParseArguments` turns
it into a dictionary (`JsonUtils.DeserializeParameters` → `ConvertJsonElement`), and each transport
serialises that dictionary again on the way out (`AfChatCompletionsClient.ConvertMessages`,
`AfResponsesClient.ConvertMessages`), so the round trip has to be lossless for JSON values:

| Rule | Failure it prevents |
|------|--------------------|
| A JSON `null` stays `null` (`JsonUtils.ConvertJsonElement`) | it used to become `string.Empty`, so a correct first call (`"startLine": null`) was replayed as `"startLine": ""`; the model copied its own call and the host refused it — `received the string ""` — from the second turn on |
| An empty string stays `""` | `""` is a VALUE the host reads and refuses; folding it into "absent" would answer with the whole file instead of saying the spelling is wrong |
| The KEY survives an explicit `null` | `startLine`/`lineCount` sit in the nested `required` list (strict mode), so a replayed call without them violates the schema the tool was declared with |
| Rebuilding a payload (`WithToolTimeout`) keeps both | the helper copies the model's arguments and adds `timeoutMs` for the HOST (never for the transcript), so a fold there would send the host a call the model did not make |

`ParseArguments` has a second path for arguments that do not parse (truncated at save): it goes through
`DeserializePartialAnonymousType`, which is System.Text.Json and therefore preserves `null` on its own.

The distinction is a CONTRACT, not a display nuance: the schema offers `int?` → `["integer","null"]`
precisely so the model can say "no range" without inventing a sentinel, and both hosts collapse
`null`, `0` and a negative value to ONE normalised number for `startLine`/`lineCount`
(`ReadFilesPayload.TryParse`, `fileOps.ts`) — a negative `approximateLine` is still a hint. Anything
that rewrites arguments on their way through the UI keeps `null` a `null`; there are exactly two such
rewriters, `JsonUtils.ConvertJsonElement` and `SchemaProcessor.ConvertValueBySchema` (the MCP channel,
which folded `null` into `""` for `"string"`-typed properties and so sent an MCP server an empty string
where the model had said null).

## Compression

`CompressSessionAsync(session, capture, ct)` collapses a slice of the history into one LLM summary.
The shape is `[head window][summary][tail window]`: everything outside the collapsed slice stays
verbatim.

`PlanCompression` protects four things:

1. **Visible messages only** — an assistant turn without payload can never occupy a window slot.
2. **Live messages of the running turn are never collapsed** — the turn loop keeps streaming into
   those exact objects; removing them orphans the stream and the UI freezes.
3. **A short history is not compressed.** Under eight visible messages there is no middle to
   replace, and a summary would only add noise. The gate then declines, which is a legitimate
   outcome and not a bug.
4. **The newest user message is not forced into the tail.** In a long tool-heavy run the task
   message is far behind the last turns; extending the tail back to it would empty the collapsed
   slice, so the gate would never compress the very run it exists for.

The collapse happens **in place** (`CollapseMessages`): only the planned slice is replaced by the
summary object. Every other message keeps its identity. A whole-list replacement used to orphan the
live streaming message.

After a successful compression `TotalTokens` is re-armed from
`EstimateContextTokens(messages, tools)`. Without the re-arm the mid-run gate sees "still over the
limit" at every turn boundary and re-summarises the already compressed history — this was one of the
original bugs behind "compression fires constantly".

`EstimateContextTokens` counts message text, tool-call arguments, tool results **and the serialised
tool schemas**. The schemas ride along with every request (a strict-mode toolset is thousands of
tokens of constant overhead), and they were missing from the estimate, so the re-armed value was
systematically lower than the provider usage it replaces.

Attached images count too, as a FLAT per-image figure (`ImageEstimateChars`, 4 000 chars ≈ 1 000
tokens): providers charge vision tiles with no predictable formula, and text-only counting meant a
session full of screenshots never tripped the compression gate at all.

## Token accounting

Three different numbers, deliberately:

| Number | Meaning | Written by |
|--------|---------|------------|
| `session.TotalTokens` | **Context position** — what the next request will cost | `AfUsageHelpers.CaptureUsage` (provider usage), `EstimateTokens` (heuristic while streaming), `EstimateContextTokens` (after compression) |
| `message.Timings.Tokens` | **Generation size** — the badge, reasoning included | `ChatService.CalcTimings` |
| `message.Timings.CachePercent` | **Cache share of THIS message's prompt** (0..100, `null` = not reported) — the badge, per message and PERSISTED | `ChatService.CalcTimings` from `CompletionsResult.PromptCache` |

Reasoning tokens are excluded from `TotalTokens` (they are not resent) and included in the badge
(the user asked how much was generated).

The header strip reads three more numbers that are NOT part of this accounting and are not
persisted: `session.UsageLimits` (provider quota of the last response), `session.PromptCache` (the
cache hit ACCUMULATED over the session — a `long` running total, a response without
`cached_tokens` adds nothing) and `session.CountToolCalls()` (the history,
counted under the message lock without copying the list — the header re-renders on every streamed
delta). See [llm-transport.md](llm-transport.md#what-the-provider-reports-about-consumption).

The per-MESSAGE cache share (`message.Timings.CachePercent`) is the opposite case: it IS persisted,
so after a reload the badges are still on the messages while the header gauge is gone. That
asymmetry is deliberate — a badge describes one request that happened, the gauge describes work of
the current run.

`UsageInfo.TotalTokens` from the provider is the whole context, so `CaptureUsage` **assigns**
`session.TotalTokens` rather than accumulating. Any code that adds to it would double-count.

Three things read this number, so changing the rule above changes all of them: the
context-consumption badge (it reports "how full the context is"), the compression gate
(`TotalTokens > TokensToCompress`, in the main loop and in a branch) and `MaxTokensPerSubAgent`. The
last two agree on the meaning — which is why the sub-agent budget is a **context-size ceiling, not a
spend counter**: twenty turns at 9k against a 10k budget are never stopped, because a stop can only
act on the size of the next request. Compression re-arming the number is what lets a branch keep
going after it has compacted its own history
([agent-turn-loop.md](agent-turn-loop.md#the-three-limits-of-a-branch)).

## System prompt cache

`SystemPromptBuilder.PrepareSystemPromptAsync` caches its result by
`(Mode, CanDelegate, Revision)`.

The turn loop rebuilds the request on every turn, so without the cache a 40-turn run assembles the
prompt — with its skills scan, rules, `agents.md` and the full active-file content — 40 times. Worse
than the cost: any byte-level difference between two consecutive builds breaks the provider-side
prompt cache, so every turn is billed and processed as a cold prefix.

| Key part | Invalidated by |
|----------|----------------|
| `Mode` | `switch_mode` |
| `CanDelegate` | `delegate_task` toggled — changes the prompt without touching profile or context |
| `Revision` | IDE context push (`OnContextChanged`), profile edit (`PropertyChanged`), skill settings saved (`ISkillSettingsProvider.OnSaved`) |

The cached entry is one immutable `(Key, Text)` record, so a concurrent refresh cannot pair a fresh
key with a stale text: a single reference read/write is atomic and the worst case is a redundant
rebuild.

`ISystemPromptBuilder.InvalidatePromptCache()` exists as an explicit seam for inputs that change
without an event (a skills or rules file edited on disk).

### Disabled skills

A skill can be switched off in the settings tab (`SkillSettingsProvider`, the `SkillSettings`
localStorage key, a list of DISABLED names — a new skill on disk is therefore enabled by default).
`ISkillService.IsSkillEnabled` is the single place that answers "is this skill off", and four
consumers ask it:

| Consumer | What a disabled skill does |
|----------|---------------------------|
| `FormatSkillsForSystemPrompt` | omitted from the `## Available Skills` section — an all-disabled list yields an EMPTY section, not a bare heading |
| `LoadSkillContentMarkDownAsync` | refused with `Skill 'X' is disabled in settings`, BEFORE any host call — covers both `SKILL.md` and a `fileName` inside the skill folder |
| `LoadSkillContentAsync` | the same refusal, as `null` — the method is public, so the guard lives here too rather than only on the tool path |
| `AiChatInput` slash menu | not offered as a suggestion (checked per keystroke, so a toggle applies without reloading the WebView) |

`AiChat.InvokeSkillAsync` asks it as well, but only to pick the MESSAGE: a disabled skill answers
`CommandSkillDisabled` instead of `CommandSkillNotFound`, because the user can see the skill in the
settings tab and "not found" would contradict the screen.

`GetSkillsMetadataAsync` deliberately returns EVERY skill, disabled ones included: the settings tab
must list a disabled skill or there would be no way to switch it back on, and the slash menu filters
at the point where it builds its suggestions.

Two triggers invalidate the prompt cache, because the list changes in two ways:

| Trigger | Why the prompt is stale |
|---------|-------------------------|
| `ISkillSettingsProvider.OnSaved` | a checkbox was toggled — the list of names did not change, its enabled state did |
| `ISkillService.OnSkillsChanged` | the refresh button re-read the disk — no save happened, but the composition of the list changed (and the slash menu re-reads its copy on the same event) |

Both are subscriptions in the `SystemPromptBuilder` constructor, next to the profile and context
ones. Without the second, a skill that appeared on disk would stay out of the prompt until the next
IDE context push.

### The skill file path

`SkillMetadata.FilePath` is the ABSOLUTE path of the skill's `SKILL.md`, returned by BOTH hosts
(`ToolExecutor.GetSkillsMetadataAsync` in VS, `getSkillsMetadata` in `skills.ts`). It exists for one
button: the settings tab opens THAT skill's file (`BasicEnum.OpenExistingFile`).

**`open_existing_file`, not `open_file`.** The path comes from metadata that is CACHED for two
minutes, so the file may have been deleted since; the VS Code host's `open_file` CREATES the file
(and its folder) when missing — that is what the "Open rules" button and freshly created files rely
on — and would resurrect a deleted skill as an empty `SKILL.md`. The two intents are therefore
separate actions: `open_existing_file` resolves the path the same way (`resolveOpenFilePath`) and
refuses with `File not found: <path>` instead of writing. The VS host never creates on open (it
already answers `File is not exists`), so there both actions share `OpenFileInEditorAsync`. An empty
or whitespace path is refused before the call: `path.join(workspaceRoot, '')` is the workspace root
itself. A refusal is shown as an error notification — a silent no-op reads as a broken button.

There is deliberately no "open the skills folder" button in the tab: skills live in DIFFERENT
folders — local ones under the solution, global ones under `~/.agents/skills` — so a single button
would guess wrong. The chat toolbar keeps its own `OpenSkills` button (it calls `open_folder` with
`.agents/skills/`, which the VS Code host falls back to the global `~/.agents/skills`); that is a
different affordance and not a replacement. A host that does not report `filePath` (an older
build) simply gets no open button on the row.

The UI-side helper `VsBridgeExtensions.OpenAsync` refuses a whitespace-only path for BOTH actions
(`IsNullOrWhiteSpace`, not `IsNullOrEmpty`) — a whitespace path is invalid for `open_file` too, so
the tightening applies to the existing callers (`DiffView`, `ToolCreateNewFile`, `ToolCallHandler`)
as well. The refusal sentence is `File path is empty` in all three places (VS host, VS Code host,
UI helper): a refusal the user can be shown must not contradict itself across hosts.

## Empty assistant turns

Turns are created the same way in both loops — **eagerly**, before the first token:

| Loop | When the bubble is added | Why |
|------|--------------------------|-----|
| Main agent (`AIChat.RunSingleTurnAsync`) | **eagerly**, before the first token | the bubble IS the feedback that the run started, and the only place the Cancel button and the retry countdown can live |
| Sub-agent branch (`AfSubAgentOrchestrator.RunBranchTurnAsync`) | **eagerly**, before the first token | the same feedback, plus the wait-for-first-token badge — a provider can take twenty seconds before its first byte, and a lazily added bubble left the branch looking hung |

The invariant that matters is unchanged: an empty assistant turn never reaches the wire AND never
stays on screen. Both loops REMOVE the bubble when the turn ends without payload — before a retry,
when the retry budget is spent, and on cancellation before the first token. `CollectVisibleForWire`
drops any empty assistant message regardless of who created it. An empty turn is otherwise an
ATTEMPT, not an outcome — it spends the retry budget
([llm-transport.md](llm-transport.md#an-empty-turn-is-retried-too)).

Older builds created a placeholder at every turn start and kept it. `PurgeLegacyEmptyTurns()` drops
those on load, so sessions written by them neither render frozen bubbles nor send them to the model.
The predicate is content-based (`ConversationSession.IsEmptyAssistant`): assistant, no text, no
reasoning, no tool calls — the same rule `HasPayload` uses to decide whether a turn is empty. There
is no separate flag: the retired `VisualChatMessage.IsEmptyTurn` was deleted because no release ever
shipped with it.
