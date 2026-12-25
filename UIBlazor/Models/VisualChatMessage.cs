namespace UIBlazor.Models;

/// <summary>
/// Represents a chat message.
/// Saved in session history
/// </summary>
public class VisualChatMessage
{
    /// <summary>
    /// Gets or sets the unique identifier for the message.
    /// </summary>
    [JsonIgnore]
    public string Id { get; } = DateTime.Now.ToString("s") + Guid.NewGuid();

    /// <summary>
    /// Gets or sets the content of the message. Without thinking block.
    /// </summary>
    public string Content { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the content of the Reasoning message. Aka Think block.
    /// </summary>
    [JsonIgnore]
    public string ReasoningContent { get; set; } = string.Empty;

    public MessageTimings? Timings { get; set; }

    /// <summary>
    /// Gets or sets the timestamp when the message was created.
    /// </summary>
    public DateTime Timestamp { get; set; } = DateTime.Now;

    /// <summary>
    /// Флаг, что что-то поменялось
    /// </summary>
    [JsonIgnore]
    public bool IsShouldRender { get; set; }

    /// <summary>
    /// Raised when a rendered field changed while this message streams.
    /// <para>
    /// The subscribing <c>ChatMessageView</c> repaints ONE bubble from it, so a token no longer
    /// requires the parent to re-render the whole transcript. With a long history that was the
    /// dominant cost: every token ran SetParameters + ShouldRender over all messages in the
    /// session, though exactly one of them changed.
    /// </para>
    /// </summary>
    public event Action? Changed;

    /// <summary>Notifies the subscribing view that a rendered field changed.</summary>
    public void NotifyChanged() => Changed?.Invoke();

    /// <summary>
    /// Gets or sets whether this message is currently streaming.
    /// </summary>
    [JsonIgnore]
    public bool IsStreaming { get; set; }

    /// <summary>
    /// When the request that produces this message was issued, stamped by
    /// <see cref="CreateStreaming"/> - the moment the bubble appears, which is the moment the wait
    /// for the first token starts.
    /// <para>
    /// Not serialized: a reloaded session has no wait to measure, and a stale stamp would draw a
    /// clock on a message that is not streaming.
    /// </para>
    /// </summary>
    [JsonIgnore]
    public DateTime? FirstTokenWaitStartedAtUtc { get; set; }

    /// <summary>
    /// True while the bubble is on screen with nothing in it yet: the request is out, the first
    /// token has not arrived. This is the window the wait badge counts.
    /// <para>
    /// Derived from <see cref="ConversationSession.IsEmptyAssistant"/> instead of a second copy of
    /// the "carries nothing" rule, so the badge cannot disagree with the wire filter about what an
    /// empty turn is. A retry is excluded: the retry countdown is already on screen, and two clocks
    /// counting the same wait would contradict each other. That guard is the MAIN agent's - a branch
    /// arms its countdown on <see cref="SubAgentMessage"/> and discards the turn before the backoff,
    /// so there is no bubble to badge there.
    /// </para>
    /// </summary>
    [JsonIgnore]
    public bool IsAwaitingFirstToken
        => IsStreaming && !IsRetrying && ConversationSession.IsEmptyAssistant(this);

    /// <summary>
    /// User interject message added to a running sub-agent branch ("write to the branch
    /// while it works"). SubAgentView renders interjects as compact user bubbles while the
    /// initial task message (also Role=User) stays hidden — it duplicates the header task.
    /// Not serialized: only relevant for live branch rendering.
    /// </summary>
    [JsonIgnore]
    public bool IsInterject { get; set; }

    /// <summary>
    /// Gets or sets whether this message is currently being edited.
    /// </summary>
    [JsonIgnore]
    public bool IsEditing { get; set; }

    /// <summary>
    /// Temporary storage for content during editing.
    /// </summary>
    [JsonIgnore]
    public string TempContent { get; set; } = string.Empty;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Model { get; set; }

    /// <summary>
    /// Gets or sets the role associated with the message (e.g., "user", "assistant").
    /// </summary>
    public string Role { get; set; } = ChatMessageRole.User;

    /// <summary>
    /// Native tool_calls from the API response (for assistant messages using native tools).
    /// </summary>
    public List<ToolCall>? ToolCalls { get; set; }

    /// <summary>
    /// Изображения, приложенные к сообщению пользователя. Сериализуются с сессией;
    /// переносятся в wire-историю (кроме запроса компрессии) и рендерятся в пузыре.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ChatImage>? Images { get; set; }

    /// <summary>
    /// Whether the message block is expanded or collapsed.
    /// </summary>
    [JsonIgnore]
    public bool IsExpanded { get; set; }

    /// <summary>
    /// True when the message proposes a plan, i.e. carries the <see cref="PlanMarker"/> marker.
    /// <para>
    /// Computed from <see cref="Content"/> on every read instead of being stored: the marker is
    /// part of the text the model sent, so the flag cannot drift from it and needs no field in the
    /// session file. The plan itself is ordinary markdown - there is no second copy of the text.
    /// </para>
    /// <para>
    /// Assistant only: a user message that quotes the marker is not a proposal, and the user
    /// bubble does not strip it - it would show the tag and offer to start an Agent run.
    /// </para>
    /// </summary>
    [JsonIgnore]
    public bool IsPlan => Role == ChatMessageRole.Assistant && PlanMarker.IsPresent(Content);

    [JsonIgnore]
    public int RetryCountdown { get; set; }

    [JsonIgnore]
    public int RetryAttempt { get; set; }

    [JsonIgnore]
    public int MaxRetryAttempts { get; set; }

    [JsonIgnore]
    public bool IsRetrying => RetryCountdown > 0;

    /// <summary>
    /// A technical note about the transport, not a conversation turn: a retry that is about to
    /// happen, a rejected request, a timeout.
    /// <para>
    /// Such a note is rendered as a compact line and is <b>never sent to the model</b>
    /// (<see cref="ConversationSession.BuildWire"/> skips it, so do compression and the token
    /// estimate). The model must not pay for our transport noise, and a "timeout" line in the
    /// context invites the model to comment on it.
    /// </para>
    /// <para>
    /// Persisted with the session on purpose: after a reload the user can still see that a run
    /// spent six attempts on a flapping endpoint — exactly the context needed to explain a slow
    /// run.
    /// </para>
    /// </summary>
    public bool IsTechnical { get; set; }

    /// <summary>
    /// What the note reports (see <see cref="IsTechnical"/>): the divider row takes its title, icon
    /// and accent from it.
    /// <para>
    /// Written only when it is not <see cref="TechnicalNoteKind.Retry"/>: every note that predates
    /// the enum is a retry note, so the default keeps old session files byte-identical.
    /// </para>
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public TechnicalNoteKind NoteKind { get; set; }

    /// <summary>
    /// The summary that compression put in place of a collapsed slice of the history
    /// (<c>ChatService</c> creates exactly one per compression).
    /// <para>
    /// It is an Assistant message with content, which is what makes the flag necessary: anything
    /// asking "what did the agent say" would otherwise be able to answer with the summarizer's own
    /// prose. A sub-agent branch reports the last answer WITH content to its parent, and after a
    /// mid-run compression the only such message of a branch that then ran into a limit was the
    /// summary — so the delegating agent received "Here is a summary of the conversation so far…"
    /// as the deliverable of a task that produced nothing.
    /// </para>
    /// </summary>
    public bool IsCompressedSummary { get; set; }

    /// <summary>
    /// Creates a technical note (see <see cref="IsTechnical"/>).
    /// </summary>
    /// <param name="content">
    /// Already-formatted single-line detail (attempt numbers, reason). Rendered as plain text, never
    /// as markdown - see <see cref="IsTechnical"/>. The kind of note is its TITLE in the UI
    /// (<see cref="NoteKind"/>), not part of this string: the content must stay stable so two notes
    /// from two attempts are comparable at a glance.
    /// </param>
    /// <param name="kind">What the note reports; a retry note unless stated otherwise.</param>
    public static VisualChatMessage CreateTechnical(string content, TechnicalNoteKind kind = TechnicalNoteKind.Retry) => new()
    {
        Role = ChatMessageRole.Assistant,
        IsTechnical = true,
        NoteKind = kind,
        IsExpanded = true,
        Content = content
    };

    /// <summary>
    /// Creates an assistant message marked as streaming (used while receiving an LLM response).
    /// </summary>
    public static VisualChatMessage CreateStreaming(string initialContent = "") => new()
    {
        Role = ChatMessageRole.Assistant,
        IsStreaming = true,
        IsExpanded = true,
        Content = initialContent,
        // The wait for the first token starts HERE: the bubble exists from the moment the request
        // goes out, so the stamp cannot be taken later without losing the seconds that matter most
        // (a provider that takes 20 s to answer its first byte).
        FirstTokenWaitStartedAtUtc = DateTime.UtcNow
    };

    /// <summary>
    /// Creates a user message (chat input, sub-agent task, restored after compression).
    /// Опциональные изображения прикладываются к сообщению (вставка из буфера обмена).
    /// Пустой список нормализуется в null: поле ввода всегда отдаёт List (не null), и без
    /// этой нормализации каждое текстовое сообщение писало бы "Images":[] в файл сессии
    /// (WhenWritingNull не срабатывает на пустой список) и несло бы пустой список в wire.
    /// </summary>
    public static VisualChatMessage CreateUser(string content, bool isExpanded = true, IReadOnlyList<ChatImage>? images = null) => new()
    {
        Role = ChatMessageRole.User,
        IsExpanded = isExpanded,
        Content = content,
        Images = images is { Count: > 0 } ? images.ToList() : null
    };
}
