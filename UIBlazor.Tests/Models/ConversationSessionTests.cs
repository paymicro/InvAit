namespace UIBlazor.Tests.Models;

/// <summary>
/// <see cref="ConversationSession.BuildWire"/> is the SINGLE assembly point of the LLM request
/// history: it filters out the live/streaming message, empty assistant turns and normalises
/// orphaned tool calls — the wire messages must carry the real conversation only.
/// </summary>
public class ConversationSessionTests
{
    [Fact]
    public void BuildWire_EmptyAssistantMessage_ExcludedFromHistory()
    {
        // Arrange - a turn that produced no payload: the bubble never enters the history
        // (turns are created lazily today; a reloaded legacy session may still carry one).
        var session = new ConversationSession { Id = "s" };
        session.AddMessage(VisualChatMessage.CreateUser("hello"));
        session.AddMessage(new VisualChatMessage
        {
            Role = ChatMessageRole.Assistant,
            Content = string.Empty
        });

        // Act
        var (messages, _) = session.BuildWire("sys");

        // Assert: system + the real user message; the empty assistant turn must not reach the LLM.
        Assert.Equal(2, messages.Count);
        Assert.Equal(ChatMessageRole.System, messages[0].Role);
        Assert.Equal("sys", messages[0].Content);
        Assert.Equal(ChatMessageRole.User, messages[1].Role);
        Assert.Equal("hello", messages[1].Content);
        Assert.DoesNotContain(messages, m => m.Role == ChatMessageRole.Assistant);
    }

    [Fact]
    public void BuildWire_StreamingMessageWithToolResults_NoOrphanedToolCalls()
    {
        // Arrange - streaming assistant carrying tool results: PrepareMessages unfolds it into
        // SEVERAL wire messages [assistant(tool_calls), tool(r1), tool(r2)]. The old drop-by-wire-count
        // (Take(count - 1)) cut only the LAST tool message, leaving assistant(tool_calls) without
        // its answer → orphaned tool → API 400. The identity drop removes the WHOLE message.
        var session = new ConversationSession { Id = "s" };
        session.AddMessage(VisualChatMessage.CreateUser("do work"));
        session.AddMessage(new VisualChatMessage
        {
            Role = ChatMessageRole.Assistant,
            IsStreaming = true,
            Content = string.Empty,
            ToolCalls =
            [
                new ToolCall
                {
                    Id = "c1",
                    Function = new ToolCallFunction { Name = "read_files", Arguments = "{\"filePath\":\"a.cs\"}" },
                    Result = new ToolResult { Content = "file data", Name = "read_files", Success = true }
                },
                new ToolCall
                {
                    Id = "c2",
                    Function = new ToolCallFunction { Name = "grep_search", Arguments = "{\"pattern\":\"x\"}" },
                    Result = new ToolResult { Content = "match", Name = "grep_search", Success = true }
                }
            ]
        });

        // Act
        var (messages, _) = session.BuildWire("sys");

        // Assert: system + user only — the streaming message is dropped WHOLE (no orphaned
        // assistant(tool_calls) and no tool messages answering a dropped call).
        Assert.Equal(2, messages.Count);
        Assert.Equal(ChatMessageRole.System, messages[0].Role);
        Assert.Equal(ChatMessageRole.User, messages[1].Role);
        Assert.DoesNotContain(messages, m => m.Role == ChatMessageRole.Assistant);
        Assert.DoesNotContain(messages, m => m.Role == ChatMessageRole.Tool);
    }

    [Fact]
    public void BuildWire_CompletedTailWithToolResults_KeptVerbatim()
    {
        // Arrange - the same shape but NOT streaming: the message stays in the history verbatim
        // (assistant + its tool results), proving the drop is tied to the streaming flag only.
        var session = new ConversationSession { Id = "s" };
        session.AddMessage(VisualChatMessage.CreateUser("do work"));
        session.AddMessage(new VisualChatMessage
        {
            Role = ChatMessageRole.Assistant,
            ToolCalls =
            [
                new ToolCall
                {
                    Id = "c1",
                    Function = new ToolCallFunction { Name = "read_files", Arguments = "{\"filePath\":\"a.cs\"}" },
                    Result = new ToolResult { Content = "file data", Name = "read_files", Success = true }
                }
            ]
        });

        // Act
        var (messages, _) = session.BuildWire("sys");

        // Assert: system + user + assistant(tool_calls) + tool(result) — nothing dropped.
        Assert.Equal(4, messages.Count);
        Assert.Equal(ChatMessageRole.Assistant, messages[2].Role);
        Assert.Equal(ChatMessageRole.Tool, messages[3].Role);
        Assert.Equal("c1", messages[3].ToolCallId);
    }

