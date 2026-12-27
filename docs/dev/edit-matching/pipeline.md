# The pipeline

```
oldStr / newStr            file on disk
      │                         │
SplitEditText → TextLines   FileUtils.ReadFileWithMetadataAsync
      │                         │
 List string  ────────►  List string   (both are lines WITHOUT any line ending)
      │                         │
      └────► EditApplier.ApplyEdit  ──►  FileUtils.SaveFileAsync
```

The applier never sees a line ending: it takes and returns a list of lines. Line endings are decided at the two boundaries — the reader and `SplitEditText` in, the writer out.

## `SplitEditText` — the single normalisation point

`EditApplier.SplitEditText` is a ONE-LINE delegate to `TextLines.SplitEditText`; the splitter exists ONCE — `TextLines.FromText` is the only code that turns a text into a line list, for the file reader and the edit text alike. Both hosts used to do it inline (`Regex.Replace(oldStr, "\r", "").Split('\n')` in C#, `replace(/\r/g,'').split('\n')` in TS), with the same two defects:

1. **One trailing line break is a terminator.** `"line2\n"` used to split into `["line2", ""]` — a two-line block whose second line demanded a real empty line, so on a file whose next line had content the edit failed with `oldStr not found` although the line was there. That is the reported "sometimes does not find a line ending with `\n`", and it hits the most common single-line edit: models copy `oldStr` out of a numbered listing with its trailing newline. A SECOND trailing break is kept — there the model did address a trailing empty line.
2. **Mixed endings must meet.** A file may mix CRLF/LF/CR and the search block another mix. `FileUtils` already splits on `["\r\n", "\r", "\n"]`, so the only job left is to normalise the *search* text the same way before splitting; otherwise a stray `\r` stays inside a search line (it survives `Trim` comparisons by luck, not `StartsWith`/`EndsWith` partial matching on the raw target line).

Empty or missing text yields a single empty line — an empty `oldStr` addresses an empty file line (legacy semantics, pinned by `SplitEditText_EmptyText_ReturnsSingleEmptyLine`).

## Matching rules (authoritative: `EditApplier` header)

Case-insensitive; search lines are trimmed (their own indentation is ignored) and must occupy consecutive target lines. First block line may be truncated at the START, last line at the END, middle lines must match exactly; empty search lines match empty/whitespace-only target lines. A single-line search is a SUBSTRING match: at column 0 or mid-line only the matched part is replaced, so the rest of the line — including a trailing `// comment` — survives. An all-empty search block matches N consecutive empty lines and is never ambiguous — settled BEFORE `replaceAll` is looked at, since an empty search is not a pattern ([ambiguity.md](ambiguity.md#ambiguity-is-a-refusal-replaceall)).

`approximateLine` is a *preference*, not a filter: the ±5 window is searched first, and with no candidate there the search falls back to the WHOLE candidate set — never to the first match anywhere, since several candidates there are refused, so a bad hint costs an extra refusal, never a wrong line. Without a hint an exact whole-line block beats an earlier fragment match.

Edits apply bottom-to-top (descending `approximateLine`) so earlier edits cannot shift the lines a later one looks for; the index rule is in [batch.md](batch.md#the-batch-lives-in-toolcore).

A file the matcher cannot trust is refused before any search: above 2 MB, or binary, the edit is not attempted and the answer is `edit NOT attempted on <file>: <reason>` — deliberate, because `oldStr not found` would send the model off rewriting a search block that was never compared against anything.

A `null` `oldStr` (possible despite the non-nullable contract — `"oldStr": null` in JSON) is rejected per edit as `oldStr is missing`; it must NOT reach the matcher, where `SplitEditText(null)` returns `[""]` and would silently insert the replacement at the FIRST empty line of the file. An explicitly empty `oldStr` stays legal — the legacy "matches an empty file line" semantics. `newStr: null` is refused by name too: a null replacement is a malformed request, not an instruction to delete.

## Replacement

A fully matched line is replaced verbatim (the replacement keeps its own indentation). A truncated boundary line loses/receives only the matched fragment, keeping the rest of the line; a missing replacement line deletes the matched line; extra replacement lines go after the last matched line.

The tool cannot delete a *lone* line: `SplitEditText("")` is `[""]`, so an empty `newStr` rewrites the matched line to an empty one instead of removing it — "one empty line" and "no line" are the same payload. Removing a line means rewriting the file with `create_file`.
