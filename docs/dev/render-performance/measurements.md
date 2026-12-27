# Measurements

Session of 490 messages / 170k context, DevTools, before the gates:

| State | FPS |
|-------|-----|
| Idle | 120 |
| Scroll, no stream | 30 |
| Stream running (reasoning) | stalls, clicks freeze |
| Scroll + stream | **3–7** |

| Measurement | Result | Conclusion |
|---|---|---|
| DevTools profile, 2500 ms | rendering 1400, scripting 700, system 300 | fix DOM rebuild, not call frequency |
| `marked.parse` on 2 / 8 / 32 / 128 KB | 0.71 / 0.57 / 1.29 / 4.35 ms | parsing is cheap; it was never the stall |
| `content-visibility: auto` on messages | FPS unchanged (30), scroll broke | the cost was not off-screen layout |

## Rejected: `content-visibility`

`content-visibility: auto; contain-intrinsic-size: auto 200px` on `.rz-chat-message` was tried and is closed. It keeps every component in the tree and every markdown block still runs its interop — the blocking cost is paid in full — while the fixed `contain-intrinsic-size` fights `overflow-anchor`: before the first measurement the element is a 200 px placeholder, after it the real height, and the anchor recomputes on every such change. With heights that vary by markdown, code and diffs the scroll jumped. Off-screen elements also stop existing for `scrollToMessage`, `querySelector` and Ctrl+F.

The window ([message-window.md](../message-window.md)) removes work instead of hiding it.

## Known remaining costs

Unfixed; each needs a measurement before it is worth code:

- **`message.Content = response.ToString()` per delta** — O(n²) allocations in WASM; the fix is an incremental append.
- **Tool-call arguments are processed 3× per chunk** — string concat (`MapDelta`), parse per chunk, re-serialise (`AccumulateToolCall`), then parse again in the loop.
- **Lazy allocations** — `ChatDelta` per update even when the update maps to null, `List<AIContent>` per chunk including ignored Responses events.
