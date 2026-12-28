namespace UIBlazor.Tests.Components;

/// <summary>
/// Sending a message: the interject window, the compression gate, the command dispatcher and the
/// cancel-then-send regression. The turn loop itself is covered by <c>AiChatTurnLoopTests</c>.
/// </summary>
public class AiChatSendMessageTests : AiChatTestsBase
{
    [Fact]
    public async Task ShouldSendMessage_WhenContentProvided()
    {
        // Arrange - the turn produces no payload at all. ONE attempt only: this test is about the
        // user message reaching the session, not about the empty-turn retry (which spends several
        // attempts and leaves a note per attempt - covered by AiChatTurnLoopTests).
        CommonOptions.MaxRetries = 1;
        var content = "Test message";
        MockChatService
            .Setup(x => x.GetTurnCompletionsAsync(It.IsAny<ConversationSession>(), It.IsAny<VisualChatMessage?>(),
                It.IsAny<IReadOnlyList<Tool>?>(), It.IsAny<CompletionsResult>(), It.IsAny<CancellationToken>()))
            .Returns(AsyncEnumerable.Empty<ChatDelta>);
        MockChatService.Setup(x => x.SaveSessionAsync()).Returns(Task.CompletedTask);

        var cut = Render<AiChat>();

        // Act - call SendMessageAsync directly
        await cut.InvokeAsync(async () => await cut.Instance.SendMessageAsync(content));

        // Assert - the user message is appended, and the empty turn leaves ONE terminal technical
        // note. With MaxRetries = 1 there is no retry note (nothing was retried); the note is the
        // only assistant-side entry, because a visible bubble would be sent to the model as its own
        // last utterance on the next turn.
        var sessionMessages = Session.GetMessagesSnapshot();
        Assert.Equal(2, sessionMessages.Count);
        Assert.Equal(content, sessionMessages[0].Content);
        Assert.Equal(ChatMessageRole.User, sessionMessages[0].Role);
        Assert.True(sessionMessages[1].IsTechnical);
        Assert.Contains(string.Format(SharedResource.EmptyResponseAfterRetries, 1), sessionMessages[1].Content);
    }

    [Fact]
    public async Task SendMessageAsync_WithImages_CreatesUserMessageWithImages()
    {
        // Arrange - the turn produces no payload at all: only the user message (and the
        // images riding on it) reaching the session matters here.
        CommonOptions.MaxRetries = 1;
        var image = new ChatImage("image/png", "<small base64>", "shot.png");
        MockChatService
            .Setup(x => x.GetTurnCompletionsAsync(It.IsAny<ConversationSession>(), It.IsAny<VisualChatMessage?>(),
                It.IsAny<IReadOnlyList<Tool>?>(), It.IsAny<CompletionsResult>(), It.IsAny<CancellationToken>()))
            .Returns(AsyncEnumerable.Empty<ChatDelta>);
        MockChatService.Setup(x => x.SaveSessionAsync()).Returns(Task.CompletedTask);

        var cut = Render<AiChat>();

        // Act - the images overload
        await cut.InvokeAsync(async () => await cut.Instance.SendMessageAsync("look at this", new[] { image }));

        // Assert - the user message carries the same image
        var sessionMessages = Session.GetMessagesSnapshot();
        Assert.Equal(ChatMessageRole.User, sessionMessages[0].Role);
        Assert.Equal("look at this", sessionMessages[0].Content);
        Assert.NotNull(sessionMessages[0].Images);
        Assert.Equal(image, Assert.Single(sessionMessages[0].Images!));
    }

    [Fact]
    public async Task SendMessageAsync_ImageOnly_EmptyTextIsAllowed()
    {
        // Arrange - картинка без текста — валидное сообщение (image-only тур): пустой текст
        // больше не отклоняется, если есть вложения. Мок-тур пуст, чтобы прогон завершился
        // сразу и не зашумлять сессию.
        CommonOptions.MaxRetries = 1;
        var image = new ChatImage("image/png", "<small base64>", "shot.png");
        MockChatService
            .Setup(x => x.GetTurnCompletionsAsync(It.IsAny<ConversationSession>(), It.IsAny<VisualChatMessage?>(),
                It.IsAny<IReadOnlyList<Tool>?>(), It.IsAny<CompletionsResult>(), It.IsAny<CancellationToken>()))
            .Returns(AsyncEnumerable.Empty<ChatDelta>);
        MockChatService.Setup(x => x.SaveSessionAsync()).Returns(Task.CompletedTask);

        var cut = Render<AiChat>();

        // Act - image-only: пустой текст + одно вложение
        await cut.InvokeAsync(async () => await cut.Instance.SendMessageAsync("", new[] { image }));

        // Assert - сообщение создано и попало в сессию
        var sessionMessages = Session.GetMessagesSnapshot();
        var userMessage = Assert.Single(sessionMessages, m => m.Role == ChatMessageRole.User);
        Assert.Equal("", userMessage.Content);
        Assert.NotNull(userMessage.Images);
        Assert.Equal(image, Assert.Single(userMessage.Images!));
    }

