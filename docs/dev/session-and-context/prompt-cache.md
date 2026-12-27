# System prompt cache

`SystemPromptBuilder.PrepareSystemPromptAsync` caches its result by `(Mode, CanDelegate, Revision)`.
The turn loop rebuilds the request every turn, so without the cache a 40-turn run assembles the prompt
— skills scan, rules, `agents.md`, active-file content — 40 times; any byte-level difference between
two consecutive builds also breaks the provider-side prompt cache, billing every turn as a cold prefix.

| Key part | Invalidated by |
|----------|----------------|
| `Mode` | `switch_mode` |
| `CanDelegate` | `delegate_task` toggled — changes the prompt without touching profile or context |
| `Revision` | IDE context push (`OnContextChanged`), profile edit (`PropertyChanged`), skill settings saved (`ISkillSettingsProvider.OnSaved`) |

One immutable `(Key, Text)` record per entry, so a concurrent refresh cannot pair a fresh key with a
stale text — a single reference read/write is atomic, worst case a redundant rebuild.
`ISystemPromptBuilder.InvalidatePromptCache()` is the seam for inputs that change without an event (a
skills or rules file edited on disk).

## Disabled skills

A skill is switched off in the settings tab (`SkillSettingsProvider`, the `SkillSettings` localStorage
key, a list of DISABLED names — a new skill on disk is therefore enabled by default).
`ISkillService.IsSkillEnabled` answers "is this skill off"; four consumers ask it:

| Consumer | What a disabled skill does |
|----------|---------------------------|
| `FormatSkillsForSystemPrompt` | omitted from the `## Available Skills` section — an all-disabled list yields an EMPTY section, not a bare heading |
| `LoadSkillContentMarkDownAsync` | refused with `Skill 'X' is disabled in settings`, BEFORE any host call — covers both `SKILL.md` and a `fileName` inside the skill folder |
| `LoadSkillContentAsync` | the same refusal, as `null` — the method is public, so the guard lives here too rather than only on the tool path |
| `AiChatInput` slash menu | not offered as a suggestion (checked per keystroke, so a toggle applies without reloading the WebView) |

`AiChat.InvokeSkillAsync` asks it only to pick the MESSAGE: `CommandSkillDisabled` instead of
`CommandSkillNotFound`, because the user can see the skill in the settings tab and "not found" would
contradict the screen. `GetSkillsMetadataAsync` deliberately returns EVERY skill, disabled ones
included — the settings tab must list a disabled skill to offer switching it back on; the slash menu
filters where it builds its suggestions.

Two triggers invalidate the prompt cache — the list changes in two ways:

| Trigger | Why the prompt is stale |
|---------|-------------------------|
| `ISkillSettingsProvider.OnSaved` | a checkbox was toggled — the list of names did not change, its enabled state did |
| `ISkillService.OnSkillsChanged` | the refresh button re-read the disk — no save happened, but the composition of the list changed (and the slash menu re-reads its copy on the same event) |

Both are subscriptions in the `SystemPromptBuilder` constructor, next to the profile and context ones;
without the second, a skill that appeared on disk would stay out of the prompt until the next IDE
context push.

## The skill file path

`SkillMetadata.FilePath` is the ABSOLUTE path of the skill's `SKILL.md`, returned by BOTH hosts
(`ToolExecutor.GetSkillsMetadataAsync` in VS, `getSkillsMetadata` in `skills.ts`). One button uses it:
the settings tab opens THAT skill's file (`BasicEnum.OpenExistingFile`).

**`open_existing_file`, not `open_file`.** The path comes from metadata CACHED for two minutes, so the
file may be gone, and the VS Code host's `open_file` CREATES the file (and its folder) when missing —
what the "Open rules" button and freshly created files rely on — so it would resurrect a deleted skill
as an empty `SKILL.md`. `open_existing_file` resolves the path the same way (`resolveOpenFilePath`) and
refuses with `File not found: <path>` instead of writing. The VS host never creates on open (it answers
`File is not exists`), so both actions share `OpenFileInEditorAsync`. An empty or whitespace path is
refused before the call — `path.join(workspaceRoot, '')` is the workspace root itself — as an error
notification: a silent no-op reads as a broken button.

No "open the skills folder" button in the tab, deliberately: skills live in DIFFERENT folders — local
under the solution, global under `~/.agents/skills` — so one button would guess wrong. The chat toolbar
keeps its own `OpenSkills` button (it calls `open_folder` with `.agents/skills/`, which the VS Code host
falls back to the global `~/.agents/skills`) — a different affordance, not a replacement. A host that
reports no `filePath` (an older build) gets no open button on the row.

The UI-side helper `VsBridgeExtensions.OpenAsync` refuses a whitespace-only path for BOTH actions
(`IsNullOrWhiteSpace`, not `IsNullOrEmpty`) — a whitespace path is invalid for `open_file` too, so the
tightening reaches the existing callers (`DiffView`, `ToolCreateNewFile`, `ToolCallHandler`) as well.
The refusal sentence is `File path is empty` in all three places (VS host, VS Code host, UI helper): a
refusal the user can be shown must not contradict itself across hosts.
