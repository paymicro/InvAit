# File write rules

## Code homes

VS host: `ToolCore/FileWriter.cs` (the write path) over four single homes — `ToolCore/FileIdentity.cs`
(BOM ladder, two-encoding split), `ToolCore/TextFileCodec.cs` (strict encode, strict-UTF-8 probe, the
ONE separator algorithm, charset table, EOL and byte helpers), `ToolCore/TextLines.cs` (the ONE
splitter), `ToolCore/FileUtils.cs` (the read path). `.editorconfig` resolution is
`ToolCore/EditorConfig.cs`; `EditorConfigSettings.CreateEncoding` delegates to
`TextFileCodec.CreateEncoding`.

VS Code mirror: `VSCode/src/toolHandlers/fileWriter.ts` + `fileReader.ts` + `encoding.ts` +
`editorConfig.ts`; everything encoding-shaped is `encoding.ts`, which imports NOTHING (no `fs`, no
`path`) — that makes it testable without stubs. Both file tools ask `decodeWorkspaceFileBytes` in
`fileReader.ts`; the ladder under it, `decodeTextBytes`, is what the unit tests drive.

## The defect this replaces

The old implementation was one line — `File.WriteAllText(path, content, Encoding.UTF8)` in the VS host,
`fs.writeFileSync(path, content, 'utf-8')` in VS Code — and both ignored the tree. In .NET
`Encoding.UTF8` means **UTF-8 with a BOM**, so every file the tool created in a `charset = utf-8`
repository started with `EF BB BF`: git shows the first line changed, C# sees a stray U+FEFF before the
first token, JSON parsers reject the document. Twelve files in this repository still start with a BOM
(vendored `_content` assets restored from NuGet are not counted); the local-only `todo.md` carries the
list and the re-count command, unlinked as untracked. Node mirrored it: `'utf-8'` never writes a BOM, so
a `charset = utf-8-bom` tree got files that violate its own rule.

## Rules

| Situation | Encoding | Line endings |
|-----------|----------|--------------|
| New file, `.editorconfig` resolves `charset` | that charset | `end_of_line` if it resolves, else content verbatim |
| New file, no `.editorconfig` value | UTF-8 **without** BOM | content verbatim — no guessing at the platform newline |
| Existing file whose first bytes are a BOM | sniffed: `utf-8-bom`, `utf-16le`, `utf-16be`, `utf-32le`, `utf-32be` | the new text is normalised to the file's dominant separator |
| Existing file, no BOM, bytes are strict UTF-8 | `utf-8` | same |
| Existing file, no BOM, **not** strict UTF-8, no `charset` declared | **refused**, nothing is written | — |
| Existing file, no BOM, **not** strict UTF-8, `charset` declared | that charset, reported `(from .editorconfig)` | same |
| Existing file, `append` / `prepend` | the existing bytes are concatenated, never re-encoded | the glue is the file's dominant separator: for `append` added when the **existing bytes** end with no line break of any kind, for `prepend` when the **new text** does — prepending is the side that runs into the old first line |
| Existing file, `overwrite` | the existing bytes are **deleted**; the body is encoded fresh | the new text is normalised to the file's dominant separator; `.editorconfig` `end_of_line` only when the file has no break of its own |
| A character the resolved charset cannot represent | the write **fails** | — |
| Content starts with `U+FEFF` | the leading `U+FEFF` is stripped, **reported** — the BOM is the writer's, never the content's | — |

Verbatim: rewriting `\n` into `\r\n` for a Windows host is a change nobody asked for.

Re-encoding is a semantic change — its bytes, and for `latin1` even its characters — so an existing file
is *identified* first: sniff a BOM, else probe strict UTF-8, else **fail closed**. With no `charset`
declared, a guess would corrupt a `cp1251` or `latin1` file in a `charset = utf-8` tree; only a `charset`
declaration may name the encoding of a chunk the writer cannot identify, and the report marks it
`(from .editorconfig)`. Converting a tree is a formatter's job (`dotnet format`, an IDE action).

A declared `charset` names an encoding; it does **not** let the write add a BOM to a file that has none:
the preamble comes from the file's own identity, and here the file has no BOM by definition, so
`charset = utf-8-bom` over a BOM-less file leaves it BOM-less. The VS Code host used to take the preamble
from the charset table instead: the same approved call produced `6F 6B` in Visual Studio and
`EF BB BF 6F 6B` in VS Code, and with `charset = utf-16le` it also injected `FF FE` and encoded the new
text as UTF-16 into a body that was not. Its own `append` could never add a BOM (it concatenates raw
bytes), so the same charset disagreed with itself.

`Encoding:` in the report tells you what the file is *now*.

Appending an empty string is a no-op that touches nothing — not even the file's mtime — and says
`Nothing to append to <path>: the content was empty and the file was not modified.` The sentence names
only `append` for both modes: the intent is the same. A body that was nothing but a `U+FEFF` counts as
empty, because the strip runs BEFORE this check. An ABSENT `content` is refused before the writer is
reached: it used to become `""`, and `overwrite` does not treat an empty body as a no-op (creating an
empty file is legitimate), so one missing field truncated a file to nothing and reported success.

The glue rule used to test the *dominant* separator instead, so a file ending with a lone `\n` in a CRLF
file got a second break and a blank line before the appended text — and the two hosts answered
differently on that same input.

A `U+FEFF` a model pasted into the content is stripped **unconditionally**: the BOM belongs to the
encoding the writer resolved, so a character arriving as text is always a second one — at the start of
an overwritten body, or buried inside an append. For `charset = utf-8-bom` the old guard did not fire at
all and the file came out with two BOMs in a row. The writer only removes a BOM that arrived as text,
never invents one; both hosts strip it on both paths.
