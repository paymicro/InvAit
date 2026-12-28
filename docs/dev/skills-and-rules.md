# Skills and rules

What the prompt learns about the project's own instructions: the skill files it may activate, the
rules it must obey, and the `agents.md` block that carries the project's conventions.

Owner of this topic: any change to skill discovery, the skill frontmatter, `RuleService`, the skills
settings tab's loading state, or the `GetRules` / `GetAgents` access in either host belongs here in
the SAME change.

## Skill files and discovery

A skill is a `*SKILL.md` file with YAML frontmatter carrying `name` and `description`
(`Shared/Contracts/SkillMetadata.cs`). The frontmatter parser exists TWICE on purpose —
`ToolExecutor.ParseYamlFrontmatter` in `InvAit/Agent/ToolExecutor.cs` and
`parseYamlFrontmatter` in `VSCode/src/toolHandlers/skills.ts` — because the two hosts share no code;
the second carries a comment pointing at the first, for the same reason `timeout.ts` does.

| Order | Where | Rule |
|-------|-------|------|
| 1 | inside the solution | any `*SKILL.md` whose folder path contains a `skills` segment, at most 3 folders below the search root, so `{solution}/.agents/skills/{name}` and `{solution}/skills/{name}` |
| 2 | `~/.agents/**` | the global set, searched from `~/.agents` (same depth limit) for the names still missing after the local pass |

The discovery lives in `ToolCore.SkillDiscovery.FindSkillFiles` (VS) and in its twin `findSkillFiles`
in `VSCode/src/toolHandlers/skills.ts` — the two hosts share no code, so a change to the depth
limit, the `skills` segment rule or the skipped-folder list (`SKIP_DIRS` in
`VSCode/src/toolHandlers/types.ts`, mirrored by `SkillDiscovery._skippedFolders`) must be made in
BOTH places. `MaxFolderDepth = 3` is a RULE, not an optimisation: the unbounded
`SearchOption.AllDirectories` walk dragged vendored and test skills into the prompt
(`{solution}/.vscode-test/vscode-win32-x64-archive-*/…/extensions/copilot/assets/prompts/skills/`),
so the model spent context on skills nobody wrote. The price is deliberate and has two shapes.
The local root is the SOLUTION'S OWN DIRECTORY, not the repository root: with `{repo}/src/App.sln`
the root is `{repo}/src`, so `{repo}/.agents/skills/{name}` is not below the root at all and is
never looked at. And inside a root the ceiling binds too: `{solution}/src/.agents/skills/{name}`
is 4 folders and is not discovered. Skills of a project must live next to its solution file.

Both halves share ONE seen-set keyed by the skill's FOLDER name, so a local skill shadows a global
one of the same name: without it the model would receive two entries with the same name and the
second would be unreachable — `read_skill_content` resolves by name. In VS the set is a field of
`SkillDiscovery` (one instance per discovery pass, so a host cannot break the rule); in VS Code the
key is the folded folder name. The seen-set keys the FOLDER name only: two folders whose
frontmatter declares the same `name` are both listed and `_skillPathByName` keeps the last, which
is why `GetSkillsMetadataAsync` assigns by indexer instead of `Dictionary.Add`.

The walk visits directories in sorted order, so which of two same-named skills wins does not
depend on the filesystem. The order and the name comparison are an ordinal case-insensitive
compare, `StringComparer.OrdinalIgnoreCase` in VS: lower-casing would put the ASCII punctuation
between `Z` and `a` on the wrong side of the letters, and `localeCompare` orders differently
again. The VS Code twin folds ASCII letters only (see `foldOrdinal`) — that is the one fold Node
and the CLR share. Non-ASCII names are NOT promised to fold alike and cannot be: JS `toUpperCase()`
folds `ı` to `I` and expands `ß` to `SS` where the CLR does neither, and the CLR itself differs
between net11 (the tests) and net48 (the VS host) on Greek final sigma. A directory entry is
classified by its TARGET in both hosts: a symlink (on Windows a junction) to a folder IS that
folder, because Dirent.isDirectory is lstat-based and would otherwise skip a linked `skills` folder
that VS finds.

## Metadata in the prompt, content on demand

Only the METADATA (name + description) is injected: `SystemPromptBuilder.BuildSkillsSectionAsync`
→ `SkillService.FormatSkillsForSystemPrompt`, which writes the `## Available Skills` section. The
content arrives only when the model calls `read_skill_content` (`BasicEnum.ReadSkillContent`), bound
straight to `SkillService.LoadSkillContentMarkDownAsync` in `BuiltInAgent.cs` — it is not a UI-only
tool, so it does not go through `InternalExecutor`. Loading content eagerly would spend the whole
context window on skills a turn never uses.

Two gates, and they are not the same gate: `profile.SendSkills` drops the section at all, while
`SkillService.IsSkillEnabled` drops ONE skill. `GetSkillsMetadataAsync` deliberately returns every
skill on disk (the settings tab and the slash menu need the disabled ones too), and the filtering
sits inside the formatter — `IsSkillEnabled` is the single place that answers "is this skill off", so
a disabled skill cannot stay reachable through the prompt while being denied in the loader.

One UI consequence of the same answer: `SkillsSettingsTab` shows the loading spinner on BOTH the
first open and a manual refresh (`_pendingLoads` counter, `IsLoading`). Until
`GetSkillsMetadataAsync` comes back the list is empty, and the empty state on screen would claim
there are no skills when the truth is that the host has not answered yet. A counter and not a flag:
a refresh pressed while the first load is still in flight must not have its spinner turned off by
the earlier load's completion.

## Rules

Both `~/.agents/rules.md` (global) and `{solution}/.agents/rules.md` (local) are read and
CONCATENATED, never merged — the local one is headed `## Local rules (higher priority) of this
project`, and that marker appears only when a global file also exists.

`ToolExecutor.GetRulesAsync` (VS) and `getRules` in `skills.ts` build the same text; the UI caches it
for two minutes in `RuleService.GetRulesAsync` and injects it only when `profile.SendRules` is set.
The cache is why an edited rules file reaches the model on a later turn rather than immediately —
the prompt cache key, and what else invalidates it, belongs to
[session-and-context/prompt-cache.md](session-and-context/prompt-cache.md).

`agents.md` is a third block of the same kind: `RuleService.GetAgentsMdAsync` asks the host for it
(`BasicEnum.GetAgents` → a read of `agents.md` in the solution root), it is injected under the
`# Agents instructions` header, and it is gated by its own flag (`profile.SendAgentsMd`). The VS Code
port tries `AGENTS.md`, `agents.md` and `Agents.md` in that order, because file systems that are not
Windows are case-sensitive and the file is conventionally upper-case.

## Links

- [session-and-context/prompt-cache.md](session-and-context/prompt-cache.md) — the prompt cache key
  and what invalidates it.
- [mcp.md](mcp.md) — the other thing discovered from `~/.agents`.
- [app-modes.md](app-modes.md) — what exists in the tool set, which a skill does not change.
- Index: [README.md](README.md)
