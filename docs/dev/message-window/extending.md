# Accepted limitations

- **Find in the view (Ctrl+F, where the host offers it) does not see folded text.** The messages are
  not in the DOM — that is the mechanism, not a side effect. Any fix must be transcript search over the
  session model, never CSS.
- **Cross-group selection is impossible.** Dragging from a head message to a tail message skips the
  folded middle; the plaque is a divider, so the selection is at best partial. Reveal the pages.
- **`content-visibility: auto` / `contain` on messages stays rejected.** It keeps every component in the
  tree and every markdown block still runs its interop — the blocking cost is paid in full — while
  making `scrollHeight`, anchoring and find behaviour browser-version dependent. The window is the only
  variant that removes work rather than hiding it.
- **The plaque's message count includes technical notes; its token figure does not.** The span size is
  what the reader lost track of; the number that matters for context is what the model pays, and the
  model never sees a technical note.
- **A protected message can keep a large stretch visible.** Correct by design: the fold shrinks rather
  than hiding a gate.

## How to change / extend

### Add a collapse level

Two plaques ("older" / "oldest") are a policy change, not a component change:

1. Extend `MessageWindowPlan` with the second boundary (a `record`, so additive) and emit one `Group`
   row per hidden span.
2. Keep `WindowRow.Index` a **real** index for `Message` rows: `IsLast` and every callback identity
   depend on it, and a window-relative index breaks silently.
3. Keep each group row keyed stably in `MessageListView` (`@key`): a re-created plaque loses its
   `overflow-anchor: none` isolation and flickers on every render.
4. Keep the protected scan and the `MinHiddenCount` gate per span — two plaques must not hide one gate
   between them.

### Add a protected state

1. Add the condition to `MessageWindowPolicy.IsProtected`.
2. Add a unit test that the group is cut **before** the message (not around it), and a second one where
   the cut leaves fewer than `MinHiddenCount` rows, so the whole history renders.
3. Add a negative control: the same message in its terminal state must **not** be protected, or the
   fold stops working for every completed run with a sub-agent in it.

Ask the invariant question first: *does the user have to act inside this bubble for the run to
continue?* "It looks important" is not a reason — a protected message shrinks the fold for every
session that ever held one.

### Retune a constant

Treat them as UX constants, not tuning knobs, and state the arithmetic consequence before changing one:
a larger `TailWindowCount` raises the fold threshold with the render cost, a smaller `MinHiddenCount`
puts plaques on chats where they cost more attention than they save, and a `GroupPageSize` that no
longer matches the tail turns every "show earlier" into an unpredictable jump.
