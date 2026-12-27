# The two shared clocks and the three badges built on them

`ToolTimeoutBadge`, `SubAgentTimeBadge` and `FirstTokenWaitBadge` answer different questions — time LEFT before a tool is killed, time SPENT against a branch limit, how long the bubble has waited for its first token — so they stay three components. What they share has one home each:

- **`Utils/ClockText.Format`** — the m:ss digits. Two copies round differently (ceil for a countdown, round for a measurement) and the same second reads as two quantities in two adjacent badges.
- **`Utils/TickingClock`** — an interval plus "re-render only when the string changed". The snapshot must encode EVERYTHING the badge shows, style flags included: a countdown frozen at `0:00` keeps the same digits while the badge turns red, and a wait badge whose first token lands in the same rounded second keeps the same digits while it must disappear. Its callback is wrapped like its snapshot, because a throw on a thread-pool thread does not fail a render — it takes the runtime down.

None of the three inherits `ThrottledComponentBase`: the subclassing gate is driven by `HasChanges`, and a clock that must tick while the rest of the block is idle cannot live behind a verdict about the model. That is also why the wait badge owns its ticker rather than being driven by `ChatMessageView` / `SubAgentView`: those repaint on message EVENTS, and there are none while the model is silent — the situation the badge exists for.

The wait badge is the one clock whose VALUE is not a duration of something that happened: it counts up from `VisualChatMessage.FirstTokenWaitStartedAtUtc` (stamped by `CreateStreaming`) and shows only while `IsAwaitingFirstToken` holds — streaming, not retrying, carrying nothing yet (`ConversationSession.IsEmptyAssistant`, the rule the wire filter uses). The first payload ends it, and the component is disposed with the badge.
