# Schema and arguments

`edit_file` obeys the strict-schema rule of every other tool: optionality is only the null union, so the
top-level object AND each nested `edits` entry list EVERY property in `required`, a default sent as `null`,
never omitted. `dryRun` is optional too: `true` computes the edit in memory.

That rule is why `read_files.startLine`/`lineCount` are `int?`, not `int` with a sentinel: `[DefaultValue]`
declares `null` in the schema while the type stays non-nullable, so the binder swallows the parse exception and
the WHOLE call is lost; with `int` the model invented the `-1` sentinel on every call.

### A file-tool view reads its arguments FIELD BY FIELD

`ToolCallBlock` (the approval card for `edit_file` and `create_file`) reads each argument from the raw JSON
with `ReadProperty` + `GetString`/`GetInt`/`GetBool`, case-insensitive, NOT through
`JsonUtils.DeserializeAnonymousType`: that helper answers a throw with ALL DEFAULTS, so one wrong type inside
`edits` gave a card with no path and no diff — a call the user could not be shown. `ask_user`,
`delegate_task` and `bash` deserialize into an anonymous type: a flat shape where a wrong type costs one field.

### A value cut by a chunk boundary is "still arriving", not a refusal

While `ToolCall.ArgumentsOpen` is true the arguments string is a PREFIX of the real payload, so a wrong value may
not have arrived. `FileWriteModeNames.IsPrefixOfAKnownMode` separates the two: `app` prefixes `append`
(still streaming), `sideways` is a refusal the host would give. `PrepareToolsForApprovals` clears `ArgumentsOpen`
once the arguments are final — after which that value IS the refusal. An earlier refusal flashes "unknown
mode" over a call that was never broken.

## Shape refusals name the edit, the field and the value

`ToolCore/EditPayload.cs` is the ONLY place that decides whether the `edits` array is readable, and that words a
refusal. The host calls
`EditPayload.TryParse(args.GetValue("edits"), out edits, out refusal)`; `EditBatch` owns the value semantics
(`oldStr is missing`, `oldStr not found`, the ambiguity report).

Why not `JsonUtils.GetObject<List<DiffEdit>>`: it re-serialised the raw `edits` element with
`WriteIndented = true` for `System.Text.Json` to bind, so a type error carried a position in a document
the model never sent:

```
Failed to read 'edits': The JSON value could not be converted to
System.Nullable`1[System.Boolean]. Path: $[0].replaceAll | LineNumber: 5 | BytePositionInLine: 20.
```

The model had sent ONE LINE: "Line 5, byte 20" was the pretty-printed copy's geometry. The sentence named no
edit, no field beyond the path and — the part that cost a turn — not the value it choked on, so the retry was
a guess. Behind it sat a fixed hint ("each edit needs `oldStr` and `newStr` strings") asserting a cause the
code did not know, on a payload with both fields present.

| Payload | Refusal |
|---------|---------|
| `edits` missing or `null` | `'edits' is missing: send a JSON array of edits, e.g. [{…}]. Nothing was changed.` |
| `edits` is an object, string or number | `'edits' must be a JSON array of edit objects, received the string "line A". Nothing was changed.` |
| an element is a string or a number | `edit 2 of 3: must be a JSON object with 'oldStr' and 'newStr', received the number 7. Nothing was changed.` |
| `oldStr` / `newStr` is not a string | `edit 1 of 2 (line 118): 'newStr' must be a string, received the number 42. Nothing was changed.` |
| `approximateLine` is not an integer or null | `edit 1 of 1: 'approximateLine' must be an integer or null, received the string "12". Nothing was changed.` |
| `approximateLine` is a BLANK string (`""`, `"   "`) | NOT a refusal: the same "no hint" as null, in BOTH hosts (`JsonShape.ReadLineNumber` / `fileOps.ts`). Weak models spell the absence with an empty string, and refusing that punished a synonym of a legal call. A NON-blank string stays refused. The same fold applies to `read_files` `startLine`/`lineCount`. |
| `replaceAll` is not true/false/null | `edit 1 of 1: 'replaceAll' must be true, false or null, received the string "". Nothing was changed.` |

Invariants:

- **Label = `EditBatch.EditLabel`.** `edit 2 of 3 (line 42)`, 1-based, the hint printed only when the model
  sent one; shape and match refusals share sentence and index.
- **The received value is echoed**, cut to 60 characters and marked with `…`. `""` and `"yes"` are distinct
  mistakes; "received a string" left the model guessing.
- **No JSON path, no line, no byte offset, ever.** `EditPayloadTests` and `ReadFilesPayloadTests` assert their refusals
  against `LineNumber` / `BytePositionInLine` / `Path: $` / `could not be converted` /
  `System.Nullable` so the old text cannot come back. The only message still from `System.Text.Json` is a
  CLR-object caller's (`JsonShape.TryAsElement`), via `JsonUtils.DescribeParseError`: position cut,
  `Path: $[0].x` stays.
- **A JSON `null` ELEMENT is not a shape error.** It stays a null `DiffEdit` and `EditBatch` refuses it PER
  EDIT ("the edit is null"), so its siblings still apply; a batch-wide refusal would discard a nearly valid
  call. A string or number there leaves nothing to hand `EditBatch`.
- **An `approximateLine` must be a PLAIN INTEGER** — `TryGetInt32` on the literal's own text (why a parsed
  value cannot be tested: [read-files.md](read-files.md#read_files-has-the-same-rule-in-readfilespayload)),
  so `118` is a hint and `118.0` / `1e2` / `1.5` are refused, stated as what the field needs. An
  earlier version accepted the first two and paid with a hand-written grammar whose first draft turned
  `1.5e1` into 150 — a silent off-by-ten in the line an edit lands on.
- **Any shape error refuses the WHOLE batch.** Applying the edits that parse while dropping another's
  `replaceAll` would rewrite one occurrence where the model asked for all.

The VS Code host keeps the same table in `fileOps.ts` (`describeValue` + the shape loops), same words: extend both
in one change. The hosts need NOT be identical — different IDEs — but a user-shown refusal must not
contradict itself. Differences the languages force are written down:

- JavaScript cannot recover the source text after `JSON.parse`: `1e3` reads `the number 1000` here, `…992`
  for `9007199254740993`, `the number 1e3` there, and an object loses its spacing.
- So `118.0` and `1e2` are refused by C# and accepted here: the fraction is gone by the time this
  host sees it, and recovering it would need the raw payload, which a webview handler does not get. The
  direction is safe — a value that reaches the applier reads the same in both — and the SENTENCE is shared.
