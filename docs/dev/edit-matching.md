# Edit matching (`edit_file` / `edits`)

How a model-authored `oldStr` / `newStr` becomes an actual file change, and which invariants of that path must not be broken. Code, VS host: `ToolCore/EditApplier.cs` (the matcher), `ToolCore/EditBatch.cs` (the batch: per-edit validation, ordering, counters, every model-facing sentence) and `ToolCore/TextLines.cs` (the ONE splitter); `InvAit/Agent/ToolExecutor.EditFileAsync` only parses, resolves, checks, reads, calls `EditBatch.Apply` and saves. TS mirror: `VSCode/src/toolHandlers/diffMatch.ts`.

| Part | Answers |
|------|---------|
| [pipeline.md](edit-matching/pipeline.md) | The pipeline, `SplitEditText`, the matching rules, replacement |
| [ambiguity.md](edit-matching/ambiguity.md) | Ambiguity as a refusal, `SelectSingle`, `replaceAll` |
| [batch.md](edit-matching/batch.md) | `EditBatch`, the report shapes, the badges, why not in the host |
| [arguments.md](edit-matching/arguments.md) | The `edits`/`dryRun` schema, the field-by-field view, shape refusals |
| [read-files.md](edit-matching/read-files.md) | `ReadFilesPayload`: the same rules for `files`, dedup, answer shape |
| [ports-and-tests.md](edit-matching/ports-and-tests.md) | `FindInFile_*` names, the VS Code port, limitations, tests |

## Related

- [report.md](file-writes/report.md#tests) — the `create_file` side and its test coverage