    #region CollapseMessages (in-place compression)

    /// <summary>
    /// Builds a session from the given messages, returning them so the test can address them
    /// by reference (CollapseMessages matches by identity, not by Id).
    /// </summary>
    private static (ConversationSession Session, List<VisualChatMessage> Messages) CreateSession(int count)
    {
        var session = new ConversationSession { Id = "s" };
        var messages = new List<VisualChatMessage>();
        for (var i = 0; i < count; i++)
        {
            var message = i % 2 == 0
                ? VisualChatMessage.CreateUser($"u{i}")
                : new VisualChatMessage { Role = ChatMessageRole.Assistant, Content = $"a{i}" };
            messages.Add(message);
            session.AddMessage(message);
        }

        return (session, messages);
    }

    [Fact]
    public void CollapseMessages_ReplacesOnlyGiven_AndInsertsSummaryInPlace()
    {
        // Arrange: u0 a1 u2 a3 u4 a5 u6 a7 (8 visible messages)
        var (session, messages) = CreateSession(8);
        var summary = new VisualChatMessage { Role = ChatMessageRole.Assistant, Content = "summary" };

        // Act: collapse the middle (a3, u4) — what ChatService.PlanCompression picks.
        var collapsed = session.CollapseMessages([messages[3], messages[4]], summary);

        // Assert: [u0 a1 u2][summary][a5 u6 a7] — the summary sits where the collapsed part was,
        // NOT at the end of the history (where the model would read it as the newest turn).
        Assert.True(collapsed);
        var after = session.GetMessagesSnapshot();
        Assert.Equal(7, after.Count);
        Assert.Same(messages[0], after[0]);
        Assert.Same(messages[1], after[1]);
        Assert.Same(messages[2], after[2]);
        Assert.Same(summary, after[3]);
        Assert.Same(messages[5], after[4]);
        Assert.Same(messages[6], after[5]);
        Assert.Same(messages[7], after[6]);
    }

    [Fact]
    public void CollapseMessages_KeepsLiveStreamingMessageByIdentity()
    {
        // Arrange: an agent run is streaming into the last message. The agent loop keeps writing
        // into that exact object, so the compression must not drop it from the history
        // (SetMessages did — the UI stopped updating and the generation looked frozen).
        var (session, messages) = CreateSession(7);
        var live = VisualChatMessage.CreateStreaming();
        session.AddMessage(live);
        messages.Add(live);
        var summary = new VisualChatMessage { Role = ChatMessageRole.Assistant, Content = "summary" };

        // Act
        session.CollapseMessages([messages[2], messages[3]], summary);

        // Assert: the live message is still the LAST element and is the same instance.
        var after = session.GetMessagesSnapshot();
        Assert.Same(live, after[^1]);
        Assert.Contains(live, after);
    }

    [Fact]
    public void CollapseMessages_KeepsMessagesAppendedDuringCompression()
    {
        // Arrange: the summary is generated while the user types an interject into the running
        // chat. That message was appended AFTER the compression snapshot — it must survive.
        var (session, messages) = CreateSession(6);
        var interject = VisualChatMessage.CreateUser("interject");
        session.AddMessage(interject);
        var summary = new VisualChatMessage { Role = ChatMessageRole.Assistant, Content = "summary" };

        // Act: collapse the planned slice only.
        session.CollapseMessages([messages[2], messages[3]], summary);

        // Assert
        var after = session.GetMessagesSnapshot();
        Assert.Same(interject, after[^1]);
        Assert.Equal(6, after.Count); // 6 + interject - 2 collapsed + summary
    }

    [Fact]
    public void CollapseMessages_RaisesMessagesReplaced_AndChanged()
    {
        // Arrange: mirrors (SubAgentMessage) and autosave listen to these events.
        var (session, messages) = CreateSession(4);
        List<VisualChatMessage>? replaced = null;
        var changed = 0;
        session.MessagesReplaced += list => replaced = list;
        session.Changed += _ => changed++;
        var summary = new VisualChatMessage { Role = ChatMessageRole.Assistant, Content = "summary" };

        // Act
        session.CollapseMessages([messages[1]], summary);

        // Assert: the mirror receives the COMPACTED history, not the removed message.
        Assert.NotNull(replaced);
        Assert.Equal(4, replaced.Count);
        Assert.Contains(summary, replaced);
        Assert.DoesNotContain(messages[1], replaced);
        Assert.Equal(1, changed);
    }

