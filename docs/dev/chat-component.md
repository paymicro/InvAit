# The chat component: one class, eight partial files

`AiChat` is the root Blazor component of the chat. It had grown into a single ~1600-line file that
mixed the render state, the agent turn loop, the retry protocol, the busy-chat queue, compression,
the JS scroll bridge and the transcript actions. The class is split by RESPONSIBILITY; the
behaviour, the member names and the namespace are unchanged, so every caller and every test sees the
same type.

| File | Owns | Anchors |
|------|------|---------|
| `AiChat.razor.cs` | The shared mutable state (`IsLoading`, `_acceptInterjects`, `_isCompressing`, `_compressQueued`, `_messageQueued`, `_draining`, `_cts`, `_messageList`, `_dotNetRef`, `_callSettings`), the 14 injected services, `NewSessionAsync` | [message-window/plaque.md](message-window/plaque.md), [agent-turn-loop/invariant.md](agent-turn-loop/invariant.md) |
| `AiChat.razor.SendAndQueue.cs` | `SendMessageAsync` (interject vs. queue), `HandleCommandAsync`, `InvokeSkillAsync`, `CancelResponseAsync`, `DrainQueuedWorkAsync`, `RunQueuedStepAsync` | [message-window/plaque.md](message-window/plaque.md), [skills-and-rules.md](skills-and-rules.md) |
| `AiChat.razor.RunLoop.cs` | `GetAiResponseAsync` / `GetAiResponseInternalAsync` (the run envelope), `RunTurnsAsync`, `RunSingleTurnAsync`, `ExecuteToolBatchAsync`, `HasPayload`, `UserMessageIds`, `HasNewUserMessage` | [agent-turn-loop/invariant.md](agent-turn-loop/invariant.md) |
| `AiChat.razor.Retry.cs` | `HandleErrorAsync`, `HandleEmptyTurnAsync`, `HandleCancellation`, `EnsureToolResults`, `NotifyIfNeeded`, `DescribeError`, `InterruptedToolResultContent`, and the technical-note trace (`OnErrorLogged`, `AppendNote`, `TrailingTurnBubble`) | [llm-transport/retry.md](llm-transport/retry.md), [llm-transport/error-trace.md](llm-transport/error-trace.md) |
| `AiChat.razor.Compression.cs` | `CompressCommandAsync`, `RunCompressAsync`, `CompressAsync`, `CompressFromPlaqueAsync`, and the `CompressionStarted` / `CompressionCompleted` / notification-click handlers | [session-and-context/compression.md](session-and-context/compression.md) |
| `AiChat.razor.Scroll.cs` | `ScrollToBottomAsync`, `ScrollToMessageAsync`, and the one-shot auto-scroll watcher (`_autoScrollWatchArmed`, `_pickerShown`, `SyncAutoScrollWatchAsync`, `ApplyAutoScrollSettingAsync`, `OnCommonSettingsChanged`, `StopAutoScrollWatch`) | [message-window/auto-scroll.md](message-window/auto-scroll.md) |
| `AiChat.razor.Transcript.cs` | `GetMessagesSnapshot` and its `(session, Revision)` cache, the message actions (`OnEditMessage`, `OnCancelEdit`, `OnSaveEditAsync`, `OnDeleteMessageAsync`, `OnRegenerateLastAsync`), `ExecutePlanAsync`, `HandleToolApprovalAsync`, `IsShortMessage` | [message-window/rendering.md](message-window/rendering.md) |
| `AiChat.razor.Lifecycle.cs` | `OnInitializedAsync` / `OnAfterRenderAsync` / `Dispose`, the event subscriptions, `HandleSessionChanged`, the sub-agent and approval handlers (`OnSubAgentStateChanged`, `OnApprovalRequired`, `HandleApprovalRequiredAsync`), `OnProfileChangeAsync`, `OnShowSettingsAsync` | [message-window/auto-scroll.md](message-window/auto-scroll.md) |

## File naming

Every partial is `AiChat.razor.<Responsibility>.cs`, next to the markup it belongs to: the folder
lists the whole component together and the `.razor.` infix makes the ownership obvious from the file
name alone. `AiChat.razor.cs` stays the canonical code-behind (the file the Razor SDK associates with
`AiChat.razor`); the seven suffixed files are ordinary C# compiles of the same partial class, exactly
like `AiChatInput.razor.css` sits beside its markup.

## Who calls whom

The edges below are the CALLS between partials (dotted arrows point at the shared state, which every
partial reads and writes). `AiChat.razor.Lifecycle.cs` is the entry point — it is what subscribes to
the service events; the run loop is entered from `SendAndQueue`:

```mermaid
flowchart TD
    Life -- subscribes --> Comp
    Life -- setting toggle --> Scroll
    Life -- error note --> Retry
    Send -- starts a run --> Loop
    Send -- slash command --> Comp
    Send -- scroll to bottom --> Scroll
    Loop -- compression gate --> Comp
    Loop -- retry and batch --> Retry
    Loop -- drain and cancel --> Send
    Loop -- interject baseline --> Trans
    Comp -- retry and cancel --> Retry
    Comp -- reveal summary --> Scroll
    Comp -- queued run --> Send
    Retry -- transcript write --> Trans
    Trans -- regenerate --> Loop
    Trans -- execute plan --> Send
    Scroll -.-> Core
    Retry -.-> Core
    Trans -.-> Core
    Comp -.-> Core
    Loop -.-> Core
    Send -.-> Core
    Life -.-> Core
    Core[AiChat.razor.cs shared state]
```

## Rules that keep the split honest

- **State read by more than one responsibility stays in `AiChat.razor.cs`.** Every partial mutates it
  through the same fields, so a flag moved next to one consumer would be read by a different one from
  a file the reader does not have in front of them. The state IS the contract of the class.
- **State ONE responsibility owns lives in that partial, even when another partial resets it.** The
  transcript snapshot cache (`_messagesSnapshot*`) sits in `AiChat.razor.Transcript.cs` although
  `HandleSessionChanged` clears it; the scroll mirrors (`_autoScrollWatchArmed`, `_pickerShown`) sit in
  `AiChat.razor.Scroll.cs` although the markup writes `_pickerShown`. Moving them to core would split
  the invariant from the code that keeps it.
- **A partial is a responsibility, not a call depth.** When a member could live in two files, the one
  that OWNS the rule wins: retry policy (`AiChat.razor.Retry.cs`) owns the technical-note helpers even
  though the run loop and compression both call them; the queue (`AiChat.razor.SendAndQueue.cs`) owns the
  drain even though the run loop's `finally` calls it.
- **No new files for reference-equality or render reasons.** `AiChat` stays ONE component: the
  `StateHasChanged` batching, the `InvokeAsync` dispatcher and the per-token notification path are
  properties of the component instance, not of a file layout.
- **A new partial needs a row in the table above.** A member that ends up in the wrong file is a
  documentation bug even though the code compiles.

## Test seams that cross the split

Two tests reach into the component by name:

- `AiChatTestsBase.CancelRunAsync` looks up `CancelResponseAsync` (now in `AiChat.razor.SendAndQueue.cs`);
- `AiChatPersistenceTests` looks up `OnCompressionNotificationClick` (now in `AiChat.razor.Compression.cs`).

Both use `BindingFlags.NonPublic | BindingFlags.Instance` over `typeof(AiChat)`, so a member moving
between PARTIAL files is invisible to them — only a rename or a visibility change breaks them.
