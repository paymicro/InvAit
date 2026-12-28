# LLM transport: timeouts, retries, error classification

How one LLM request is bounded, when it is retried, what the provider reports about consumption, and what the user sees when a turn fails.

| Part | Answers |
|------|---------|
| [timeout.md](llm-transport/timeout.md) | Who owns the timeout, idle window vs total budget |
| [usage.md](llm-transport/usage.md) | Which consumption numbers reach the strip, and their lifetime |
| [images.md](llm-transport/images.md) | A screenshot's path through the request, the estimate and the caps |
| [retry.md](llm-transport/retry.md) | What is retried, the empty-turn and truncated-turn rules, the 429 schedule, remaining work |
| [error-trace.md](llm-transport/error-trace.md) | The retry note, and every ERROR duplicated into the transcript |

## Related

- Who drives the retry: [traps.md](agent-turn-loop/traps.md#traps)
- `LlmApiException` in context: [chat-service.md](chat-service.md)
- The compression gate and the flat image estimate: [session-and-context.md](session-and-context.md)
