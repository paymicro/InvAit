# Auto-scroll on first overflow

The transcript pins itself to the bottom **once**, when it becomes scrollable, then leaves the
viewport alone.

```mermaid
flowchart TD
    W[watchChatOverflow armed] --> M[transcript mutated or resized]
    M --> R[requestAnimationFrame coalesce]
    R --> Q{scrollHeight exceeds clientHeight}
    Q -->|same as before| X[nothing]
    Q -->|became scrollable| S[scrollTop equals scrollHeight]
    Q -->|became shorter| X
    S --> A[native anchor keeps the view pinned]
```

## Why one hop and not continuous following

`.rz-chat-message` sets `overflow-anchor: none`, so the browser never compensates for a growing
history: the `.anchor` row pins the view only once it is **already inside the viewport**. A run
starting on a short transcript pushes its own tail below the fold and the user loses the live output —
the first long answer is when following matters most. Continuous following is the failure avoided here:
a reader mid-history would be yanked to the bottom on every token. One hop at the transition puts the
anchor row into the viewport and the native mechanism follows for free; the explicit scroll after
sending (`scrollToAnchor`) is a separate, unconditional path.

## Why the observation is scoped and coalesced

The callback fires per streamed token, so two costs had to go:

- **Scope.** The observer watches the transcript element, not `document.body` — a body-wide
  `characterData` observer would walk the whole page per delta.
- **Coalescing.** Checks go through `requestAnimationFrame`: reading `scrollHeight` forces a layout,
  and without it a 50 tokens/s stream forces 50 layouts/s for a value that changes the verdict once.

State is compared with a 1 px tolerance: sub-pixel rounding otherwise makes "scrollable" flicker at
the boundary and turns one hop into a stream of them.

## The setting

`CommonOptions.AutoScrollOnOverflow` (Settings → Misc, **on** by default) is read at call time, so
toggling it re-arms the same watcher instead of restarting the chat. Off, the watcher still TRACKS the
state and only skips the scroll — else enabling it later would look like a fresh transition and jump
unasked. `AiChat` owns the lifetime: armed in `OnAfterRenderAsync` (the transcript element must exist),
re-armed on `PropertyChanged` of that one property, detached in `Dispose` via `stopChatOverflowWatch` —
the observers leak JS-side on every WebView reload if left attached.

## The watcher is attached only while the TRANSCRIPT is on screen

`.rz-chat-messages` holds ONE of two things: the transcript, or `RecentSessionsPicker` on an empty
session. The watcher finds its target by that container, so an armed watcher on an empty session
attaches to the **sessions list**: it hops the picker to its bottom on the first overflow (the card list
overflows like a transcript, hiding the title and the newest-first order the user is reading) and
records `hasScroll = true` for the picker — spending the one hop the real transcript is owed, so a long
session loaded later never gets it.

```mermaid
flowchart TD
    E[session empty] --> P[picker fills the container]
    P --> D[watcher detached]
    D --> T[first message or loaded session]
    T --> A[armed fresh hasScroll null]
    A --> O[one hop at the first overflow]
```

So `AiChat.SyncAutoScrollWatchAsync` (from every `OnAfterRenderAsync`) attaches the watcher exactly
while the transcript is on screen, and **detaches** it — `stopChatOverflowWatch`, not
`watchChatOverflow(false)` — when the session becomes empty. A full detach drops the recorded
measurement: re-arming with a stale `hasScroll` would treat the next session's first overflow as
"already scrollable" and skip the hop. A toggle while the picker is on screen is ignored for the same
reason; the value is read at the next arm.

`_pickerShown` is written by the razor block and read by the watcher, so the two cannot disagree about
who owns the container. It is deliberately NOT re-queried from the session in `OnAfterRenderAsync`: the
DOM update is an `await`, so a message landing in that window would arm the watcher for a transcript
the tree never emitted while the container still holds the picker — the rule of
`ChatMessageView.CaptureRenderedState` in [render-performance.md](../render-performance.md). The mirror
`_autoScrollWatchArmed` is flipped only after the JS call succeeded, and the armed check in
`OnCommonSettingsChanged` runs inside the dispatched lambda, not on the setter's thread: both are
persistent state, and a wrong value is never corrected by a later render.
