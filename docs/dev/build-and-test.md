# Building and testing

How the VSIX is produced, why only MSBuild produces it, and how each suite runs.

Owner of this topic: any change to `InvAit/scripts/buildRelease.cmd`, the `Exec` targets of
`InvAit.csproj`, `global.json`, `ToolCore.Tests/IntegrationGate.cs`, the jobs of
`.github/workflows/coverage.yml`, or a test-output seam (`ConsoleUtils.Writer`, `ConsoleSeam`,
`UIBlazor.Tests/TestSetup.cs`, `SilentJsRuntime`, `McpClientRegistry`'s log delegates) belongs
here in the SAME change.

## The VSIX build

One command: `InvAit\scripts\buildRelease.cmd`. It finds the Visual Studio installation with
`vswhere -latest -property installationPath`, calls its `Common7\Tools\VsDevCmd.bat`, then runs
`msbuild "%~dp0..\InvAit.csproj" /t:Rebuild /p:Configuration=Release /restore`.

```mermaid
graph LR
  CMD buildRelease.cmd --> VSD VsDevCmd.bat --> MSB msbuild InvAit.csproj Rebuild Release restore
  MSB --> UI IncludeUIBlazorInVsix --> VSIX InvAit.vsix
  MSB --> MCP IncludeMcpHostInVsix --> VSIX
```

Both embedded hosts are published by `InvAit.csproj` itself through `Exec` targets:

| Target | Output | Read by |
|--------|--------|---------|
| `IncludeUIBlazorInVsix` | `dotnet publish UIBlazor` → `InvAit\UI` | `ChatControl.xaml.cs` as `blazorui.local` |
| `IncludeMcpHostInVsix` | `dotnet publish McpHost` → `InvAit\MCPHost` | the VS side starts it |

The build writes `InvAit\bin\Release\InvAit.vsix`, which `reinstallVsixFromRelease.cmd` installs;
`SyncVersionFiles` runs `VersionSync` the same way before `BeforeBuild`.

## Why InvAit needs MSBuild

`dotnet build InvAit/InvAit.csproj` fails, and the failure misleads. The project is a legacy
`ToolsVersion="15.0"` .NET Framework 4.8 project against the VS SDK, whose assemblies resolve through
targets of the VS INSTALLATION rather than NuGet; only `MSBuild.exe` from `VsDevCmd.bat` has them.

The errors are `CS0246`/`CS0103` for `Microsoft.VisualStudio.*` and `Community.VisualStudio.Toolkit`
types. They look like missing references, but the packages ARE restored — they cannot be resolved
there. The obvious repair is "add a reference"; the answer is the tool.

| Command | Correct for |
|---------|-------------|
| `msbuild` under VsDevCmd | `InvAit` |
| `dotnet` | `UIBlazor`, `Shared`, `ToolCore`, `McpHost`, `VersionSync`, tests |

## Restore is part of the build

`/restore` is in the SAME `msbuild` call on purpose: the projects use `PackageReference`, so the
NuGet graph over `InvAit`, `Shared` and `ToolCore` is restored by MSBuild. Without it a cold package
cache fails; with a separate step a bumped package version is silently satisfied from the global
packages cache.

## The unit suites

`global.json` pins `"runner": "Microsoft.Testing.Platform"`, so `dotnet test --project …` drives the
built test exe; both xunit projects set `UseMicrosoftTestingPlatformRunner`, use `xunit.v3.mtp-v2`
and build as `OutputType=exe`.

```bash
dotnet test --project UIBlazor.Tests/UIBlazor.Tests.csproj
dotnet test --project ToolCore.Tests/ToolCore.Tests.csproj
```

`--filter-class "*ChatService*"` narrows to a class, wildcard at either end. `UIBlazor.Tests` covers
services, models, processors and components (bUnit + WireMock); `ToolCore.Tests` the
file/edit/encoding, process and MCP-host logic; `VersionSync.Tests` version rewriting.

The gate (`.github/workflows/coverage.yml`, job `test`, 30-minute ceiling) restores the .NET 10
projects, installs `wasm-tools`, then runs the same suites plus `dotnet run --project
VersionSync/VersionSync.csproj -- --check` (writes nothing, fails on a drifted file), `UIBlazor.Tests`
with coverlet and `ToolCore.Tests` twice — unit-only, then integration. It does NOT build the VSIX:
no Linux runner has the VS SDK targets.

## Quiet test output

The suites print nothing but the run summary. Three sources used to flood that output, and each
needed a different fix — muffling the model instead of the seam is how one of them came back:

| Noise | Source | Fix |
|-------|--------|-----|
| `[registry] MCP server '…' started.` | `McpClientRegistry` wrote to `Console.Out` / `Console.Error` — the HOST's channels | the constructor's `log` / `logError` delegates; tests pass no-ops (`QuietMcpClientRegistry`), the default still writes to `Console` (`McpHost` relies on that). Both channels are pinned by `RegistryLog_GoesThroughTheSeam` on an integration run |
| `[UiErrorLogger] Failed to post log entry to host: Unable to cast …` | a `Moq<IJSRuntime>` setup typed `InvokeAsync<object>` also answered the `IJSVoidResult` overload `InvokeVoidAsync` calls | `SilentJsRuntime` (`UIBlazor.Tests/Utils`), a hand-written `IJSRuntime` stub; a `Moq` mock cannot tell the two closed types apart |
| `[ERROR] [HTTP transport] …` with a stack trace | negative tests legitimately log through `UiErrorLogger` / `VsBridge` | `ConsoleUtils.Writer` is set to a no-op in `TestSetup` (the assembly fixture) |

The console has ONE seam for stdout (`ConsoleUtils.Writer`), and production keeps the default:
every stdout UI write goes through `ConsoleUtils.WriteLineAsync`, including the `VsBridge` message
handlers. The ERROR channel is deliberately NOT routed there — `Throttle.LogFailure` writes to
`Console.Error` and that channel is exactly what Blazor WASM watches for the `#blazor-error-ui`
banner. A test that must READ the console takes `ConsoleSeam.Capture(...)` (a semaphore-backed
scoped handle, so the seam users serialise) — never `Console.SetOut`, which would race the
parallel run (`MaxThreads = 16`).

Because the seam is process-wide, an assertion on captured text must carry a per-run token: a
different test logging the same message in parallel would otherwise satisfy it. The assertion is
on the console LINE the logger wrote (the failure branch included), not on the model of logs.
`VsBridgeTests` reads the collected entries in its own fake host, so the sink quiets the console
without hiding anything a test asserts on.

`AfTransportAbortTests` had leftover `[abort-test]` / `[gw-test]` debug prints; its assertions are
the observation.

## Integration tests

`ToolCore.Tests/IntegrationGate.cs` reads `INVAIT_SKIP_INTEGRATION`, treats `1` and `true` as set,
and `SkipIfDisabled()` skips the calling test.

| File | Gated? | Spawns |
|------|--------|--------|
| `McpClientRegistryTests` | yes | `EchoMcpServer` and the HTTP echo server via `McpHost` |
| `McpHostSupervisorTests` | yes | `McpHost` over a named pipe |
| `HttpClientTransportTests` | yes | the ASP.NET Core HTTP echo server |
| `ProcessExecutorTests` | **no** | real shells, deliberately |

Those three files are the only callers of `SkipIfDisabled`. The tests inside them that DON'T call
it are pure argument validation (empty `serverId`, missing command/url, missing `toolName`) and must
stay asset-free: they run in the unit-only step, so building their request must never resolve
`TestAssetLocator`. `TestAssetLocator.ApphostFileNames` resolves the platform apphost suffix (no
`.exe` on Unix) as a pure function with the platform as a parameter, and
`TestAssetLocator.FindNewestOutput` discovers the framework folder instead of naming it — NEITHER
side of `bin/{configuration}/` is hardcoded any more (the assets build `net11.0`, `McpHost` builds
`net10.0`, and a pin on either rots the day that project retargets). Both rules are pinned by
`TestAssetLocatorTests`, which runs in the unit-only step on a temp tree, so the platform half of
the locator is exercised on Windows instead of only by CI — a rule only the ubuntu step can run is
a rule nobody checks before pushing. `ProcessExecutorTests` runs under
`INVAIT_SKIP_INTEGRATION=1` too, on purpose: killing a process tree and draining a full pipe are
what it exists to prove, so skipping it would leave the kill path untested. Tool timeouts in these
files are capped at 30 s on purpose — the production MCP default of 600 s
([tool-timeout/clocks.md](tool-timeout/clocks.md)) would turn a stuck MCP server into a CI hang. The
gate sets the variable on its unit-only step and leaves it UNSET on the integration step, which is
`continue-on-error: true`.

## The VS Code suite

| Command (in `VSCode/`) | What it does |
|------------------------|--------------|
| `npm run test:unit` | mocha over `src/test/**/*.test.ts` via `ts-node`, 10 s timeout |
| `npm run test:coverage` | the same run under `c8` |
| `npm run lint` | `eslint src` |
| `npm test` | `vscode-test`, the integration runner |

`.mocharc.json` repeats the 10 s timeout and the `ts-node/register` require. `npm run
precompile`/`prebundle` invoke `VersionSync --quiet`, the VS Code twin of the MSBuild hook. The
gate's `vscode_test` job runs type-check plus `npm run test:coverage`, not the Electron runner.

## Links

- [version-sync.md](version-sync.md) — the build hook and `--check`.
- [edit-matching/ports-and-tests.md](edit-matching/ports-and-tests.md) — the ports' test coverage.
- [tool-timeout/tests.md](tool-timeout/tests.md) — the tool timeout test seams.
- Index: [README.md](README.md)