    [Fact]
    public void CollapseMessages_NothingToCollapse_ReturnsFalse_AndChangesNothing()
    {
        // Arrange
        var (session, _) = CreateSession(3);
        var changed = 0;
        session.Changed += _ => changed++;
        var summary = new VisualChatMessage { Role = ChatMessageRole.Assistant, Content = "summary" };
        var stranger = VisualChatMessage.CreateUser("not in this session");

        // Act: none of the targets belongs to the history.
        var collapsed = session.CollapseMessages([stranger], summary);

        // Assert
        Assert.False(collapsed);
        Assert.Equal(3, session.GetMessageCount());
        Assert.Equal(0, changed);
    }

    #endregion

    #region Image persistence

    /// <summary>
    /// Сессия сериализуется дефолтными опциями JsonSerializer (LocalStorageService):
    /// (1) base64 картинки пишется ОДИН раз — DataUrl обязан быть [JsonIgnore], иначе
    /// localStorage получает двойной payload и квота 5 МБ сносит чужие сессии;
    /// (2) текстовое сообщение не пишет "Images" вовсе — пустой список нормализован в null.
    /// </summary>
    [Fact]
    public void Serialize_ImagePayloadWrittenOnce_AndTextOnlyMessageHasNoImagesField()
    {
        // Arrange
        var session = new ConversationSession { Id = "s" };
        var image = new ChatImage("image/png", "QUJD", "shot.png");
        session.AddMessage(VisualChatMessage.CreateUser("look", images: [image]));
        session.AddMessage(VisualChatMessage.CreateUser("plain text"));

        // Act — те же опции, что у LocalStorageService
        var json = JsonSerializer.Serialize(session);

        // Assert: base64 встречается ровно один раз (DataUrl не сериализован)
        Assert.Equal(1, CountOccurrences(json, "QUJD"));
        Assert.DoesNotContain("data:image/png;base64", json);

        // Текстовое сообщение не несёт поля Images вообще
        using var doc = JsonDocument.Parse(json);
        var messages = doc.RootElement.GetProperty("Messages");
        var plain = messages.EnumerateArray().Single(m => m.GetProperty("Content").GetString() == "plain text");
        Assert.False(plain.TryGetProperty("Images", out _));

        // А сообщение с картинкой — несёт, и после десериализации картинка цела
        var restored = JsonSerializer.Deserialize<ConversationSession>(json)!;
        var restoredImage = Assert.Single(restored.GetMessagesSnapshot().Single(m => m.Content == "look").Images!);
        Assert.Equal(image, restoredImage);
    }

    /// <summary>
    /// The per-message cache share is a FACT OF HISTORY and is persisted with the timings, unlike
    /// the session accumulator (<see cref="ConversationSession.PromptCache"/>), which is
    /// <c>[JsonIgnore]</c>: after a reload the badges are still there and the header gauge is not.
    /// </summary>
    [Fact]
    public void Serialize_MessageCachePercent_SurvivesReload()
    {
        // Arrange
        var session = new ConversationSession { Id = "s" };
        var message = new VisualChatMessage { Role = ChatMessageRole.Assistant, Content = "answer" };
        message.Timings = new MessageTimings { Tokens = 10, CachePercent = 87 };
        session.AddMessage(message);

        // Act
        var restored = JsonSerializer.Deserialize<ConversationSession>(JsonSerializer.Serialize(session))!;

        // Assert
        Assert.Equal(87, restored.GetMessagesSnapshot().Single().Timings!.CachePercent);
    }

    /// <summary>
    /// The note kind is a file format: a retry note writes no field at all (every note that
    /// predates the enum is one), an error note writes its kind and survives a reload.
    /// </summary>
    [Fact]
    public void Serialize_NoteKind_WrittenOnlyForErrorNotes()
    {
        // Arrange
        var session = new ConversationSession { Id = "s" };
        session.AddMessage(VisualChatMessage.CreateTechnical("1/3 in 0:02 — boom"));
        session.AddMessage(VisualChatMessage.CreateTechnical("HTTP transport: Stream failed", TechnicalNoteKind.Error));

        // Act
        var json = JsonSerializer.Serialize(session);

        // Assert: only the error note carries the field, and the kind survives the round trip.
        using var doc = JsonDocument.Parse(json);
        var messages = doc.RootElement.GetProperty("Messages").EnumerateArray().ToList();
        Assert.False(messages[0].TryGetProperty(nameof(VisualChatMessage.NoteKind), out _));
        Assert.True(messages[1].TryGetProperty(nameof(VisualChatMessage.NoteKind), out _));

        var restored = JsonSerializer.Deserialize<ConversationSession>(json)!;
        var notes = restored.GetMessagesSnapshot();
        Assert.Equal(TechnicalNoteKind.Retry, notes[0].NoteKind);
        Assert.Equal(TechnicalNoteKind.Error, notes[1].NoteKind);
    }

