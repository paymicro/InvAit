# File identity

## One separator algorithm (was three)

A line ending is never guessed from the platform:

- **the MAJORITY wins** — the most frequent of CRLF / LF / CR;
- **ties are broken CRLF > LF > CR**: a tie means the file has no opinion;
- **a text with no line break has no opinion (`null`)**; each caller supplies its fallback — the writer
  prefers `.editorconfig` `end_of_line`, then `\n`; the reader uses `\n`.

One implementation, `TextFileCodec.DetectSeparator`, two call sites: the writer's separator for an
existing file (the `append` / `prepend` glue reuses it) and the reader's `Separator`. The count runs over
the file's **BYTES** on **character-unit boundaries** only: UTF-16 `0D 00 0A 00` is ONE CRLF, an
unaligned `00 0A` search in UTF-16BE straddles two characters.

Both hosts used to decide by PRESENCE (`Contains("\r\n")` / `includes('\r\n')`), so

```
a\r\nb\nc\nd\ne
```

was `crlf` in both. What HAD drifted was the fallbacks the two copies accumulated, plus a third answer in
the reader. `Environment.NewLine` and `os.EOL` are in neither host's **byte-deciding** code.

## `edit_file` identifies a file the same way

`create_file` and `edit_file` MUST agree about what a file IS;
`ToolCore/FileUtils.ReadFileWithMetadataAsync` walks the writer's ladder:

```
BOM                                   → that charset, body starts after the preamble
no BOM + NUL byte in the first 1 KB   → Binary, with a SkipReason
no BOM, bytes are strict UTF-8        → utf-8
not UTF-8, .editorconfig declares charset → that charset
not UTF-8, nothing declared           → Binary, with a SkipReason
```

The NUL guard runs only for a file WITHOUT a BOM: ASCII bytes inside UTF-16 contain NULs, so probing
first would declare every BOM-ed UTF-16/UTF-32 file binary. Before this change the read path decoded with
a plain UTF-8 `StreamReader`, so `edit_file` re-encoded a BOM-less cp1251/latin1 file into `U+FFFD` bytes
and **reported success** — the defect already fixed on `create_file`.

The VS Code reader (`VSCode/src/toolHandlers/fileReader.ts`) walks the same ladder, including the
`.editorconfig` fallback — it briefly did not, which left a cp1251 file in a `charset = latin1` tree
editable in Visual Studio and unreadable in VS Code. Both hosts own the ladder once (`encoding.ts`
over there).

Three refusals:

- `file has no BOM and is not valid UTF-8, and .editorconfig declares no charset. Add charset to .editorconfig, or edit the file with bash.`
- `file has no BOM and is not valid UTF-8, and .editorconfig declares charset '{X}', which is not supported. Declare a supported charset, or edit the file with bash.`
- `file is not valid {charsetName}: {decoder message}` — a BOM named the encoding and the body
  contradicts it. Nothing is decoded with replacement characters — that is what used to get written back
  into the file.

The VS Code reader had the same hole a layer down: Node throws nothing on bad bytes — `toString('utf8')`
substitutes `U+FFFD`, `utf16le` drops an odd trailing byte, the UTF-32 decoder clamps an out-of-range
unit — so it **re-encodes what it decoded and refuses when the bytes do not come back**. The write paths
are symmetric: the .NET writer encodes with a THROWING fallback, the VS Code writer calls `encodeStrict`
and writes nothing when it fails — it used to use `encode` and turn `привет` into `??????` in a `charset
= latin1` tree.

One deliberate asymmetry: an `overwrite` reads only the first 64 KB (both hosts, same window) — where the
preamble and the first line breaks live. That window decides the BOM, the separator AND the strict-UTF-8
verdict, so a non-UTF-8 byte past it is undetected. `append` / `prepend` read the whole file.

The read path also carries the **two-encoding split** out of `FileIdentity`: `FileReadResult.Encoding` is
the SAVING encoding (it carries the preamble, so `SaveFileAsync`'s `StreamWriter` round-trips exactly ONE
BOM); the body codec emits none. Collapsing them drops the BOM of every `utf-8-bom` / UTF-16 file.

## `read_files` asks the same question, with different consequences

`read_files` used to be one line — `fs.readFileSync(absPath, 'utf-8')` — while `edit_file` walked the
ladder above: a UTF-16 file reached the model as mojibake (a `U+FFFD` pair where its BOM was, a NUL
between characters), a BOM-ed UTF-8 file kept the `U+FEFF` glued to its first line, a BOM-less cp1251
file was decoded with replacement characters and reported as read.

Both tools now ask ONE function, `decodeWorkspaceFileBytes`: the ladder above plus the decode verified by
re-encoding. The DECISION is shared; the CONSEQUENCES are not:

| | `edit_file` (`readFileWithMetadata`) | `read_files` |
|---|---|---|
| Size window | 2 MB, refused above it | none — the 2000-line cap applies to the slice, not to the file |
| Answer | `FileMetadata` with `status` / `skipReason` | that ONE entry gets `error` and no `lines` |

A DECODE refusal is per entry, not per call: the other files still come back — the partial success
`FileContent.Error` gives in the VS host. A SHAPE refusal (an entry without a `path`, a non-object entry,
an unusable range) refuses the whole call before any file is read — see
[edit-matching.md](../edit-matching.md). `startLine` / `lineCount` apply to the DECODED line list.

The .NET host reads this tool through `File.ReadLines`, i.e. a `StreamReader` with BOM detection: a
BOM-tagged file is decoded by its own preamble and the preamble never reaches the text, so a BOM-ed file
was only ever garbled in the VS Code host. That path skips the rest of the ladder: a BOM-less non-UTF-8
file arrives as `U+FFFD` content instead of a refusal, a BOM-less UTF-16 file as text with NULs where
this host says `file looks binary`.

Cost, accepted: the verification re-encodes the decoded text, so one read holds the bytes, the text and a copy — a JS string is UTF-16, so an ASCII/UTF-8 file peaks at roughly FOUR times its size before the line
array and the JSON payload exist. The edit path avoids it above 2 MB.

Not covered by this ladder, in the same host: `read_open_file` (the active editor's file) and `grep`
still decode `'utf-8'`, so they can garble a UTF-16 or BOM-ed file.
