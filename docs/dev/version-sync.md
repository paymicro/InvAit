# Version sync

`Shared/Constants.cs` holds the product version as a compile-time constant:

```csharp
public const string Version = "0.1.9";
```

Every other file that carries a version is **written from it** by `VersionSync`, a console tool that
runs before the build. A version bump is therefore ONE edit — `Constants.Version` — and no file can
be left behind.

## Why a tool and not a script

The version is read as the **compile-time constant** `Constants.Version`, through a
`ProjectReference` on `Shared.csproj`. A PowerShell script would have to parse
`Shared/Constants.cs` as text: a regex over the source keeps working while the file is reformatted
and silently writes a stale number the day the constant moves. The tool cannot drift from the
constant because it does not read the file — it links the assembly.

`dotnet` is not a new dependency: `InvAit.csproj` already calls `dotnet publish` for `UIBlazor` and
`McpHost` through `Exec` targets, so any machine that can build the VSIX can run the tool.

## The sites

`VersionFileRewriter.Sites` is the list. Each entry is a path plus a pure `string → string` rule.

| File | What is written | Why the rule is not a plain search-and-replace |
|------|-----------------|-----------------------------------------------|
| `InvAit/source.extension.vsixmanifest` | `<Identity Version>` | The manifest carries FOUR `Version` attributes and three are version RANGES (`"[17.14, 18.0)"`, `"[4.5,)"`, `"[17.0,)"`). A bare `Version="..."` pattern rewrites whichever comes first. |
| `InvAit/Properties/AssemblyInfo.cs` | `AssemblyVersion`, `AssemblyFileVersion` | The template ships a commented-out `// [assembly: AssemblyVersion("1.0.*")]`. An unanchored pattern matches it as a second occurrence and the rule refuses the file as ambiguous — hence the start-of-line anchor. Assembly versions are always four parts, so a three-part `Constants.Version` gains a trailing `.0`. |
| `VSCode/package.json` | top-level `"version"`, and the `installVsix` script | `"version"` also appears in `engines` and in contributes entries. `invaitcode-` also prefixes the view id `invaitcode-sidebar`, so the script rule is anchored on the `.vsix` tail. |
| `VSCode/package-lock.json` | root `"version"` and `packages[""]."version"` | npm records the project's own version twice, and every dependency has its own `"version"`. A lock file whose two copies disagree with `package.json` makes `npm ci` fail. |
| `VSCode/src/mcpClientRegistry.ts` | the MCP `Client` implementation version | The value the extension reports to an MCP server in the initialize handshake. |

## The rules are splices, not re-serialisations

Each rule locates the value's **source span** and replaces only those characters
(`JsonValueSpan` for JSON, a regex group for the rest). Writing a document back through a
serialiser would reformat it — indentation, key order, trailing newline — turning a one-character
bump into a thousands-of-lines diff; on `package-lock.json` npm then rewrites the file back on the
next install, so the churn would never settle.

Byte-level details that are preserved, because losing them is invisible in review:

- **BOM.** The manifest has one, `package.json` does not. The tool reads the bytes, notes the BOM,
  and writes the same BOM back.
- **Line endings.** The manifest is CRLF, the rest LF. The rules never touch a newline, so both
  survive — a rule that normalised them would produce a 28-line diff for a one-character change.

## Every rule verifies itself, and fails loudly

A rule that matched zero times, or more than once, throws and the build fails with a message naming
the file and the site. After the splice the file is re-parsed (`XDocument` / `JsonDocument`) and the
value read back.

This is deliberate. A rule that goes dead and shrugs leaves a **green build shipping a VSIX with the
previous release's number** — the exact failure the tool exists to remove. The message says to fix
the rule rather than the version by hand, because the rule is what is wrong.

## Idempotency

A file that already carries the right number is **not rewritten**. Touching it would move its
timestamp on every build, re-triggering whatever depends on it and leaving a diff that says nothing.
The tool prints `up to date` for those files.

## Where it is invoked

Two hooks, because the two hosts package differently:

| Host | Hook | Covers |
|------|------|--------|
| Visual Studio | `SyncVersionFiles` target in `InvAit.csproj`, `BeforeTargets="BeforeBuild"` | `msbuild` / `buildRelease.cmd` |
| VS Code | `prebundle` and `precompile` npm scripts in `VSCode/package.json` | `npm run bundle`, `vsce package` (→ `vscode:prepublish` → `bundle`), `npm run compile` (the `VsCode.esproj` build command) |

`BeforeBuild` is early enough: `CreateVsixContainer` lives in `PrepareForRunDependsOn`, which runs
after `Compile`, and `FindSourceVsixManifest` / `DetokenizeVsixManifestFile` later still — so the
manifest the target rewrites is the one that ends up inside the `.vsix`. It is also late enough not
to fire on a design-time build, so opening the editor does not start a `dotnet run`.

The tool is called through **`Exec`, never a `ProjectReference`**: `AssignDefaultVSIXProjectOutputGroups`
pulls every referenced project's output into the VSIX, so a reference would ship the tool inside the
extension.

## Command line

```
dotnet run --project VersionSync/VersionSync.csproj [-- --root <dir>] [--check] [--quiet]
```

- `--root <dir>` — repository root. Discovered by default by walking up from the binary until it
  meets `Shared/Constants.cs`, deliberately NOT from the current directory: the two callers start in
  different places (`InvAit\` and `VSCode\`), and a path resolved against the caller's cwd is how a
  script ends up editing the parent of the repository.
- `--check` — report out-of-sync files and exit non-zero instead of writing. For a CI gate.
- `--quiet` — print only what changed. Used by both hooks.

## What the tool does NOT own

`VSCode/src/test/networkProxy.test.ts` carries `InvAit/0.1.4` in a User-Agent fixture. It is a test
literal asserting that the header is injected verbatim, not a version site — the real value comes
from `context.extension.packageJSON.version` at activation.

`InvAit/InvAitPackage.cs` reads `Constants.Version` directly for `[InstalledProductRegistration]`,
and `ChatControl.xaml.cs` builds the WebView2 User-Agent from `Constants.Name`/`Constants.Version`.
Those are compile-time references, so they cannot drift and need no rule.
