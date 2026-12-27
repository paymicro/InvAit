# Write modes and `.editorconfig`

## Modes

`mode` is **required** in the schema; `overwrite` is what `null` means. `strict: true` expresses an
optional property by the null union, not omission, so a caller wanting the default must SEND `"mode": null`.

Accepted values (case-insensitive): `overwrite` (also `create` / `replace`), `append`, `prepend`. An
unknown value is a per-call failure — not an exception that aborts the tool batch — naming the valid values.

The alias table lives in **`Shared/Contracts/FileWriteModeNames.cs`**, not `ToolCore`; two consumers
resolve it FROM `Shared` — the host (`FileWriter.ParseMode`, mapping the canonical name to the
`FileWriteMode` enum) and the UI badge. A UI copy would claim `append` for a value the host appended
nothing for. `ToolCore.Tests/FileWriteModeNamesTests.cs` pins the table and its agreement with
`ParseMode`; the badge, unreachable from it, is pinned by `ToolCreateNewFileTests`, region `Mode badge`.

`FileWriteModeNames.IsPrefixOfAKnownMode` separates "still streaming" (`app`, a prefix of `append`) from
"the host refuses this" (`sideways`) — without it a chunk boundary inside the value made the badge
announce a refusal for a call that was never broken.

The VS Code host cannot consume a C# contract, so it keeps the **only other copy**, in
`VSCode/src/toolHandlers/fileWriter.ts` (`parseMode`): one home per host. Pinned by the `parseMode` block
in `VSCode/src/test/toolHandlers/fileWriter.test.ts`, mirroring the C# cases bar two language-shaped
differences: it adds the `undefined` nullish case a C# `string?` cannot express, and omits the lowercase
`'prepend'` and the `"  sideways  "` trim case `FileWriteModeNamesTests` carries. An alias added to
`FileWriteModeNames` must be added there too.

The badge is rendered for every mode, including `overwrite`, whenever the block has a file path —
`overwrite` being both the default AND the destructive mode. An unknown value is badged with its raw
text, trimmed (`"  sideways  "` badges `unknown mode: sideways`), in a danger style — never `overwrite`,
because the host rejects the call.

The badge names the mode the call REQUESTED, not the effect it had: both hosts ignore `mode` for a file
that does not exist yet (`WriteNew` never reads it, the VS Code writer reports `created` regardless), so
`append` next to "created successfully" is correct.

`ModeReceived` separates "the argument has not streamed in yet" from "the argument is explicitly null".
Both resolve to `overwrite`, but only the second is a mode the call asked for, so the badge stays neutral
(`tool-mode-pending`) until the argument is present — otherwise a call ending as `append` would show the
destructive warning for most of its stream.

The same strict-schema rule governs `edit_file`: every property of the top-level object and of each
nested `edits` entry is listed in `required`, a default sent as `null` — see
[arguments.md](../edit-matching/arguments.md#schema-and-arguments).

## `.editorconfig` support

Resolution walks from the file's directory up to the filesystem root, collecting `.editorconfig` files
and stopping at `root = true`; the closest file wins per property. Only two properties are read:

- `charset` — `utf-8`, `utf-8-bom`, `latin1`, `utf-16le`, `utf-16be`;
- `end_of_line` — `lf`, `crlf`, `cr`.

`unset` is not a value: it clears an inherited `charset` / `end_of_line` so the caller's default applies
again.

`latin1` can never be *detected* — no BOM identifies it — so it appears only as a declaration, with the
`(from .editorconfig)` marker.

Section patterns support the glob subset `*`, `**`, `?`, `[...]`, `{a,b}`, `{1..9}`. A pattern with no
`/` matches at any depth — so `**/` must match **zero** directories too, otherwise `[*.cs]` would not
apply to a file next to its own `.editorconfig` (a real bug in the first implementation, caught by the
resolver tests). Matching is case-insensitive; anything unsupported does not match and degrades to the
caller's default.

A numeric range too complex to expand behaves two ways:

- a REVERSED range — `[f{9..1}.cs]` — matches **nothing**. It used to fall into the "too wide to expand"
  branch and became `[0-9]+`, so the section applied its `charset` to every numbered file in the tree,
  the opposite of what the class doc promised;
- a range too wide to expand — a SPAN above 100 (`to - from > 100`), e.g. `{1..200}` — keeps the
  documented `[0-9]+` over-approximation: a small regex, not a thousand alternatives.

## A rotten `.editorconfig` must not break the write

The tree file arrives with the checked-out repository, so it is untrusted input — the READ included, not
only the parse. The rule is one sentence: **a `.editorconfig` that cannot be used contributes NOTHING,
and the write proceeds with the caller's defaults.** Three shapes implement it, tested in both hosts:

| Shape | Why it used to break |
|-------|----------------------|
| Header that cannot compile (`[z-a]x`, `[]`, `[!]`) | `ArgumentException` out of the resolver on the .NET side, `new RegExp` throwing on the JS side, so every write in the tree failed |
| File that cannot be READ (held by another process, ACLs, a share that went away) | `ReadAllText` / `readFileSync` threw out of the resolution walk — the promise above covered only the pattern half |
| A DIRECTORY named `.editorconfig` | `existsSync` answers true for a directory, so the following read threw `EISDIR`. .NET's `File.Exists` answers false, so the VS host was already safe — the VS Code host is the one that had to learn it |

`[!]` looks like the first row and is not: .NET rejects `[^]` as an unterminated set and ignores the
section, while JavaScript accepts `[^]` as "any character" and APPLIED it — one header, two different
trees. The translator now returns "matches nothing" for an empty class, and `[z-a]` is the portable way
to write a broken header in a test.

Unparseable LINES are skipped without ending the section they sit in, so junk in a hand-edited file costs
one line, not every setting below it. A BOM at the start is removed by the decoder in the VS host and by
`String.prototype.trim` (ZWNBSP is ECMAScript WhiteSpace) in the VS Code host. That holds for a **UTF-8**
BOM only: a UTF-16 `.editorconfig` is decoded by the VS host and read as NUL-laden junk by the VS Code
host, which contributes nothing.
