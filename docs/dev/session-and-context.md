# Session and context

The session model, the one function that turns it into a request, and the caches that keep a long run
affordable.

| Part | Answers |
|------|---------|
| [wire.md](session-and-context/wire.md) | the session as the only history, `Revision`, `BuildWire` validation, replayed arguments |
| [compression.md](session-and-context/compression.md) | `CompressSessionAsync`, what `PlanCompression` protects, the in-place collapse, the token re-arm |
| [tokens.md](session-and-context/tokens.md) | the three token numbers, the header strip, the sub-agent budget |
| [prompt-cache.md](session-and-context/prompt-cache.md) | the `SystemPromptBuilder` cache key, disabled skills, `SkillMetadata.FilePath` |
| [empty-turns.md](session-and-context/empty-turns.md) | eagerly created turns, the empty-turn invariant |

## Related

- [agent-turn-loop.md](agent-turn-loop.md) — the loop that calls `BuildWire`, and the branch limits.
- [llm-transport.md](llm-transport.md) — what the provider reports about consumption.