    [Fact]
    public async Task SendMessageAsync_WhileStreaming_InterjectAddedWithoutNewRun()
    {
        // Arrange: the turn streams until released — IsLoading stays true.
        var release = new TaskCompletionSource();
        MockChatService
            .Setup(x => x.GetTurnCompletionsAsync(It.IsAny<ConversationSession>(), It.IsAny<VisualChatMessage?>(),
                It.IsAny<IReadOnlyList<Tool>?>(), It.IsAny<CompletionsResult>(), It.IsAny<CancellationToken>()))
            .Returns((ConversationSession _, VisualChatMessage? _, IReadOnlyList<Tool>? _, CompletionsResult capture, CancellationToken ct)
                => StreamUntilReleased(release, capture, ct));
        MockChatService.Setup(x => x.SaveSessionAsync()).Returns(Task.CompletedTask);
        SetupProcessStreamConsume();

        var cut = Render<AiChat>();

        // Start the run (IsLoading = true, interject window open).
        var firstRun = cut.InvokeAsync(async () => await cut.Instance.SendMessageAsync("start"));

        // Wait until the first delta is consumed — guarantees the interject window is open
        // (_acceptInterjects is set before ProcessStreamAsync starts consuming).
        await WaitUntilAsync(() => Session.GetMessagesSnapshot()[^1].Content == "streaming...");

        // Act: send a second message while the run is streaming — it must be ADDED to the
        // session right after the streaming message (interject), NOT silently dropped and
        // NOT followed by a new assistant placeholder (no new run).
        await cut.InvokeAsync(async () => await cut.Instance.SendMessageAsync("interject"));

        var snapshot = Session.GetMessagesSnapshot();
        Assert.Equal(3, snapshot.Count);
        Assert.Equal(ChatMessageRole.User, snapshot[^1].Role);
        Assert.Equal("interject", snapshot[^1].Content);
        Assert.Equal(1, RunCount); // GetTurnCompletionsAsync called exactly once (no new run)

        // Finish the run.
        release.TrySetResult();
        await firstRun;
    }

