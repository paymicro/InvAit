# The tests are still named `FindInFile_*`

There is NO `FindInFile` method any more. It was an `internal` single-match view of the matcher (`FindAllMatches` + `SelectSingle`) kept for `ToolCore.Tests`, and it returned `-1` for BOTH "not found" and "ambiguous" — the two answers a caller must never confuse. Production has always gone through `ApplyEdit` and read `EditApplyResult.Outcome`.

Consequence for the next reader: `EditApplierTests` still carries ~44 test methods whose NAMES start with `FindInFile_` (`FindInFile_ExactMatch_ReturnsCorrectIndex`, `FindInFile_NoMatch_ReturnsMinusOne`, …), and they now call `EditApplier.ApplyEdit(...)` and assert on `.StartLine` / `.Outcome`. The names say which rules the cases pin (hint, tolerance, partial boundaries, empty lines), not which method they enter. Do not go looking for the method — and do not re-add it: a public member used by tests only is an API surface nobody maintains, and a helper that loses the difference between "absent" and "ambiguous" is the bug, not the shortcut.

## The VS Code port

`VSCode/src/toolHandlers/diffMatch.ts` is a FULL port of the C# matcher, not the whole-line comparison it once was: fragment suffix/prefix matching on the boundary lines, substring matching for a single-line search, whole-line verbatim replacement, trailing-suffix attach and the whole-line-over-fragment tie-breaker all exist there. The `findInFile` entry point that TS module used to expose is gone — an interface that could not express "ambiguous" kept the port partial. (It was never the C# `FindInFile` test helper above, which is gone too.)

### Known divergence

The divergences this section used to tabulate are gone: the TS split, the selection policy and the matcher now agree with `EditApplier`, and the writer defects listed here — the lost final line break, the CR-only file rewritten to LF, the hard-coded `utf-8` — sat on the same TS path and were fixed with it.

What is still true: these are two independent implementations. No shared code, no generated source — only two test suites extended together. A matching rule added to `EditApplier` and not to `diffMatch.ts` yields an edit the VS host accepts and the VS Code host refuses, or applies where you did not intend. When you touch either side, port against [Matching rules](pipeline.md#matching-rules-authoritative-editapplier-header) and [Replacement](pipeline.md#replacement), and extend both suites in the same change.

## Known limitations

Real gaps, not design choices; tracked in the local-only `todo.md` (not linked: untracked).

- **The dominant separator wins, not each line's own.** A file with mixed `\r\n` / `\n` is normalised to its dominant separator when it is written back. The payload says so — reported, never silent — but per-line terminators do not survive.
- **No workspace boundary.** `edit_file` accepts an absolute path anywhere on disk; nothing checks the file belongs to the open solution. `create_file` with `mode=append` widens that, because a bad call adds to a file instead of replacing it.
- **No dirty-buffer check.** The tool writes to disk while the editor may hold unsaved changes for the same file, and VS can later save its buffer over the edit. Save first.
- **No test for the VS host wiring.** `InvAit` (net48 + VS SDK) has no test harness, so only `ToolCore` is covered; `InvAit.Tests/` is an empty scaffold, not a guard — see [report.md](../file-writes/report.md#tests).

## Tests

| What | Where |
|------|-------|
| Matching rules (hint, tolerance, partial boundaries, empty lines) | `ToolCore.Tests/EditApplierTests.cs`, `FindInFile_*` |
| Replacement semantics | `ToolCore.Tests/EditApplierTests.cs`, `ApplyEdit_*` |
| Normalisation: CRLF/LF/CR, trailing break, mixed file + mixed search end-to-end | `ToolCore.Tests/EditApplierTests.cs`, `SplitEditText_*` and `ApplyEdit_MixedEndingFileAndMixedEndingSearch_Applies` |
| Batch orchestration: ordering by `approximateLine` with the model's indices, per-edit refusals, counters, the three report shapes | `ToolCore.Tests/EditBatchTests.cs` |
| Ambiguity refusal and `replaceAll` | `ToolCore.Tests/EditApplierTests.cs`, region `Ambiguity and replaceAll`; `VSCode/src/test/toolHandlers/fileOps.test.ts`, `editFiles ambiguity and replaceAll` |
| An all-empty search is settled before `replaceAll`, in BOTH hosts, and its hint wins over "first blank line of the file" | `ToolCore.Tests/EditApplierTests.cs`: `ApplyEdit_ReplaceAll_DoesNotTurnAnEmptySearchIntoEveryBlankLine`, `ApplyEdit_EmptySearchWithTwoBlankLinesInTheWindow_UsesTheHintedOne`; `VSCode/src/test/toolHandlers/diffMatch.test.ts`: the same two shapes under `applyEdit replacement` |
| `replaceAll` is PER EDIT (a batch-wide flag reddens it) | `ToolCore.Tests/EditBatchTests.cs`: `Apply_ReplaceAllIsPerEdit_NotAFlagForTheWholeBatch` |
| The pinned behaviour-change and the phantom-empty-line guard | `ToolCore.Tests/EditApplierTests.cs`: `ApplyEdit_SearchEndingWithNewLine_FragmentAtColumnZero_KeepsTrailingComment`, `ApplyEdit_SearchEndingWithNewLine_MatchesSingleLine`, `ApplyEdit_PhantomEmptySearchLine_DoesNotMatch` |
| File with / without a final line break, round-tripped through `FileUtils` | `ToolCore.Tests/EditApplierTests.cs`: `ApplyEdit_FileWithFinalNewLine_KeepsIt` |
| TS split parity and non-string input | `VSCode/src/test/toolHandlers/fileOps.test.ts`, `splitEditText` |
| The `replaceAll` / `dryRun` badges: per-edit count, `null` not counted, dry run only when asked | `UIBlazor.Tests/Components/ToolViews/DiffViewTests.cs`, region `Call-argument badges` |
| The badges receive the call's arguments, including a tolerant `dryRun` (`"yes"`, `1`) that must not blank the block | `UIBlazor.Tests/Components/ToolViews/ToolCallBlockTests.cs`, `EditFileTool_*` |
| Streaming render: partial JSON during streaming (`ArgumentsOpen`) is repaired tolerantly so `edits` render as diff instead of raw JSON; raw JSON fallback only after `ArgumentsOpen == false` | `UIBlazor.Tests/Components/ToolViews/ToolCallBlockTests.cs`, `EditFileTool_ArgumentsOpen_*` and `EditFileTool_ArgumentsClosed_*` |
