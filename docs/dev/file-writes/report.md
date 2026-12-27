# Write report and tests

## Report

The tool result names the path, the operation and what the file is now, so the model can react without
reading the file back. Samples, shortened to the fields that differ:

```
File src/New.cs created successfully. Encoding: utf-8. Line endings: lf.
File log.txt appended to successfully. Encoding: utf-8.
File legacy.txt overwritten successfully. Encoding: latin1 (from .editorconfig).
Nothing to append to log.txt: the content was empty and the file was not modified.
```

The file comes FIRST, the verb at the end (`File log.txt appended to successfully.`), so a reader
skimming a batch can match result to path without parsing prose.

`Line endings:` appears **only** when `.editorconfig` enforces `end_of_line` AND the write used that
value — the file's dominant separator already equals it, or the file has **no line break at all**, where
the declared value is what the new text was normalised to. The field states the rule this write APPLIED:
a declared `crlf` on an `lf` file must not print as applied (that is the mismatch note's job; printing
both made one payload contradict itself), and a sniffed separator is the file's OWN state, not a rule
this write applied — printing it made an ordinary append look like a reformat. Silence means the
content's own endings went to disk: the writer never invents a newline convention.

A disagreement between the tree and the file is a NOTE, never a silent fix. The note ends with the part
of the file the setting applied to:

- ` The written content used '{X}'.` — `overwrite`;
- ` The existing bytes were left untouched; only the new text used '{X}'.` — `append` / `prepend`.

Those two sentences exist ONLY as the tail of a mismatch note; the VS Code host used to print them on
every existing-file write, so the same write read differently in the two hosts. Silence is the normal
case: a write that agrees with the tree says nothing extra.

`(from .editorconfig)` is load-bearing: it is the only way `latin1` can appear, since no BOM identifies
it. An encoding without the marker was sniffed from the file's own bytes (or is the UTF-8 default for a
new file); one with it came from the tree.

## Tests

| What | Where |
|------|-------|
| Resolver: `root = true`, closest-wins, pattern subset, unknown charset, case-insensitivity, reversed vs wide numeric range, an UNREADABLE config, a directory named `.editorconfig`, a BOM, junk lines inside a section | `ToolCore.Tests/EditorConfigResolverTests.cs` |
| Writer: BOM/no-BOM for a new file, `.editorconfig` encoding + EOL, byte-level `append`/`prepend`, mode parsing, `Line endings:` only when enforced | `ToolCore.Tests/FileWriterTests.cs` |
| The mode alias table and its agreement with the host (`ParseMode`) | `ToolCore.Tests/FileWriteModeNamesTests.cs` |
| The mode alias table in the VS Code host (the only other copy) | `VSCode/src/test/toolHandlers/fileWriter.test.ts`, `parseMode` |
| The mode badge: every alias, unknown value shows its raw text, overwrite warns / append succeeds | `UIBlazor.Tests/Components/ToolViews/ToolCreateNewFileTests.cs`, region `Mode badge` |
| "Still arriving" vs "final": the ellipsis while the arguments are open, the real verdict at the approval gate | `UIBlazor.Tests/Components/ToolViews/ToolCreateNewFileTests.cs`, `ModeBadge_IsNeutral_*` and `ModeBadge_PartialValueOnAFinishedCall_*`; the wiring `ToolCall.ArgumentsOpen` in `ToolCallBlockTests.CreateFileTool_ReportsTheArgumentsAs*` |
| The badge receives the call's `mode`, including a tolerant non-string value that must not blank the block | `UIBlazor.Tests/Components/ToolViews/ToolCallBlockTests.cs`, `CreateFileTool_*` |
| The single homes: splitter parity, majority separator counted over bytes (incl. UTF-16), strict-UTF-8 probe, charset table, byte helpers | `ToolCore.Tests/TextFileCodecTests.cs` |
| Edit read path: binary refusal leaves the bytes alone, a declared `latin1` round-trips byte-exact, `utf-8-bom` keeps exactly ONE BOM | `ToolCore.Tests/FileUtilsTests.cs` |
| Edit batch orchestration: ordering, per-edit refusals, counters, the model-facing sentences | `ToolCore.Tests/EditBatchTests.cs` |
| Same rules in the VS Code host (stubbed fs): the writer, the reader's refusals, and the identity both file tools share | `VSCode/src/test/toolHandlers/fileWriter.test.ts`, `fileOps.test.ts`, `fileReader.test.ts` (incl. the `decodeTextBytes` / `decodeWorkspaceFileBytes` blocks) |
| The fixture-path translation that lets the mock tests run on the ubuntu runner, incl. the Unix half with the platform as a parameter | `ToolCore.Tests/MockPathsTests.cs` |
| Glob translator (`globToRegex`) | `VSCode/src/test/toolHandlers/editorConfig.test.ts` |

All three .NET test files above use `MockFileSystem`, which inherits the HOST's path rules with no
platform override — so every path handed to the mock goes through `MockPaths.Mock`. Untranslated, a
Windows literal is not an absolute path on Linux, every `.editorconfig` lookup misses, and the file
silently resolves to defaults (exactly how 33 tests failed on CI while passing locally).

Nothing above exercises the VS host's *wiring*: a regression in `ToolExecutor` between the JSON payload
and `EditBatch`/`FileWriter` escapes a unit test, which pins the tool core, not the hop into it.
`InvAit.Tests/` is an EMPTY scaffold, not a guard — the rule and reason live in
[batch.md](../edit-matching/batch.md#the-batch-lives-in-toolcore). Tracked in the local-only `todo.md`
(untracked, so unlinked), see [ports-and-tests.md](../edit-matching/ports-and-tests.md#known-limitations).
