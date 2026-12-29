# The tool call view

How one tool call is rendered: the compact header a collapsed call shows, the two-level icon
lookup, the rule that decides whether a block is expanded, and where the status badges live.

Owner of this topic: `UIBlazor/Components/ToolViews/ToolCallDetails.razor`,
`ToolCallSummary.cs`, `UIBlazor/Agents/ToolIcons.cs`, the expansion rule in
`ToolCallBlock.razor`, and `UIBlazor/Components/ToolViews/ToolCallBlock.razor.css` — the block's
whole look, scoped, moved out of `app.css`.

## The block is a Details wrapper

`ToolCallDetails` wraps `Details` and adds only the HEADER SHAPE: icon, tool name, one-line summary
of the arguments, and the status-badge slot. The collapse mechanics — the `grid-template-rows`
animation, the sticky header, the pin-animation — stay in `Details`, where they are already tested.
A second implementation of them would drift.

Expansion is **controlled** here (`Details.OnToggle` + `Expanded`), not an initial value: it follows
the call's state (see below), so `Details` must re-apply it on every render. `ToolCallBlock` owns
the state and the "did the user touch it" flag.

The approval gate is NOT inside the collapsible body: `ToolCallBlock` renders
`.tool-approval-footer` after the `Details`, so the buttons stay reachable while the block is
collapsed. A pending call opens expanded anyway, but a user who collapses it must not lose the only
way to answer it. The footer is the GATE only — it renders while the call is `Pending`; the
approved/rejected state lives on the header's left border
(`.tool-call-block > .custom-details.approved > .header`), because a rejected call and an approved
one used to look identical once the body was hidden, and an always-present footer outside the body
would have put an empty coloured bar under every collapsed block.

The body is **not** rendered lazily (`RenderContentWhenCollapsed` stays `true`): a tool call body
holds the diff, the highlight caches and the `ToolTimeoutBadge` subscription, all of which must
survive a toggle. Compactness here is visual, not a DOM saving — the lazy-body rule and its
reasoning live in [render-performance/gates.md](render-performance/gates.md).

## Icons are resolved in two levels

```mermaid
flowchart LR
  A[ToolCall.Function.Name] --> B[ToolManager.GetTool]
  B -->|found| C{tool.Icon empty}
  B -->|null| F[fa-solid fa-gear]
  C -->|no| D[tool.Icon]
  C -->|yes| E[ToolIcons.CategoryIcon of tool.Category]
```

`ToolIcons.CategoryIcon` is **total**: every `ToolCategory` has an icon, and the `_` arm returns the
gear so a category added to the enum renders the fallback instead of a blank header.
`ToolIconsTests.EveryCategory_HasItsOwnIcon` loops over `Enum.GetValues` and fails until the new
category gets a real icon — that loop is the guard, not the `_` arm.

`Tool.Icon` is an **override**, not a requirement: empty means "use the category icon". It is set
only where a tool is meaningfully different from its siblings — `read_files` and `build` share
`ToolCategory.ReadFiles` but not a glyph. `delete_file`, `bash`, `switch_mode`, `delegate_task` and
every MCP tool carry no icon and inherit their category's.

FontAwesome classes, never emoji: the UI is themed through `fa-*` and the glyph must inherit the
header colour.

## The styles are scoped to the block

Everything the block draws lives in `ToolCallBlock.razor.css`. Two rules there are not style
taste but load-bearing, and both are invisible until something breaks:

- **`::deep` after a local ancestor.** A scoped sheet's attribute lands only on elements the
  component writes. `Details` renders `.custom-details` / `.header` / `.header-left`,
  `ToolCallDetails` the icon, name and summary, `RadzenButton` the approve/reject buttons,
  `ToolTimeoutBadge` its badge — all child components, so those rules open with
  `.tool-call-block ::deep`. Written without it they compile to `.class[scope]`, match nothing,
  and the block silently loses its look. The direct-child `>` is kept wherever a nested `Details`
  (the result block) must NOT inherit the outer header's rules.
- **`:where()` on the `pre` leaf.** `.tool-call-args ::deep :where(pre)` keeps the scope
  attribute OFF the `pre`, which is what lets `ToolBashCommand`'s
  `.bash-command-view pre[scope]` still win. A plain `::deep pre` puts the attribute on the leaf
  and matches nothing; a scoped `.tool-call-args[scope] pre` would tie with the bash rule and,
  being later in the bundle, beat it — the shell command would wrap mid-word again.

The header rhythm is ONE value for both states (`padding: 0.5rem`, `font-size: 0.85rem`),
separator included: differing padding/`font-size`/border made opening a block snap the header
(27px collapsed vs 36px expanded), which is the same jump as an animated height but without the
animation.

## The header row has to survive a grid ancestor

The header is a flex row, but the message around it is a GRID: `.rz-chat-message-text` is
`display: grid` with an implicit `auto` column, and that column's minimum is the min-content of its
contents. Inside such a track `text-overflow: ellipsis` NEVER fires on a `nowrap` child — the summary
set the track width instead, and `.rz-chat-messages` (`overflow-y: auto`) grew a horizontal scrollbar.

