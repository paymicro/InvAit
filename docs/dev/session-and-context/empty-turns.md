# Empty assistant turns

Both loops create the turn **eagerly**, before the first token:

| Loop | When the bubble is added | Why |
|------|--------------------------|-----|
| Main agent (`AIChat.RunSingleTurnAsync`) | **eagerly**, before the first token | the bubble IS the feedback that the run started, and the only place the Cancel button and the retry countdown can live |
| Sub-agent branch (`AfSubAgentOrchestrator.RunBranchTurnAsync`) | **eagerly**, before the first token | the same feedback, plus the wait-for-first-token badge — a provider can take twenty seconds before its first byte, and a lazily added bubble left the branch looking hung |

The invariant is unchanged: an empty assistant turn never reaches the wire AND never stays on screen.
Both loops REMOVE the bubble when the turn ends without payload — before a retry, when the retry
budget is spent, and on cancellation before the first token. `CollectVisibleForWire` drops any empty
assistant message regardless of who created it. An empty turn is otherwise an ATTEMPT, not an outcome
— it spends the retry budget ([retry.md](../llm-transport/retry.md#an-empty-turn-is-retried-too)).

Older builds created a placeholder at every turn start and kept it; `PurgeLegacyEmptyTurns()` drops
those on load, so sessions written by them neither render frozen bubbles nor send them to the model.
The predicate is content-based (`ConversationSession.IsEmptyAssistant`): assistant, no text, no
reasoning, no tool calls — the same rule `HasPayload` uses. No separate flag exists: the retired
`VisualChatMessage.IsEmptyTurn` was deleted, no release ever shipped with it.