    /// <summary>
    /// Regression for the «messages are not sent during compression» item: the old guard
    /// (<c>if (IsLoading &amp;&amp; !_acceptInterjects) return;</c>) silently dropped anything the
    /// user typed while a manual /compress was streaming. The message is appended at once
    /// (the in-place collapse removes only the planned slice, so it survives) and the run that
    /// answers it is started once the compression ends.
    /// </summary>
    [Fact]
    public async Task SendMessageAsync_DuringCompression_QueuedAndAnsweredAfterCompression()
    {
        // Arrange: the compress command sets IsLoading = true and runs compression —
        // the interject window is closed (_acceptInterjects is only open for the agent loop).
        CommonOptions.MaxRetries = 1;
        var release = new TaskCompletionSource();
        MockChatService.Setup(x => x.CompressSessionAsync(It.IsAny<ConversationSession>(), It.IsAny<CompletionsResult>(), It.IsAny<CancellationToken>()))
            .Returns(AsyncEnumerable.Empty<ChatDelta>);
        MockChatService.Setup(x => x.SaveSessionAsync()).Returns(Task.CompletedTask);
        MockChatService.Setup(x => x.ProcessStreamAsync(
                It.IsAny<VisualChatMessage>(),
                It.IsAny<IAsyncEnumerable<ChatDelta>>(),
                It.IsAny<Action<List<ToolCall>>>(),
                It.IsAny<Action?>(),
                It.IsAny<CompletionsResult>(),
                It.IsAny<CancellationToken>()))
            .Returns(release.Task);
        SetupTurnScripts();

        var cut = Render<AiChat>();
        var compactRun = cut.InvokeAsync(async () => await cut.Instance.HandleCommandAsync(BuiltInCommand.Compress));

        // Wait until the compression assistant message is added (IsLoading = true).
        await WaitUntilAsync(() => Session.GetMessageCount() >= 1);

        // Act: a message typed during compression is not lost.
        await cut.InvokeAsync(async () => await cut.Instance.SendMessageAsync("during compression"));

        // Assert: the message is in the history right away, right after the compression bubble.
        var snapshot = Session.GetMessagesSnapshot();
        Assert.Equal(2, snapshot.Count);
        Assert.Equal("during compression", snapshot[^1].Content);
        Assert.Equal(ChatMessageRole.User, snapshot[^1].Role);

        // No turn was requested while the compression still streams.
        MockChatService.Verify(x => x.GetTurnCompletionsAsync(It.IsAny<ConversationSession>(),
            It.IsAny<VisualChatMessage?>(), It.IsAny<IReadOnlyList<Tool>?>(), It.IsAny<CompletionsResult>(),
            It.IsAny<CancellationToken>()), Times.Never);

        release.TrySetResult();
        await compactRun;

        // Once the compression ended, exactly one run answered the queued message.
        MockChatService.Verify(x => x.GetTurnCompletionsAsync(It.IsAny<ConversationSession>(),
            It.IsAny<VisualChatMessage?>(), It.IsAny<IReadOnlyList<Tool>?>(), It.IsAny<CompletionsResult>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// Two queued items in a row, in the order they arrived: a /compress typed during a run, then
    /// a message typed while that queued compression streams. The drain is a LOOP with a
    /// re-entrancy guard - the compression's own finally calls the drain again, and without the
    /// guard the two would nest and start the answering run twice.
    /// </summary>
    [Fact]
    public async Task QueuedCompress_ThenMessageDuringThatCompression_BothServedInOrder()
    {
        CommonOptions.MaxRetries = 1;
        var runRelease = new TaskCompletionSource();
        var compressRelease = new TaskCompletionSource();
        SetupTurnScripts(
            (_, ct) => StreamUntilReleasedLocal(runRelease, new CompletionsResult(), ct),
            (_, ct) => StreamDeltasAsync([new ChatDelta { Content = "answer" }], ct));

        var compressCalls = 0;
        // The compression's summary stream never yields until the gate opens: that is what keeps
        // the chat busy while the second item is typed.
        MockChatService.Setup(x => x.CompressSessionAsync(It.IsAny<ConversationSession>(),
                It.IsAny<CompletionsResult>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                Interlocked.Increment(ref compressCalls);
                return BlockedStream(compressRelease, CancellationToken.None);
            });
        MockChatService.Setup(x => x.SaveSessionAsync()).Returns(Task.CompletedTask);
        SetupProcessStreamConsume();

        var cut = Render<AiChat>();
        var run = cut.InvokeAsync(async () => await cut.Instance.SendMessageAsync("start"));
        await WaitUntilAsync(() => Session.GetMessagesSnapshot()[^1].Content == "streaming...");

        // Queue a /compress mid-run, then let the run finish: the drain serves the compression.
        await cut.InvokeAsync(async () => await cut.Instance.HandleCommandAsync($"/{BuiltInCommand.Compress}"));
        runRelease.TrySetResult();
        await WaitUntilAsync(() => compressCalls == 1);

        // Now type a message while that queued compression is running.
        await cut.InvokeAsync(async () => await cut.Instance.SendMessageAsync("while compressing"));
        Assert.Contains(Session.GetMessagesSnapshot(),
            m => m.Role == ChatMessageRole.User && m.Content == "while compressing");

        compressRelease.TrySetResult();

        // Both queued items were served: one compression, then the run answering the message.
        await WaitUntilAsync(() => Session.GetMessagesSnapshot().Any(m => m.Content == "answer"));
        await run;
        Assert.Equal(1, compressCalls);
    }

    /// <summary>
    /// An interject accepted during a run the loop abandons (here: a terminal transport error)
    /// must still be answered. The loop leaves through a <c>return</c> that never consults
    /// <c>HasNewUserMessage</c>, so without the end-of-run check the user's bubble sat last in the
    /// history with nobody to answer it — the old guard did not even accept it, and accepting it
    /// without a follow-up would be the same lost message with a receipt.
    /// </summary>
    [Fact]
    public async Task SendMessageAsync_InterjectDuringFailingRun_IsAnsweredByFollowUpRun()
    {
        CommonOptions.MaxRetries = 1;
        var release = new TaskCompletionSource();
        SetupTurnScripts(
            (_, ct) => FailAfterReleaseAsync(release, ct),
            (_, ct) => StreamDeltasAsync([new ChatDelta { Content = "answer" }], ct));
        MockChatService.Setup(x => x.SaveSessionAsync()).Returns(Task.CompletedTask);
        SetupProcessStreamConsume();

        var cut = Render<AiChat>();
        var run = cut.InvokeAsync(async () => await cut.Instance.SendMessageAsync("start"));
        await WaitUntilAsync(() => Session.GetMessagesSnapshot()[^1].Content == "streaming...");

        // Act: interject, then let the run die terminally.
        await cut.InvokeAsync(async () => await cut.Instance.SendMessageAsync("after the crash"));
        release.TrySetResult();
        await run;

        // Assert: the interject did not stay unanswered.
        await WaitUntilAsync(() => Session.GetMessagesSnapshot().Any(m => m.Content == "answer"));
        Assert.Contains(Session.GetMessagesSnapshot(),
            m => m.Role == ChatMessageRole.User && m.Content == "after the crash");
    }

    /// <summary>
    /// A conversation switch during a dying run must NOT re-arm the queue from the old run's
    /// finally: <c>HandleSessionChanged</c> dropped the flags because the queue belongs to the
    /// conversation it was typed in, and the old run's bubble is not the new conversation's to
    /// answer.
    /// </summary>
    [Fact]
    public async Task SendMessageAsync_InterjectThenSessionSwitch_RunDoesNotAnswerInNewSession()
    {
        CommonOptions.MaxRetries = 1;
        var release = new TaskCompletionSource();
        var runs = 0;
        SetupTurnScripts(
            (_, ct) =>
            {
                Interlocked.Increment(ref runs);
                return FailAfterReleaseAsync(release, ct);
            },
            (_, ct) => StreamDeltasAsync([new ChatDelta { Content = "answer" }], ct));
        MockChatService.Setup(x => x.SaveSessionAsync()).Returns(Task.CompletedTask);
        SetupProcessStreamConsume();

        var cut = Render<AiChat>();
        var run = cut.InvokeAsync(async () => await cut.Instance.SendMessageAsync("start"));
        await WaitUntilAsync(() => Session.GetMessagesSnapshot()[^1].Content == "streaming...");

        await cut.InvokeAsync(async () => await cut.Instance.SendMessageAsync("belongs to the old chat"));

        // The user switched conversations while the run was still unwinding.
        var other = new ConversationSession { Id = "other-session-id", Mode = AppMode.Chat };
        MockChatService.Setup(x => x.Session).Returns(other);
        await cut.InvokeAsync(() => MockChatService.Raise(x => x.SessionChanged += null,
            new PropertyChangedEventArgs(nameof(ConversationSession))));

        release.TrySetResult();
        await run;

        // Assert: nothing started a run in the new conversation, and it stayed empty.
        Assert.Equal(1, runs);
        Assert.Empty(other.GetMessagesSnapshot());
    }

    /// <summary>
    /// The suggestion menu hands the dispatcher a bare name ("compress"), while a command typed
    /// by hand arrives as "/compress". Both spellings must reach the same case — the slash used to
    /// be part of the literal the dispatcher compared against, so renaming the command or fixing a
    /// typo (the old name was "compact") silently turned one of the two paths into a no-op.
    /// </summary>
    [Theory]
    [InlineData(BuiltInCommand.Compress)]
    [InlineData("/compress")]
    [InlineData("  /compress  ")]
    public async Task HandleCommandAsync_NormalisesBuiltInCommand(string command)
    {
        // Arrange - the compression stream never yields: only the CALL matters here.
        MockChatService
            .Setup(x => x.CompressSessionAsync(It.IsAny<ConversationSession>(), It.IsAny<CompletionsResult>(),
                It.IsAny<CancellationToken>()))
            .Returns(AsyncEnumerable.Empty<ChatDelta>);
        MockChatService.Setup(x => x.SaveSessionAsync()).Returns(Task.CompletedTask);
        SetupProcessStreamConsume();

        var cut = Render<AiChat>();

        // Act
        await cut.InvokeAsync(async () => await cut.Instance.HandleCommandAsync(command));

        // Assert
        MockChatService.Verify(x => x.CompressSessionAsync(It.IsAny<ConversationSession>(),
            It.IsAny<CompletionsResult>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// A disabled skill is refused with its OWN message: the user sees the skill in the settings
    /// tab, so "not found" would contradict what is on screen. Nothing is loaded and no message
    /// is sent to the model.
    /// </summary>
    [Fact]
    public async Task HandleCommandAsync_DisabledSkill_NotifiesDisabledAndSendsNothing()
    {
        // Arrange
        MockSkillService.Setup(x => x.IsSkillEnabled("my-skill")).Returns(false);
        var notificationService = Services.GetRequiredService<NotificationService>();
        var cut = Render<AiChat>();

        // Act
        await cut.InvokeAsync(async () => await cut.Instance.HandleCommandAsync($"{AiChatInput.SkillCommandPrefix}my-skill"));

        // Assert - the skill is never loaded and no turn is started
        MockSkillService.Verify(x => x.LoadSkillContentMarkDownAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Empty(Session.GetMessagesSnapshot());
        var notification = Assert.Single(notificationService.Messages);
        Assert.Equal(string.Format(SharedResource.CommandSkillDisabled, "my-skill"), notification.Summary);
    }

    /// <summary>
    /// Regression for the cached-cancelled-token bug: cancel during a run, then send a
    /// message. The old code used the run's _cts.Token for the UI scroll (ScrollToBottomAsync):
    /// after cancellation the token stayed cancelled (recreated only inside
    /// GetAiResponseAsync, which never ran), so SendMessageAsync threw
    /// OperationCanceledException between AddMessage and GetAiResponseAsync — the message
    /// appeared in the chat but was never sent to the agent and never saved to localStorage.
    /// </summary>
    [Fact]
    public async Task SendMessageAsync_AfterCancel_NewRunStartsAndSessionSaved()
    {
        // Arrange: run 1 streams until released (cancel target).
        var release = new TaskCompletionSource();
        var runCount = 0;
        // Local stream factory: does NOT touch the fixture's run counter that
        // SendMessageAsync_WhileStreaming_InterjectAddedWithoutNewRun asserts on.
        MockChatService
            .Setup(x => x.GetTurnCompletionsAsync(It.IsAny<ConversationSession>(), It.IsAny<VisualChatMessage?>(),
                It.IsAny<IReadOnlyList<Tool>?>(), It.IsAny<CompletionsResult>(), It.IsAny<CancellationToken>()))
            .Returns((ConversationSession _, VisualChatMessage? _, IReadOnlyList<Tool>? _, CompletionsResult capture, CancellationToken ct) =>
            {
                Interlocked.Increment(ref runCount);
                capture.Model = "test-model";
                return StreamUntilReleasedLocal(release, capture, ct);
            });
        var saveCount = 0;
        MockChatService.Setup(x => x.SaveSessionAsync())
            .Callback(() => Interlocked.Increment(ref saveCount))
            .Returns(Task.CompletedTask);
        SetupProcessStreamConsume();

        var cut = Render<AiChat>();

        var firstRun = cut.InvokeAsync(async () => await cut.Instance.SendMessageAsync("start"));
        await WaitUntilAsync(() => Session.GetMessagesSnapshot()[^1].Content == "streaming...");

        // Act 1: cancel (the same path as the Cancel button in AiChatInput).
        await cut.InvokeAsync(async () => await CancelRunAsync(cut.Instance));
        await WaitUntilAsync(() => Session.GetMessagesSnapshot().All(m => !m.IsStreaming));

        // Release the gate AFTER run 1 fully unwound: the second run reuses the same
        // stream factory, so an unreleased gate would block the new run forever.
        release.TrySetResult();
        await firstRun;

        // Act 2: a message after cancel must NOT throw on the cancelled scroll token.
        await cut.InvokeAsync(async () => await cut.Instance.SendMessageAsync("after cancel"));

        // Assert: a new run started, the message is in the session, the session was saved.
        Assert.Equal(2, runCount);
        Assert.Contains(Session.GetMessagesSnapshot(),
            m => m.Role == ChatMessageRole.User && m.Content == "after cancel");
        Assert.True(saveCount > 0);
    }

    /// <summary>
    /// Regression: the dispatcher started with <c>if (IsLoading) return;</c>, so EVERY slash command
    /// typed while a run streamed was swallowed without a trace (the input had already cleared the
    /// text). /compress now queues itself and drains when the run reaches its terminal state.
    /// </summary>
    [Fact]
    public async Task HandleCommandAsync_CompressWhileStreaming_QueuedUntilRunEnds()
    {
        var release = new TaskCompletionSource();
        SetupTurnScripts((_, ct) => StreamUntilReleasedLocal(release, new CompletionsResult(), ct));
        var compressions = 0;
        MockChatService.Setup(x => x.CompressSessionAsync(It.IsAny<ConversationSession>(),
                It.IsAny<CompletionsResult>(), It.IsAny<CancellationToken>()))
            .Callback(() => Interlocked.Increment(ref compressions))
            .Returns(AsyncEnumerable.Empty<ChatDelta>);
        MockChatService.Setup(x => x.SaveSessionAsync()).Returns(Task.CompletedTask);
        SetupProcessStreamConsume();
        var notifications = Services.GetRequiredService<NotificationService>();

        var cut = Render<AiChat>();
        var run = cut.InvokeAsync(async () => await cut.Instance.SendMessageAsync("start"));
        await WaitUntilAsync(() => Session.GetMessagesSnapshot()[^1].Content == "streaming...");

        // Act: the command arrives mid-stream.
        await cut.InvokeAsync(async () => await cut.Instance.HandleCommandAsync($"/{BuiltInCommand.Compress}"));

        // Assert: nothing ran yet, and the user was told why.
        Assert.Equal(0, compressions);
        Assert.Contains(notifications.Messages, m => m.Summary == SharedResource.CommandCompressQueued);

        release.TrySetResult();
        await run;

        // Once the run ended, exactly one compression ran - the queued request, not a residual flag.
        Assert.Equal(1, compressions);
    }

    /// <summary>
    /// A run that ends in a terminal ERROR must still honour the queued /compress: the request was
    /// made while the run streamed, and the failure of that run is no reason to drop it — and the
    /// flag must be cleared, not left armed to fire during some later run.
    /// </summary>
    [Fact]
    public async Task HandleCommandAsync_CompressQueuedDuringFailingRun_StillRuns()
    {
        var release = new TaskCompletionSource();
        CommonOptions.MaxRetries = 1;
        SetupTurnScripts((_, ct) => FailAfterReleaseAsync(release, ct));
        var compressions = 0;
        MockChatService.Setup(x => x.CompressSessionAsync(It.IsAny<ConversationSession>(),
                It.IsAny<CompletionsResult>(), It.IsAny<CancellationToken>()))
            .Callback(() => Interlocked.Increment(ref compressions))
            .Returns(AsyncEnumerable.Empty<ChatDelta>);
        MockChatService.Setup(x => x.SaveSessionAsync()).Returns(Task.CompletedTask);
        SetupProcessStreamConsume();

        var cut = Render<AiChat>();
        var run = cut.InvokeAsync(async () => await cut.Instance.SendMessageAsync("start"));
        await WaitUntilAsync(() => Session.GetMessagesSnapshot()[^1].Content == "streaming...");

        await cut.InvokeAsync(async () => await cut.Instance.HandleCommandAsync($"/{BuiltInCommand.Compress}"));
        Assert.Equal(0, compressions);

        // The run now dies: the queued request must still be served, exactly once.
        release.TrySetResult();
        await run;
        Assert.Equal(1, compressions);
    }

    private static async IAsyncEnumerable<ChatDelta> FailAfterReleaseAsync(
        TaskCompletionSource release, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        yield return new ChatDelta { Content = "streaming..." };
        await release.Task.WaitAsync(ct);
        throw new LlmApiException("transport died");
    }

    /// <summary>
    /// A skill command is a message, so during a run it rides the interject window: the skill text
    /// is appended to the session and picked up at the turn boundary - no new run is started, and
    /// the command is no longer swallowed by the dispatcher.
    /// </summary>
    [Fact]
    public async Task HandleCommandAsync_SkillWhileStreaming_InterjectsWithoutNewRun()
    {
        var release = new TaskCompletionSource();
        CommonOptions.MaxRetries = 1;
        SetupTurnScripts((_, ct) => StreamUntilReleasedLocal(release, new CompletionsResult(), ct));
        MockSkillService.Setup(x => x.LoadSkillContentMarkDownAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VsToolResult { Result = "do the thing" });
        MockChatService.Setup(x => x.SaveSessionAsync()).Returns(Task.CompletedTask);
        SetupProcessStreamConsume();

        var cut = Render<AiChat>();
        var run = cut.InvokeAsync(async () => await cut.Instance.SendMessageAsync("start"));
        await WaitUntilAsync(() => Session.GetMessagesSnapshot()[^1].Content == "streaming...");

        // Act
        await cut.InvokeAsync(async () => await cut.Instance.HandleCommandAsync(
            $"{AiChatInput.SkillCommandPrefix}my-skill"));

        var snapshot = Session.GetMessagesSnapshot();
        var interject = snapshot[^1];
        Assert.Equal(ChatMessageRole.User, interject.Role);
        Assert.Contains("do the thing", interject.Content);

        // The interject rides the open run: the skill text was appended to the session while the
        // first turn was still streaming, and the second turn of the SAME run answers it - no
        // second run was started.
        MockChatService.Verify(x => x.GetTurnCompletionsAsync(It.IsAny<ConversationSession>(),
            It.IsAny<VisualChatMessage?>(), It.IsAny<IReadOnlyList<Tool>?>(), It.IsAny<CompletionsResult>(),
            It.IsAny<CancellationToken>()), Times.Once);

        release.TrySetResult();
        await run;

        Assert.Equal(2, Session.GetMessagesSnapshot().Count(m => m.Role == ChatMessageRole.User));
    }

    /// <summary>
    /// A /compress while a compression is already in flight is refused with a notification: two
    /// passes would rewrite the history from two snapshots. The command must neither start a
    /// second compression nor leave a queued flag behind for the next run to trip over.
    /// </summary>
    [Fact]
    public async Task HandleCommandAsync_CompressWhileCompressing_NotifiesAndStartsNoSecondCompression()
    {
        var release = new TaskCompletionSource();
        MockChatService.Setup(x => x.CompressSessionAsync(It.IsAny<ConversationSession>(),
                It.IsAny<CompletionsResult>(), It.IsAny<CancellationToken>()))
            .Returns(AsyncEnumerable.Empty<ChatDelta>);
        MockChatService.Setup(x => x.SaveSessionAsync()).Returns(Task.CompletedTask);
        MockChatService.Setup(x => x.ProcessStreamAsync(
                It.IsAny<VisualChatMessage>(),
                It.IsAny<IAsyncEnumerable<ChatDelta>>(),
                It.IsAny<Action<List<ToolCall>>>(),
                It.IsAny<Action?>(),
                It.IsAny<CompletionsResult>(),
                It.IsAny<CancellationToken>()))
            .Returns(release.Task);
        var notifications = Services.GetRequiredService<NotificationService>();

        var cut = Render<AiChat>();
        var compressRun = cut.InvokeAsync(async () => await cut.Instance.HandleCommandAsync(BuiltInCommand.Compress));
        await WaitUntilAsync(() => Session.GetMessageCount() >= 1);

        // Act
        await cut.InvokeAsync(async () => await cut.Instance.HandleCommandAsync($"/{BuiltInCommand.Compress}"));

        Assert.Contains(notifications.Messages, m => m.Summary == SharedResource.CommandCompressAlreadyRunning);
        MockChatService.Verify(x => x.CompressSessionAsync(It.IsAny<ConversationSession>(),
            It.IsAny<CompletionsResult>(), It.IsAny<CancellationToken>()), Times.Once);

        release.TrySetResult();
        await compressRun;

        // No flag was left behind: the refusal neither ran nor queued a second compression, so a
        // following run drains nothing.
        Assert.DoesNotContain(notifications.Messages, m => m.Summary == SharedResource.CommandCompressQueued);
        SetupTurnScripts();
        await cut.InvokeAsync(async () => await cut.Instance.SendMessageAsync("next"));
        MockChatService.Verify(x => x.CompressSessionAsync(It.IsAny<ConversationSession>(),
            It.IsAny<CompletionsResult>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ShouldNotSendMessage_WhenContentIsEmpty()
    {
        // Arrange
        var cut = Render<AiChat>();

        // Act
        await cut.InvokeAsync(async () => await cut.Instance.SendMessageAsync(""));

        // Assert
        Assert.Empty(Session.GetMessagesSnapshot());
    }

    [Fact]
    public async Task ShouldNotSendMessage_WhenContentIsWhitespace()
    {
        // Arrange
        var cut = Render<AiChat>();

        // Act
        await cut.InvokeAsync(async () => await cut.Instance.SendMessageAsync("   "));

        // Assert
        Assert.Empty(Session.GetMessagesSnapshot());
    }
}