    [Fact]
    public void InsertBefore_PutsTheNoteInFrontOfTheAnchor()
    {
        // Arrange: a note about a failure of a turn goes BEFORE that turn's bubble.
        var session = new ConversationSession { Id = "s" };
        session.AddMessage(VisualChatMessage.CreateUser("hi"));
        var bubble = VisualChatMessage.CreateStreaming();
        session.AddMessage(bubble);
        var note = VisualChatMessage.CreateTechnical("HTTP transport: Stream failed", TechnicalNoteKind.Error);

        // Act
        var inserted = session.InsertBefore(bubble.Id, note);

        // Assert
        Assert.True(inserted);
        var messages = session.GetMessagesSnapshot();
        Assert.Equal(3, messages.Count);
        Assert.Same(note, messages[1]);
        Assert.Same(bubble, messages[2]);
    }

    [Fact]
    public void InsertBefore_UnknownAnchor_ReportsFailure()
    {
        // Arrange
        var session = new ConversationSession { Id = "s" };

        // Act
        var inserted = session.InsertBefore("no-such-message", VisualChatMessage.CreateTechnical("x"));

        // Assert: the caller appends instead of losing the note.
        Assert.False(inserted);
        Assert.Equal(0, session.GetMessageCount());
    }

    [Fact]
    public void CreateUser_EmptyImagesList_NormalizedToNull()
    {
        // Поле ввода всегда отдаёт List (не null) — CreateUser — единственная точка нормализации
        var message = VisualChatMessage.CreateUser("text", images: []);
        Assert.Null(message.Images);
    }

    // ───────────────────────────────────────────────────────────────────────
    //  CreatedAt — дата ПЕРВОГО сообщения, а не момент открытия чата
    // ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void CreatedAt_IsTheFirstMessageTimestamp_NotTheSessionCreationTime()
    {
        // Сессия создаётся при старте приложения, а первое сообщение может прийти через час:
        // показывать в списке время открытия значило бы врать.
        var session = new ConversationSession { Id = "s" };
        var openedAt = session.CreatedAt;
        var sentAt = openedAt.AddHours(1);

        session.AddMessage(new VisualChatMessage { Content = "hello", Timestamp = sentAt });

        Assert.Equal(sentAt, session.CreatedAt);
        Assert.NotEqual(openedAt, session.CreatedAt);
    }

    [Fact]
    public void CreatedAt_IsNotMovedByLaterMessages()
    {
        // Дата начала — у первого сообщения; следующие её не двигают.
        var session = new ConversationSession { Id = "s" };
        var first = new DateTime(2026, 1, 2, 3, 4, 5);
        session.AddMessage(new VisualChatMessage { Content = "first", Timestamp = first });
        session.AddMessage(new VisualChatMessage { Content = "second", Timestamp = first.AddMinutes(30) });

        Assert.Equal(first, session.CreatedAt);
    }

    [Fact]
    public void CreatedAt_EmptySession_IsNotSetByAnEmptySetMessages()
    {
        // Гард messages.Count > 0: пустой список не должен ни падать на messages[0],
        // ни затирать дату.
        var session = new ConversationSession { Id = "s" };
        var openedAt = session.CreatedAt;

        session.SetMessages([]);

        Assert.Equal(openedAt, session.CreatedAt);
    }

    [Fact]
    public void CreatedAt_SetMessagesOnEmptySession_TakesTheFirstMessageTimestamp()
    {
        // Тот же инвариант для пути SetMessages (замена всего списка).
        var session = new ConversationSession { Id = "s" };
        var first = new DateTime(2026, 2, 3, 4, 5, 6);

        session.SetMessages([
            new VisualChatMessage { Content = "first", Timestamp = first },
            new VisualChatMessage { Content = "second", Timestamp = first.AddMinutes(5) }
        ]);

        Assert.Equal(first, session.CreatedAt);
    }

