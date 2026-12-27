# `read_files` has the same rule, in `ReadFilesPayload`

`ToolCore/ReadFilesPayload.cs` is to `files` what `EditPayload` is to `edits`: the one place deciding
readability, normalises, deduplicates and words the refusal. It replaces a text that could not be right —
the binder swallowed the error, so the host could only guess:

```
Failed to read 'files': each entry needs a 'path' string. Nothing was read.
```

A model that sent `"startLine": "120"` — a string, very common — was told to check its `path` and went to
fix something already correct. (`edits` had the sibling defect with a CLR type name and a `$[0]` index;
both tools now say which entry, which field, which literal.)

| Payload | Refusal |
|---------|---------|
| `files` missing or `null` | `Failed to read 'files': the value is missing. Send a JSON array of reads, e.g. [{"path": "src/File.cs"}]. Nothing was read.` |
| `files` is not an array | `Failed to read 'files': expected a JSON array, received the string "oops". Nothing was read.` |
| an element is `null`, a string or a number | `Failed to read 'files': entry 2 of 3 must be a JSON object with a 'path', received null. Nothing was read.` |
| `path` missing, `null`, blank or not a string | `Failed to read 'files': entry 1 of 2 has no 'path'. Each entry needs a 'path' string. Nothing was read.` |
| `startLine` / `lineCount` is not a whole number or null | `Failed to read 'files': entry 1 of 2: 'startLine' must be a whole line number between 1 and 100000, written as plain digits, or null for no range, received the string "3". Nothing was read.` |
| the same, past `MaxLineNumber` | `Failed to read 'files': entry 1 of 2: 'lineCount' must be a whole line number between 1 and 100000, written as plain digits, or null for no range, received the number 3000000000. Nothing was read.` |

Invariants:

- **One refusal for the whole call, before any file is touched.** `read_files` puts per-file errors in
  `FileContent.Error`, so a bad ENTRY seemed to belong there; an entry with no usable path has no file:
  `GetAbsolutePath` outside the per-file `try` made `{"files":[{"path":""},{"path":"a.cs"}]}` answer
  `Path cannot be null or empty.`, `a.cs` unread.
- **`null`, `0`, `1` and `-1` are ONE request**, collapsed to `-1` before the dedup key: two spellings
  became two identical entries the model paid for twice. `1` folds as the SAME slice as "no range"
  (skipCount 0): `{startLine: null, lineCount: 2}` and `{startLine: 1, lineCount: 2}` are one read.
  `lineCount: 1` is a COUNT, not a coordinate, and is NOT folded.
- **The dedup key is the WHOLE request**: case-insensitive path plus both bounds. A path-only key silently
  dropped a file's second range: a shorter answer than was sent.
- **The answer's SHAPE follows the unix tools the model already knows** (`FileContentFormatter`). A
  numbered line is `N:line` (as `grep -n` prints). A file's NAME prints only when needed: one file read
  in full through `read_files` is the file itself — no header, numbers or fence, what `cat` gives; a
  SLICE is numbered from its `startLine` and unnamed; several entries are each `### path` and numbered;
  an error entry and an empty file keep their `### path` (the error text names no file). The number is
  the ORDINAL in what the model received, from the slice's `startLine`.
- **`grep` prints the SAME `N:line` separator.** It used to print `%4d | line`. Only the SEPARATOR is
  shared: `grep` keeps its 4-wide padding and `>` marker (naming the matching line; context unmarked),
  and `Matches: N` / `### path` / `---` between groups are unchanged. The unification stops here —
  `find_references` (`path:line | code`) and `get_errors` (`path | line:N`) still print `|`. Both hosts print
  it (`ToolExecutor.GrepSearchAsync`, `search.ts`); only the VS Code host tests it. A line over 200
  characters is cut the same way in both: 197 characters plus `...`.
- **The name is printed whenever the model did not supply it.** `read_files` carries the path in its
  arguments, so it may omit the header; `read_open_file` takes NO arguments (the path comes from the
  IDE), so it must name the file — a bare content block is unattributable, and a sub-agent has no
  "active file" block either. The tool name is a parameter of `Format`/`FormatContent`; a caller passing
  none gets the SAFE shape.
- **A slice is marked by `StartLine`, even one starting at line 1.** The hosts set it whenever the read
  was a SLICE — `lineCount` set, or `startLine` past the top — so a `lineCount: 10` read of a 500-line
  file carries `startLine: 1`; without it the read arrived as `null` and the model could not tell 10
  lines from 500. `null` therefore means "the whole file" and is the ONLY thing printed unnumbered.
  The rule is one function, `ReadFilesPayload.SliceStartLine` in `ToolCore` (where `ToolCore.Tests` pins
  it); the VS Code host repeats it in `fileOps.ts` and pins it in `fileOps.test.ts`.
- **A path that appears more than once gets its range in the header**: `### path (lines 3-7)`. The
  range is a DISAMBIGUATOR — a unique path keeps the bare `### path`, an entry with no slice has none to
  name. The old rule keyed on `StartLine is not null`, which could not see two slices both starting at
  line 1: two byte-identical headers. A TRUNCATED read counts as a slice:
  `TotalLines` is set only when the read hit the 2000-line cap, so its lines are numbered even without
  `StartLine`.
- **Two FAILED reads of one file stay indistinguishable.** Hosts do not carry the requested range onto a
  failure — `FileContent.StartLine` is the start of the returned SLICE and a failure has none —
  so `### path` prints twice with no range. Accepted: a field reporting a range nobody returned would lie.
- **The numbers are the FILTERED ordinals, not the file's line numbers.** `ContentFilterService` strips
  comment and blank lines and copies `StartLine` verbatim, so `N:line` counts the lines that survived:
  line 7 of the file can print as `3:`. The map is honest about what the model RECEIVED: the file's numbers
  would name lines it cannot see.
- **The truncation notice inherits that — a known rough edge.** `Use startLine=N` is computed from the
  same ordinals (`SliceRange`), so with the filter on it offers a `startLine` too large for the
  file: a filtered read of lines 1-2000 suggests `startLine=1501`. The notice is only a HINT; the
  file's real line numbers would disagree with the `N:line` labels. Left as is, so nobody
  "fixes" half of the pair.
- **A range is refused, never folded.** Folding `1.5`, `"3"` or `3000000000` to "no range" answered
  with the ENTIRE file, while the other host refused the call.
- **A line number must be a PLAIN INTEGER, and is bounded.** The test is `TryGetInt32` on the
  literal's own text — an optionally-signed run of digits, nothing else. It cannot test a
  PARSED value: every API that reads a fraction rounds first (`TryGetDecimal` keeps 28–29 significant
  digits), so `1e-29` arrived as `0` — "no range", i.e. the whole file — and 29 nines as `1`. The cost
  is a refused SPELLING (`118.0`, `1e2`). The bound (`MaxLineNumber`, 100 000) answers a number past it
  with the allowed range.
- **Property names are read ignoring case**, as `System.Text.Json` did with `PropertyNameCaseInsensitive`
  and the approval card with `OrdinalIgnoreCase`: a case-sensitive read refuses `{"Path": "a.cs"}`, which the UI
  just rendered valid.
- **The shape helpers live once**, in `JsonShape`: the case-insensitive lookup, the echoed literal
  (cut at 60 characters, surrogate-safe, closing quote restored) and the plain-integer test. A second copy is how the two tools
  disagree.
