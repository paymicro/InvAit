# The compress hint in the input

`CompressHint` (rendered by `AiChatInput` next to the send button) is the proactive half: the plaque
explains a large history, the hint offers to shrink it before the next run pays for it.

- **Threshold** `MinMessages = 100`, hidden while a run streams or a compression is in flight —
offering to rewrite the history mid-run invites a race.
- **Dismissal remembers the message COUNT, not a boolean.** A dismissed hint returns only after the
history grew by `RemindAfterMoreMessages = 50`, so "not now" holds until it stops being true; a bare
flag would nag forever or never return.
- **It reuses the existing `/compress` path** (`HandleCommandAsync(BuiltInCommand.Compress)`); the
hint owns no compression logic and the plaque's "compress" button calls the same path. The dispatcher
normalises the incoming string (`Trim().TrimStart('/')`), so the bare name from the suggestion menu and
a hand-typed `/compress` reach the same `case`.

## A command typed during a run

`HandleCommandAsync` used to start with `if (IsLoading) return;` — EVERY slash command typed while a
run streamed was swallowed, and `AiChatInput.SendCommandAsync` had already cleared the text and the
suggestion menu, so the only feedback was silence.

| Command | During a run | Why |
|---------|--------------|-----|
| `skill:{name}` | interject | a skill command IS a message (`InvokeSkillAsync` ends in `SendMessageAsync`); the open interject window appends it and the turn loop picks it up at the turn boundary |
| `/compress` | queued | compressing mid-run would cancel the answer the user is watching and rewrite the history from a snapshot the run still appends to — so `_compressQueued` is set and drained in `GetAiResponseAsync` right AFTER the run reached its terminal state |
| `/compress` while compressing | no-op + notification | `_isCompressing` already owns the history; a second pass would rewrite it from a second snapshot. The refusal neither runs nor queues |

- **The drain sits in `GetAiResponseAsync`, in a `finally` around the run call — never in the
run's own `finally`.** That one owns the terminal state of the RUN; the queued command is what the
user asked NEXT, and by the time the drain runs `IsLoading` is false and the history is final, so
the compression sees a finished session. A `finally` rather than a plain post-`await` line because
a run that throws must neither lose the request nor leave `_compressQueued` armed for the next run.
- **Every press is answered** (`CommandCompressQueued` notification, flag set again) — a run has
many turns, and silence on the second press would be the same lost command, only quieter.
- **A compression that starts immediately clears the flag**: the queue is a reminder of a request
not yet served, not a debt to be paid twice.
- **A new session clears the flag too**: the queue belongs to the run it was typed in, and firing
it in a different conversation would compress someone else's history.

## One visual language for "this is not a turn"

The plaque, the retry note and the plan action row are the three transcript controls that are *not*
conversation bubbles, and they share one set of classes (`wwwroot/css/app.css`):

```mermaid
flowchart LR
    D[divider-row] --> L[divider-row-line]
    L --> T[divider-row-title]
    L --> X[divider-row-text]
    D --> A[divider-row-actions]
    P[HiddenMessagesPlaque] --> D
    N[retry note in ChatMessageView] --> D
    R[PlanActionRow] --> D
```

- The plaque folds a hidden stretch of history, the note reports a transport event, the plan row offers
to implement the plan above it. Same geometry, different content — a second visual language for "not a
bubble" would make all three read as content.
- The action slot is the same: "show earlier" (and "compress history") on the plaque, "dismiss" on the
note, "execute plan" on the plan row. A note has no edit/regenerate, so the shared message action bar
is suppressed for it (`!Message.IsTechnical`) — a lone cross under a divider reads as a stray button.
- Geometry and the action slot are shared; each control carries its own accent: `divider-row--warning`
for a retry note, `divider-row--danger` for an error note, `.hidden-messages-plaque` (`--rz-info`),
`.plan-action-row` (`--rz-primary-light`). The note picks accent, icon and title from
`VisualChatMessage.NoteKind` (`TechnicalNoteKind`): a retry note carries the worded title, an error
note is known by its icon alone.

## The plan action row

A message that proposes a plan is ordinary markdown; the only signal is an `<implementPlan />` marker
(`PlanMarker` owns its shape; the prompt asks for it on its own line at the end of the message). The
action starting the implementation is a `PlanActionRow` **under the last message**, not a block inside
the bubble:

- **Only for the last message.** A plan already being implemented or abandoned must not offer the
action again on every scroll back. `LastMessageIsPlan` also requires `!IsLoading` (a run in flight owns
the transcript) and an assistant message (`VisualChatMessage.IsPlan`) — a user message quoting the
marker is not a proposal, and the user bubble does not strip it.
- **The marker is stripped at render (`MessageContent`), never at storage.** It stays in `Content`, so
the wire history carries it and the model sees its own convention next turn; while the text streams, a
marker cut by the chunk boundary is dropped too (`PlanMarker.Strip(..., dropIncompleteTail)`), else it
would flash as text for the tokens it takes to arrive. The scan is context-free: a marker inside a
fenced code block or in prose counts as real — the prompt asks for its own line, and a model that
forgets the line break is more common than a message that documents the marker.
- **A plan always opens expanded.** `MessagePresentation.Prepare` sets `IsExpanded` to
`IsPlan || IsShortMessage(Content)`; a long plan would otherwise start collapsed behind "Show more"
while the action that starts it sits under the bubble.
- **The action flips the mode and sends a fixed prompt.** `ExecutePlanAsync` sets
`Session.Mode = AppMode.Agent` and sends `"Implement the plan."`; the plan text is not re-sent, being
already the last assistant message in the history. The row shows only while `!IsLoading`, so the write
cannot race a run.
- **There is no second copy of the text.** The old `<plan>…</plan>` pair had a regex extract the body
into `PlanContent` and a segment parser cut the stream around it; both are gone, with
`ContentSegment`/`SegmentType`/`MessageParser` — a segment that is always markdown is not a segment.
