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
| `/compress` | queued | compressing mid-run would cancel the answer the user is watching and rewrite the history from a snapshot the run still appends to — so `_compressQueued` is set and drained right AFTER the run reached its terminal state |
| `/compress` while compressing | no-op + notification | `_isCompressing` already owns the history; a second pass would rewrite it from a second snapshot. The refusal neither runs nor queues |

- **The drain runs in a `finally` around the run call and around the manual compression, never in the
run's own `finally`.** That one owns the terminal state of the RUN; the queued item is what the user
asked NEXT, and by the time the drain runs `IsLoading` is false and the history is final, so the
compression (or the answering run) sees a finished session. A `finally` rather than a plain
post-`await` line because a failed run must neither lose the request nor leave a flag armed for the
next run; and each step is caught on its own (`RunQueuedStepAsync`) because a throw from a `finally`
would skip the rest of the queue AND replace the exception being unwound.
- **Every press is answered** (`CommandCompressQueued` notification, flag set again) — a run has
many turns, and silence on the second press would be the same lost command, only quieter.
- **A compression that starts immediately clears the flag**: the queue is a reminder of a request
not yet served, not a debt to be paid twice.
- **A new session clears the flag too** (`HandleSessionChanged`, which covers both `NewSessionAsync`
and loading a session from the list): the queue belongs to the conversation it was typed in, and
firing it in a different conversation would compress (or answer) someone else's history.

## A message typed while the chat is busy

Sending is never refused: `AiChatInput.CanSend` asks only whether there is text or an attachment (no
`IsLoading` in it at all — the input and the send button stay live while a run or a compression
streams), and `SendMessageAsync` appends the message to the session FIRST, then decides who answers it.

| Who is busy | What happens | Why |
|---|---|---|
| the agent loop (`_acceptInterjects`) | interject | the loop rebuilds its wire from the session at the next turn boundary — nothing else to do |
| a manual `/compress` | `_messageQueued`, answered by a run started after the compression | there is no loop to pick it up; the in-place collapse removes only the PLANNED slice by reference, so a message appended after the snapshot survives and is the last user turn of the next run |
| the tail of a run (`IsLoading` true, loop already finished) | `_messageQueued` | same: the final wire is being persisted and the loop will not read the session again |
| the loop ended abnormally (cancelled turn, exhausted retries, failed tool batch) leaving a user message last | `_messageQueued`, unless the run was cancelled | the loop leaves through `return`s that never consults `HasNewUserMessage`, so an accepted interject sat at the end of the history with nobody to answer it |

- **"Left unanswered" is judged on the wire tail AND by identity**: the last non-technical message is
  a user message that was NOT in the session when this run started (`userIdsAtRunStart`). Both halves
  matter — technical notes are not context, so an error note after the bubble must not hide it; and a
  message the run started with was SERVED, so counting it again loops the queue on every run that ends
  in a technical note (exhausted retries leave "empty response" there, with the user bubble still the
  wire tail). The run's session must also still be the current one (`ReferenceEquals(runSession,
  ChatService.Session)`): `HandleSessionChanged` drops the queue on a conversation switch, and re-arming
  it from the old run's `finally` would answer the new conversation's history with the old bubble.
- **The old `if (IsLoading && !_acceptInterjects) return;` guard is gone, along with the same
`|| IsCompressing` clause in `SubAgentMessage.TryAddInterject`.** Both were written when compression
replaced the whole list (`SetMessages`), which really did drop anything appended during the summary;
the in-place collapse made the premise false, and the guard became a silent discard of what the user
typed.
- **The queue is drained by ONE loop (`DrainQueuedWorkAsync`), not by recursion.** Answering a queued
message starts a run whose own end may find the next queued item; a `_draining` guard makes that inner
drain a no-op so the OUTER loop keeps ownership and serves the rest in order. The guard is also part of
the busy test (`IsLoading || _draining` in `SendMessageAsync` / `CompressCommandAsync`): between the end
of one drain step and the next iteration `IsLoading` is already false, and a send landing in that
window would otherwise start a run of its own, in parallel with the drain.
- **The drain runs `RunCompressAsync`, never `CompressCommandAsync`.** The command entry point is
the one that tests the busy state, and `_draining` IS that state — a drain calling the command would
re-queue the /compress it just took and spin forever. Same split as `GetAiResponseAsync` versus
`SendMessageAsync`.
- **A queued flag armed while the run was starting is dropped** (`_messageQueued = false` right
after the baseline is taken in `GetAiResponseInternalAsync`) — the run is about to build its first
turn from the session, so that message IS answered by this run, and the leftover flag would start a
second one over the same history.
- **A queued message carries no payload:** the message itself is in the session (the autosave pump
has already been scheduled for it), the flag only says that the run answering it still has to start.
Clearing it before the await is therefore safe — a crash between the two loses nothing but the
automatic follow-up.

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
