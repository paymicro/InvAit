# Skills and rules

What the prompt learns about the project's own instructions: the skill files it may activate, the
rules it must obey, and the `agents.md` block that carries the project's conventions.

Owner of this topic: any change to skill discovery, the skill frontmatter, `RuleService`, or the
`GetRules` / `GetAgents` access in either host belongs here in the SAME change.

## Skill files and discovery

A skill is a `*SKILL.md` file with YAML frontmatter carrying `name` and `description`
(`Shared/Contracts/SkillMetadata.cs`). The frontmatter parser exists TWICE on purpose —
`ToolExecutor.ParseYamlFrontmatter` in `InvAit/Agent/ToolExecutor.cs` and
`parseYamlFrontmatter` in `VSCode/src/toolHandlers/skills.ts` — because the two hosts share no code;
the second carries a comment pointing at the first, for the same reason `timeout.ts` does.

| Order | Where | Rule |
|-------|-------|------|
| 1 | inside the solution | any `*SKILL.md` whose path contains a `skills` segment, so `{solution}/**/skills/**` |
| 2 | `~/.agents/skills/**` | the global set, consulted for the names still missing after the local pass |

`ToolExecutor.GetSkillsPaths` walks the solution first and keeps a case-insensitive seen-set keyed by
the skill's FOLDER name, so a local skill shadows a global one of the same name; the VS Code twin is
`findSkillFiles` in `skills.ts`. Without the seen-set the model would receive two entries with the
same name and the second would be unreachable — `read_skill_content` resolves by name.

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
