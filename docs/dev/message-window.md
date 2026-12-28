# Message window

How the main transcript keeps a 500-message session renderable: what is materialised in the DOM,
what is folded behind the archive plaque, and why every decision in `MessageWindowPolicy` exists.
The window is a **display-only** fold — `BuildWire` is untouched, so the model receives the whole
history while the user sees `[head][plaque][tail]`; teaching compression or the wire builder about
the window would turn a rendering optimisation into a data-loss bug.

| Part | Answers |
|------|---------|
| [why.md](message-window/why.md) | The symptom, the three cost centres, the layout. |
| [constants.md](message-window/constants.md) | The constants, the protected set, the pin around a run. |
| [auto-scroll.md](message-window/auto-scroll.md) | The one hop at first overflow, its scope, setting and watcher. |
| [rendering.md](message-window/rendering.md) | Sub-agent branches, lazy `Prepare`, the snapshot cache. |
| [extending.md](message-window/extending.md) | Accepted limitations; how to change or extend. |
| [plaque.md](message-window/plaque.md) | The compress hint, a `/compress`, skill or plain message typed while the chat is busy, the divider-row language, the plan action row. |

## Related

- What the model receives (and why the window must not touch it): [session-and-context.md](session-and-context.md)
- Who owns the turn loop, and what a streaming bubble *is*: [agent-turn-loop.md](agent-turn-loop.md)
