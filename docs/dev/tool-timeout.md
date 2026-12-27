# Tool timeout

Who limits how long a tool may run, which number reaches which layer, and why the client must wait
longer than the host kills. Any change to `CommonOptions.ToolTimeoutMs`, the `timeoutMs` payload field,
`ToolTimeout` or a `ProcessExecutor` limit belongs in these files in the SAME change.

| Part | Answers |
|------|---------|
| [clocks.md](tool-timeout/clocks.md) | the three clocks, the old `120_000`, ownership, fallbacks |
| [channel.md](tool-timeout/channel.md) | the channel rule, numeric edges, client grace, injection |
| [user-facing.md](tool-timeout/user-facing.md) | what the model sees, the display-only badge, the limitation |
| [killing.md](tool-timeout/killing.md) | the tree kill, drained pipes, closed stdin, the Node gap |
| [tests.md](tool-timeout/tests.md) | the test seams |

## Related

- [cost-model.md](render-performance/cost-model.md#message-level-notification-not-a-parent-re-render)
- [clocks.md](render-performance/clocks.md#the-two-shared-clocks-and-the-three-badges-built-on-them)
