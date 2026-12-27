# The batch lives in `ToolCore`

`ToolCore/EditBatch.cs` (public) owns the whole in-memory orchestration of `edit_file`: per-edit validation, the ordering, the `EditOutcome` switch, the counters, and the strings the model reads back. `EditBatchResult` exposes `AppliedEdits`, `TotalReplacements`, `TotalEdits`, `Failures`, `AnyApplied`, `File` and `FormatReport(bool dryRun, string? normalisedSeparator = null)`; the report's three shapes are the dry-run sentence, the "nothing applied" refusal and the success sentence, each followed by the per-edit failure list. The mixed-line-ending note is built HERE too — the caller passes the separator the read reported and `FormatReport` decides whether there is anything to say:

```
Note: the file had mixed line endings; it was rewritten with '{X}' throughout.
```

The sentence starts its own line and does **not** say "where the edit touched it": the write re-joins EVERY line with the chosen separator, so untouched lines change ending too. The earlier wording promised a precision the write does not have, and it merged into the last failure bullet because the failure list does not end with a line break. No model-facing sentence is assembled in a host — a sentence built twice eventually differs twice. The `crlf`/`cr`/`lf` mapping has ONE owner, `TextFileCodec.SeparatorName`, called directly by `FormatReport`.

There is **no batch-wide `replaceAll`**. It existed as an `EditBatch.Apply` parameter and the VS host read it from a payload key the tool schema never declared, so it was false on every real call and only `EditBatchTests` could turn it on — a switch the model could not reach. `DiffEdit.ReplaceAll` (per edit, `bool?`, `null` = false) is the form the schema actually declares.

Because the flag is per edit, the UI badges it as a **ratio over the edits the call carries** (`replaceAll 1/2 edits`), not as a flag and not as a replacement count: a boolean flag would read as "the whole batch replaces everything", and the earlier `×N` label was worse than imprecise — misleading, since next to `1/2 edits, 4 replacements` a `×1` badge reads as "one replacement". The replacement count **cannot** appear in the badge at all: it is a property of the FILE, learned only by running the call, while the badge renders from the arguments. The per-edit detail stays in the tool arguments the badge summarises — no per-edit marker is rendered. It appears only when at least one received edit carries the flag (unlike the `create_file` mode badge, which always renders), and counts only the edits already received, so a partially streamed batch shows a partial ratio.

The count is computed in `DiffView.OnParametersSet` next to the diff parsing — not in a computed getter — because the header re-renders on every streamed args chunk. It is assigned OUTSIDE the re-parse gate: flipping `replaceAll` on an already-parsed edit leaves the character sum and the edit count identical, so a gate-guarded assignment would leave a stale badge. `dryRun` gets its own badge for the same reason — a successful-looking diff is otherwise indistinguishable from a real write — and it is a WARNING, not informational: it reports that NOTHING was written, while "info" reads as a neutral remark about a completed action, the exact misreading it exists to prevent. Both styles are pinned by tests.

Two things there are load-bearing:

- **Ordering** is descending `approximateLine` ([pipeline.md](pipeline.md#matching-rules-authoritative-editapplier-header)), and the report numbers every edit by its index in the MODEL's request, not in the sorted copy — a model that re-sends "edit 2" means the same edit it sent.
- **The outcome switch has no absorbing `default:`.** `NotFound` and `Ambiguous` are classified, and `default:` throws `ArgumentOutOfRangeException`. It used to be `NotFound` / `Ambiguous` / `default: appliedEdits++`, so a new `EditOutcome` member would have had a REFUSED edit counted as applied, the write gate (`AnyApplied`) would have opened, the file would have been rewritten unchanged and the model would have read "Changes successfully applied". A new outcome must be classified here, not absorbed.

## Why the batch is not in the host

`InvAit` targets .NET Framework 4.8 against the VS SDK and has no usable test harness, so it must stay logic-free: anything that can be wrong belongs in `ToolCore`, where `ToolCore.Tests` covers it. `ToolExecutor.EditFileAsync` followed that rule and shrank from ~180 lines to ~91 — it now only parses, resolves, checks, reads, calls `EditBatch.Apply` and saves. Before, the counting, the ordering and every model-facing sentence were reachable only by hand through a WebView2 round trip.

`InvAit.Tests/InvAit.Tests.csproj` exists as an EMPTY scaffold — zero `.cs` files, not listed in `InvAit.slnx` — and is NOT the guard. The guard is `ToolCore.Tests` + `UIBlazor.Tests` + the VS Code mocha suite; anything the host keeps for itself is untested by construction.
