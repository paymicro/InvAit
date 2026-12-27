# Session storage

Where a session lives between runs, and why it is no longer `localStorage`.

## Why files

`localStorage` has a quota of roughly 5 MB per origin, and a session is written as **one key**. A
session with pasted screenshots therefore hit the quota on its own, and overflowing it evicted the
user's other sessions. `LocalStorageService.SetWithEvictionAsync` (evict the oldest other session
one at a time, stop at the first successful write) was a treatment of the symptom: it made the
overflow less destructive, it did not make room. One file per session removes the quota entirely.

`localStorage` keeps what it is good at: settings and UI flags (`ProfileSettings`, `ToolSettings`,
`compressHintDismissedAtCount`, …). Sessions are not there any more.

## Where the files are

```
%LOCALAPPDATA%\InvAitChatWebView2\sessions\session_2026-01-02T03~04~05_<guid>.json
```

The directory is **inside the WebView2 profile on purpose**: `localStorage` lived inside that
profile too, so "delete the `InvAitChatWebView2` folder" already meant "lose the sessions". The
move costs nothing and buys one thing that matters: the Visual Studio host and the VS Code host
read the **same** directory, so a session is portable between them.

The VS Code host resolves `%LOCALAPPDATA%` from the environment and falls back to the XDG data
directory elsewhere (`getSessionsRoot` in `VSCode/src/toolHandlers/sessionStore.ts`).

## The id is a file name — and it is validated

`session_{DateTime.Now:s}_{guid}` contains **colons**, which a Windows file name cannot hold. The
id format is not changed (it is already stored in users' `localStorage` keys and parsed by
`ParseSessionCreatedAt`); the file name is a **reversible** mapping instead:

| id character | file name character |
|--------------|---------------------|
| `:` | `~` |

`~` and not `-`: `-` is part of the allowed id alphabet, so an id that already contains dashes
where the colons are would map to the SAME file name and two sessions would share one file. `~` is
forbidden in an id, so a collision is impossible. Pinned by
`FileName_TwoIdsDifferingOnlyByColonAndDash_DoNotCollide`.

The id arrives over IPC and becomes a path, so it is validated **before** it becomes one:
`session_` + `[A-Za-z0-9._:-]`, length ≤ 128 (`SessionFileProtocol.IsValidId`). No separator, no
`..`, no `:`-as-alternate-data-stream can reach the path. `list` applies the same rule in reverse
(`FromFileName`), so a stray file the user created in the folder, or a temp file left by a killed
host, is not a session.

### The date shown in the list is the FIRST MESSAGE, not the moment the chat was opened

`ConversationSession.CreatedAt` is set from the first message's `Timestamp` when the session gets
its first message (`AddMessage` on an empty session, `SetMessages` on an empty session). A session
object is created at app start (or by the "new session" button), and the first message can arrive
an hour later — showing the opening time would be a lie. Later messages do not move it, removing
the first message does not recalculate it (it is the moment the conversation STARTED, not the
timestamp of whatever message happens to be first now), and compression does not move it either —
compression is `CollapseMessages` (in-place, by reference), and the start of the conversation is
not what it rewrites. A loaded session keeps the value from its JSON: **sessions saved before this
rule keep the old (opening-time) value**, there is no recalculation on load. Pinned by
`CreatedAt_*` in `ConversationSessionTests`.

The **id** timestamp (`session_{yyyy-MM-ddTHH:mm:ss}_{guid}`) still records when the session object
was created, because the id is also the file name and renaming a file on the first message would be
a write on the hot path. Three consumers read a date and they do NOT agree for a session that sat
empty for a while before its first message: `LoadLastSessionOrGenerateNewAsync` orders by the id
timestamp, while `GetRecentSessionsAsync` (the picker) and `CleanupOldSessionsAsync` (retention)
order by `CreatedAt`. So the session a startup would pick as newest can be the one retention drops
as oldest.

## The workspace the session worked in

`ConversationSession.Workspace` is the folder the session WORKED in: the directory holding the
`.slnx`/`.sln`/`.csproj`, or simply the open folder when there is no project file. It is a plain
persisted property (no `[JsonIgnore]`) — a session file without it reads back as an empty string,
which is the honest answer for an old file and for a session that started before a solution was
opened.

The value comes from `VsContext.SolutionPath` (the solution folder in VS, `workspaceRoot` in VS
Code) and is stamped by `ChatService.StampWorkspace` under three gates:

1. the field is already filled — it is FROZEN;
2. the session already has messages — the work began without a folder, and rewriting history
   retroactively is not allowed;
3. no context yet (VS with no solution open) — there is nothing to stamp.

**The first known path wins.** A session started in folder A and continued in folder B stays a
session from A; otherwise the list would lie about where the work happened. The stamp happens when
the context ARRIVES, not when the session is created: VS pushes the solution structure after
`ui_ready`, so a session created at startup has no folder yet. `Changed` is deliberately not raised
by the stamp — the context is pushed on every document switch, and an empty session is never
written to a file anyway, so the value travels with the first message and its autosave.

`WorkspacePath` (`UIBlazor/Services/WorkspacePath.cs`) owns the rules and has TWO functions on
purpose, because showing and comparing want different things:

