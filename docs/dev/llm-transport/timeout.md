# Timeout ownership

**`AfCompletionsAdapter` is the only owner.** The transport clients built by `AfChatClientFactory.Create` get no timeout (the `httpTimeoutSec` argument stays `null`).

Bounding the request twice was a real bug: the outer CTS was an idle window while the transport CTS covered the whole body-read, so a long answer with steady chunks was cut mid-generation ("Request timed out").

| Profile | Scope of the window |
|---------|--------------------|
| `Stream = true` | **Idle window.** Re-armed after every delivered chunk — bounds connect + first byte, then the gap between chunks, never the total generation time. |
| `Stream = false` | **Total budget.** One body-read is one request, so the window is the whole exchange. |

`CommonOptions.HttpTimeoutSec`, default **100 s**; `<= 0` disables it — the same "zero means unlimited" convention `TokensToCompress` uses. A zero-second CTS would fire before the request left the machine and turn every call into a timeout error.

A burned window surfaces as `LlmApiException` (transient), so it spends the retry budget instead of ending the run.
