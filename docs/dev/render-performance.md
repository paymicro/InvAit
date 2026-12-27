# Render performance

What one streamed token costs, which gates keep that cost flat, and the measurements behind them. Companion of [message-window.md](message-window.md): the window bounds the cost of a **load**, this bounds the cost of a **token**. Both exist because the WebView2 renderer runs everything on one WASM thread — a component rendering on every delta stops the browser answering, and WebView2 reports `RenderProcessUnresponsive`.

| Part | Answers |
|------|---------|
| [cost-model.md](render-performance/cost-model.md) | The per-token path, one-bubble repaint, what `ShouldRender` must compare, view-state render tests |
| [clocks.md](render-performance/clocks.md) | The three time badges and the two shared clock primitives |
| [gates.md](render-performance/gates.md) | Collapsed `Details` absent, the streaming markdown gate, per-theme mermaid, coalesced sub-agent streams |
| [usage-strip.md](render-performance/usage-strip.md) | The usage strip gated by a snapshot, its indicator `@key` rules |
| [measurements.md](render-performance/measurements.md) | FPS and profile numbers, why `content-visibility` was rejected, open costs |

## Related

- Load-time cost, the fold, the transcript snapshot cache: [message-window.md](message-window.md)
- Where a token comes from, who closes the message: [agent-turn-loop.md](agent-turn-loop.md)
