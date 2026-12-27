# UI trace of a failed turn

A retried turn used to vanish without a trace: `HandleErrorAsync` removed the partial message and the loop started over with a new one, so the only evidence lived in the log.

Now each retry leaves a **technical message** in the history — a compact, non-LLM line:

```
Retry 2/10 in 2:00 — HttpCode: 429 | rate limit
```

- **Also for a retried EMPTY turn** (`1/3 in 0:02 — empty response`), not only for a thrown failure: an empty answer is retried on the same budget ([An empty turn is retried too](retry.md#an-empty-turn-is-retried-too)). A cancelled countdown leaves no note — the note is written AFTER the wait.
- **Never reaches the model.** `VisualChatMessage.IsTechnical` is filtered out by `BuildWire`, by `PlanCompression` and by the token estimate: the model must not pay for our transport noise, and a "timeout" line in the context would invite it to comment on one.
- **Persisted with the session.** After a reload the user can still see that a session had six timeouts — the context needed to explain a slow run.
- **Not editable, not regenerable, not countable as a turn.** A log line that happens to live in the transcript.
- **Styled as the archive plaque, not as a bubble.** Both the retry note and the hidden-middle plaque are dividers, so both render on the same `.divider-row*` classes (`wwwroot/css/app.css`): a title (`RetryNoteTitle`), the text, and a right-hand action slot. The dismiss button lives in that slot — the one the plaque's "show earlier" button uses — rather than in the shared message action bar, which is suppressed for technical notes.
- **The note's KIND picks its accent** (`VisualChatMessage.NoteKind`, `TechnicalNoteKind`): a retry note is warning-coloured with the worded title, an error note is danger-coloured with an icon only. `Retry` is 0 so a session file written before the enum reads as a retry note, and the field is written only for the other kinds.

## Every ERROR is duplicated into the transcript

A notification is gone after a few seconds; the note stays. Every entry logged through `UiErrorLogger` at `ERROR` level is also appended to the transcript as a technical note (`UiErrorLogger.EntryLogged` → `AiChat.OnErrorLogged`).

- **One funnel, one subscriber.** `UiErrorLogger.Log` is the only place an entry is built, so `LogError` and `NotifyError` (which calls it) are covered by the same subscription — no per-call-site duplication to keep in sync.
- **The event is synchronous**, raised before the fire-and-forget publish: the note must exist by the time the caller returns. A subscriber that throws is swallowed like any other logger failure.
- **WARN is not duplicated.** A warning is a hint, not a failure; the transcript would fill with them. (The header icon list is a separate feature.)
- **An empty session is skipped**: the transcript shows the recent-sessions picker there, and a lone divider row would replace it.
- **During a run the note goes BEFORE the trailing assistant bubble** (`ConversationSession.InsertBefore`), so a terminal failure reads as "note, then the bubble carrying the error text" and the trace accumulates in one place. Outside a run the transcript is complete and the note is appended at its end — in front of a finished turn it would read as a comment on the wrong turn.
- **Lines accumulate, identical lines collapse.** A line already present in the note is dropped (a retry storm repeats the same failure ten times); a DIFFERENT line is appended, never substituted — two failures with different reasons are two facts. The retry line of the same failure joins the error note it lands next to, which is why one row can read `error / retry 1/2 / error`.
- **Text is one line**: `source: message`, line breaks folded, truncated to `UiErrorLogger.NoteTextMaxLength` (200) — a provider error body can be a whole HTML page, and the full text stays in the log.
- **The dismiss button removes it** through the ordinary delete path.

The terminal failure is different: the last attempt keeps its assistant message with the error text, because at that point the error *is* the answer to the user's request.