- `Normalize` — the stored and displayed value: trimmed, trailing `\`/`/` removed (a volume root
  keeps its separator: `C:\` is a folder, `C:` is not). Inner separators are left as the host sent
  them, so a VS path reads `C:\Repo` and a VS Code path reads `/home/user/repo`.
- `ComparisonKey` — the value paths are COMPARED by: separators folded to `/`, case lowered. One
  folder arrives spelled differently (`C:\Repo` from VS, `C:/Repo` from VS Code), and comparing
  spellings would both miss a real match and raise `WorkspaceChanged` on every push.

`AreSame` is `ComparisonKey` equality with one extra rule: an empty path matches NOTHING, not even
another empty one — otherwise every old session would light up as "current" while the IDE context
has not arrived yet. The picker highlights a session from the current workspace with a border on
its card; "current" is the IDE folder (`IChatService.CurrentWorkspace`), never the current
session's own field, which would lie after a solution switch.

## Atomic write, UTF-8 without BOM

The content goes to a temp file in the **same** directory and only a completed temp file replaces
the target (`File.Replace` when the target exists, `File.Move` otherwise; `renameSync` in Node).
Opening the target for writing would zero it before a single byte of the new content exists, so a
host killed mid-write would cost the user the whole session. The temp file lives next to the target
because replace/rename only work within one volume.

The file is UTF-8 **without** BOM: it is read by a strict JSON parser, for which a BOM is not
whitespace.

The serialisation options are the defaults (PascalCase) with ONE change: the encoder is
`JavaScriptEncoder.UnsafeRelaxedJsonEscaping` (`ChatService._sessionJsonOptions`). The default
encoder escapes all non-ASCII into `\uXXXX` — the file stays valid and parses back identically, but
a Russian session is unreadable both by eye and in a diff. The relaxed encoder leaves `<`, `>`, `&`
unescaped; that is safe here because the file is read by a JSON parser and never embedded in HTML.
Pinned by `SavedSession_KeepsCyrillicReadable_NotUnicodeEscaped`.

## The transport: four `VsRequest` actions

| Action | Payload | Response |
|--------|---------|----------|
| `session_save` | `{"id":"session_…","json":"…"}` | `OK` |
| `session_load` | the bare id | the session JSON |
| `session_delete` | the bare id | `OK` (a missing file is success) |
| `session_list` | — | a JSON array of ids |

They go through `IVsBridge` (`UIBlazor/Services/SessionStore.cs`), **not** through MCP and not
through a tool the model can call: sessions are UI infrastructure, not an agent capability. The
model must not be able to read or rewrite the chat history, and an MCP server would need
configuration in `mcp.json` for every user.

The logic lives in `ToolCore/SessionFileStore.cs` (covered by `ToolCore.Tests`), because `InvAit`
is net48 + VS SDK with no usable test harness — the host only parses the payload and packs the
result into `VsResponse`. The VS Code host has its own copy in
`VSCode/src/toolHandlers/sessionStore.ts`; the two hosts share no code, so the rules above are
pinned on both sides.

### Timeout

`VsBridge.ComputeWait` gives the four `session_*` actions a fixed `ToolTimeout.SessionFileMs`
(30 s) instead of `CommonOptions.ToolTimeoutMs`. They are not tools: the setting knows nothing about
them, and inheriting it (up to 10 minutes, 30 in DEBUG) would hide a stuck disk. An instant timeout
would be wrong too — a session with screenshots is megabytes of JSON.

## One-time migration from `localStorage`

`ChatService.MigrateLegacySessionsAsync` runs before the first session listing and before
`LoadSessionAsync`, and is idempotent **without a flag**: the signal that a migration is needed is
the presence of `session_*` keys in `localStorage`, and after a successful pass there are none.

- The key is deleted **only after** the file write succeeded. A failed write leaves the old copy in
  place and the next run retries — no outcome loses data.
- The migration moves **bytes** (`ILocalStorageService.TryGetRawItemAsync`), not the model:
  deserialising and re-serialising would drop a field the current build does not know.
- `TryGetRawItemAsync` returns **three** states, not "a string or null": `Ok`, `Absent`, `Error`.
  A read failure is NOT "the key is empty" — deleting on it would lose a session to one interop
  glitch, so the key stays and the pass is retried.
- A key whose file **already exists** is not written again: the file may be newer than the key
  (pass 1 wrote the file but failed to delete the key, the user then worked in that session).
  Only the stale key is removed.
- A key with no value is dropped without creating a file.
- The "done" flag is set only after a pass in which **every** key was migrated. A storage failure
  on the key listing, a failed write or a failed read all leave the flag unset, so the next call
  tries again.
- The pass is single-flight (a session list and a session load can start together) and a caller
  that waited on a pass which did NOT complete retries instead of returning as if it had.

## Reading a session: "not found" vs "could not be read"

`ISessionStore.LoadAsync` returns a `SessionLoadStatus` (`Ok` / `NotFound` / `Error`), not a nullable
string, and `GetRecentSessionsAsync` deletes a session **only** when the file is genuinely absent
or unparseable. A file held by the other host (VS and VS Code write the same folder) or an IO
failure is kept: collapsing both into `null` would have deleted a live session from the list.

## Retention

Retention stays in `ChatService` (`_maxSessions = 15`, `CleanupOldSessionsAsync`); the store knows
nothing about it. Deleting a session removes its file. The picker asks for the same 15
(`GetRecentSessionsAsync(15)`), so the list and the retention rule cannot disagree about the number.

### What counts as a session worth keeping

`GetRecentSessionsAsync` deletes a session **only** when it has no messages at all. The condition
used to be "no USER message" — and that destroyed real history: compression collapses the start of
the conversation into an assistant summary, and the user can delete their own first message, so a
session with work in it has no `user` message left. The preview then falls back to the first message
of any role. Pinned by `GetRecentSessionsAsync_SessionWithoutUserMessage_IsKept` and
`GetRecentSessionsAsync_EmptySession_IsDeletedFromStorage`.