    [Fact]
    public void CreatedAt_SetMessagesOnNonEmptySession_DoesNotMoveTheSessionStart()
    {
        // Замена списка на НЕПУСТОЙ сессии дату начала не двигает.
        var session = new ConversationSession { Id = "s" };
        var first = new DateTime(2026, 3, 4, 5, 6, 7);
        session.AddMessage(new VisualChatMessage { Content = "first", Timestamp = first });

        session.SetMessages([
            new VisualChatMessage { Role = ChatMessageRole.Assistant, Content = "summary", Timestamp = first.AddDays(1) }
        ]);

        Assert.Equal(first, session.CreatedAt);
    }

    [Fact]
    public void CreatedAt_CollapseMessages_DoesNotMoveTheSessionStart()
    {
        // РЕАЛЬНЫЙ путь компрессии — CollapseMessages (in-place, по ссылкам), а не SetMessages.
        // Сворачивается начало переписки, но дата её начала — не то, что переписывает компрессия.
        var session = new ConversationSession { Id = "s" };
        var first = new DateTime(2026, 5, 6, 7, 8, 9);
        var head = new VisualChatMessage { Content = "first", Timestamp = first };
        var middle = new VisualChatMessage { Content = "middle", Timestamp = first.AddMinutes(1) };
        var tail = new VisualChatMessage { Content = "tail", Timestamp = first.AddMinutes(2) };
        session.AddMessage(head);
        session.AddMessage(middle);
        session.AddMessage(tail);

        var summary = new VisualChatMessage
        {
            Role = ChatMessageRole.Assistant,
            Content = "summary",
            IsCompressedSummary = true,
            Timestamp = first.AddDays(1)
        };
        session.CollapseMessages([head, middle], summary);

        Assert.Equal(first, session.CreatedAt);
    }

    [Fact]
    public void CreatedAt_RemovingTheFirstMessage_DoesNotRecalculateIt()
    {
        // Дата — момент начала переписки, а не «timestamp текущего первого сообщения»:
        // удаление первого сообщения её не пересчитывает.
        var session = new ConversationSession { Id = "s" };
        var first = new DateTime(2026, 6, 7, 8, 9, 10);
        var head = new VisualChatMessage { Content = "first", Timestamp = first };
        session.AddMessage(head);
        session.AddMessage(new VisualChatMessage { Content = "second", Timestamp = first.AddMinutes(5) });

        session.RemoveMessage(head.Id);

        Assert.Equal(first, session.CreatedAt);
    }

    [Fact]
    public void CreatedAt_SurvivesSerialization()
    {
        // Дата — часть файла сессии: после перезагрузки она та же, а не «сейчас».
        var session = new ConversationSession { Id = "s" };
        var first = new DateTime(2026, 4, 5, 6, 7, 8);
        session.AddMessage(new VisualChatMessage { Content = "first", Timestamp = first });

        var restored = JsonSerializer.Deserialize<ConversationSession>(JsonSerializer.Serialize(session))!;

        Assert.Equal(first, restored.CreatedAt);
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + value.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    #endregion

    #region Usage indicators

    [Fact]
    public void CountToolCalls_SumsCallsOfAllMessages()
    {
        var session = new ConversationSession { Id = "s" };
        session.AddMessage(new VisualChatMessage
        {
            Role = ChatMessageRole.Assistant,
            ToolCalls =
            [
                new ToolCall { Id = "1", Function = new ToolCallFunction { Name = "read_files" } },
                new ToolCall { Id = "2", Function = new ToolCallFunction { Name = "grep" } }
            ]
        });
        session.AddMessage(new VisualChatMessage
        {
            Role = ChatMessageRole.Assistant,
            ToolCalls = [new ToolCall { Id = "3", Function = new ToolCallFunction { Name = "bash" } }]
        });
        session.AddMessage(VisualChatMessage.CreateUser("no tools here"));

        Assert.Equal(3, session.CountToolCalls());
    }

    [Fact]
    public void CountToolCalls_IsZero_ForEmptySession()
    {
        Assert.Equal(0, new ConversationSession { Id = "s" }.CountToolCalls());
    }

    [Fact]
    public void UsageLimits_AndPromptCache_AreNotPersisted()
    {
        // A quota window lives for minutes, and the cache total describes work of THIS run: a
        // value restored from a session file would describe a limit that expired days ago and a
        // saving the current run never made.
        var session = new ConversationSession
        {
            Id = "s",
            UsageLimits = new ProviderUsageLimits { RateLimitLimit = 200, RateLimitRemaining = 185 },
            PromptCache = new PromptCacheHit(100, 200)
        };

        var restored = JsonSerializer.Deserialize<ConversationSession>(JsonSerializer.Serialize(session))!;

        Assert.Null(restored.UsageLimits);
        Assert.Null(restored.PromptCache);
    }

    #endregion
}