`contain: inline-size` on `.header` drops its min-content contribution, so the track stays the width
of the message and the ellipsis has something to clip to. Both the summary and a long tool name
(`mcp__{server}__{tool}`) needed it; the name additionally needed to be allowed to SHRINK
(`flex: 0 1 auto; min-width: 0`) and the summary to start from `flex-basis: 0`, otherwise the name
lost its width to the decoration it labels.

Not `grid-template-columns: minmax(0, 1fr)` on the shared message grid: that fixes the header too,
but it also starts clipping diffs, which today stretch the message and scroll inside `.diff-block`.

## The summary is built from the raw arguments

`ToolCallSummary.Build(toolName, root)` produces the one-line description:
`file1.cs, file2.cs:1-5` for `read_files`, the model's own sentence for `bash`, the regex for
`grep`. Three rules make it safe:

- **Tolerant parse.** The view passes the `JsonElement` root of the document `ToolCallBlock`
  ALREADY parsed for its own argument reads (`ArgsDocument`), so the header costs no second parse.
  The string overload (`JsonUtils.RepairPartial` + one `JsonDocument.Parse`) exists for callers
  with no document; it repairs a partial payload the same way `JsonArgsView` does, so a mid-stream
  call already yields a readable prefix — the header is what the user watches while the call is
  being written.
- **Never throws.** A shape it does not understand yields an empty string and the header shows the
  name alone. The summary is decoration; a malformed argument must not take the block (and with it
  the approval buttons) down.
- **One line, bounded.** A value is cut at the first newline and at 80 characters (never inside a
  surrogate pair), and a list names at most three entries before counting the rest (`+2`). A long
  path list must not turn the collapsed header into a wall of text or push the arrow out of the
  row.

The `read_files` range suffix follows the host's normalisation: `null`, `-1`, `0` and `1` all mean
"from the top" (`ReadFilesPayload.TryParse`), so they print nothing — a bare path already says "the
whole file".

`ToolCallBlock` caches the summary by the arguments **string instance**, the same trick
`ArgsDocument` uses: the block re-renders ~10 times a second while the arguments stream, and
re-parsing a 100 KB `content` per frame to build a header line is pure waste.

## The expansion state follows the call

The state is NOT decided once in `OnInitialized` any more: a block is created on the FIRST
tool-call delta, when `Result` is still null, so a one-shot decision opened every block in a live
run and the compact header was never seen. `ToolCallBlock.IsExpanded` is now
`_userExpanded ?? FollowsTheCall`:

| Condition | Expanded |
|-----------|----------|
| the user clicked the header | whatever the user chose — for the rest of the call's life |
| `delegate_task` | yes — its body is the sub-agent branches, which collapse themselves on finish |
| `CommonOptions.ToolCallExpandedByDefault` | yes — the old behaviour, opt-in |
| approval is `Pending` | yes — the user has to see what he is approving |
| anything else (arguments streaming, approved and running, finished) | no — the header carries the summary and the badges |

`_userExpanded` is a `bool?` on purpose: "collapsed by the model" and "collapsed by the user" must
stay distinguishable, because the former has to open when the call reaches the approval gate and
the latter must not. Decided in `OnExpansionToggled`, which also flags the change as view-only so
`HasChanges` lets the render through (the call itself did not move).

**The result arriving never flips the state**: the `Result` is not part of the rule, so a block the
user opened stays open and a block he collapsed stays collapsed. Pinned by
`ToolCallBlockTests.ResultArriving_DoesNotReopenACollapsedBlock` and
`UserExpanded_KeepsTheBlockOpen_WhenTheApprovalResolves`.

A block is re-created (and re-decides) only when its `@key` changes — both call sites key on
`ToolCall.Id` (`MessageContent.razor`, `SubAgentView.razor`), so a different call gets a fresh
decision and a re-render of the same call does not.

The setting lives in the last settings tab (`SystemPromptSettings`), in the `SettingsMisc` stack
next to `ShowMessageTimings` and `AutoScrollOnOverflow`.

## The status badges live in the header

A running call is collapsed, so the hourglass (`tool-call-spinner`) and the execution clock
(`ToolTimeoutBadge`) are in the HEADER, through `ToolCallDetails.HeaderBadges` — the line under the
arguments that used to carry them was inside the hidden body. `ToolTimeoutBadge` subscribes to
`ToolCall.Changed` itself and keeps its own timer, so moving it out of the body changed nothing
about how it ticks: it counts down while the tool runs and reports the measured duration once it
finished, in the same place. `ask_user` has neither (no progress line, no clock).

Next to the clock sits the FAILURE mark (`fa-circle-xmark`, `tool-call-failed`, `ShowFailureMark`),
rendered only when `ToolCall.Result is { Success: false }`. Its whole reason is the collapsed block:
the ❌ prefix of `ToolResult.DisplayName` is on the result header inside the BODY, so before the
mark a collapsed call looked exactly the same whether its result was good or bad — the user had to
open every block to find the failure. Success renders nothing; the absence of the mark is the good
news, and a finished call keeps its header as clean as it was.

## Links

- The collapse mechanics and the lazy-body rule: [render-performance/gates.md](render-performance/gates.md)
- Which tools exist and what they are called: [app-modes.md](app-modes.md)
- Index: [README.md](README.md)
