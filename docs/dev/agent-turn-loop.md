# Agent turn loop

How one agent run is driven: who calls the LLM, what happens between calls, and why the loop is
not inside the gateway. The loop lives in the CALLER — `AiChat.RunTurnsAsync` for the main agent,
`AfSubAgentOrchestrator.RunBranchAsync` for a sub-agent branch — and every turn rebuilds its request
from the session.

| Part | Answers |
|------|---------|
| [invariant.md](agent-turn-loop/invariant.md) | The one invariant, who the caller is, and the two forbidden shapes that were shipped once |
| [traps.md](agent-turn-loop/traps.md) | The traps: retry and pause, eager bubbles, empty and truncated turns, stalls, cancellation, think blocks |
| [parent-reads-back.md](agent-turn-loop/parent-reads-back.md) | What one `delegate_task` call returns to the parent, and how a batch is composed |
| [limits.md](agent-turn-loop/limits.md) | The three branch limits, their snapshots, the stop reports and the usage strip |
| [side-effects.md](agent-turn-loop/side-effects.md) | Opening the edited file in the editor after a write |

## Related

- Transport, timeouts and retries: [llm-transport.md](llm-transport.md)
- What `BuildWire` validates, and what the token numbers mean: [session-and-context.md](session-and-context.md)
- What a rendered token costs, and why a counter must be in `HasChanges`: [render-performance.md](render-performance.md)
