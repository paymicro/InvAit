namespace UIBlazor.Tests.Components;

/// <summary>
/// The transcript's copy of an ERROR: every entry logged through <see cref="UiErrorLogger"/> is
/// duplicated as a technical note, because the notification that reported it is gone after a few
/// seconds while the note stays.
/// </summary>
public class AiChatErrorNoteTests : AiChatTestsBase
{
    /// <summary>An error note needs a transcript to sit in: an empty session shows the picker.</summary>
    private void SeedSession() => Session.AddMessage(VisualChatMessage.CreateUser("hi"));

    [Fact]
    public void Error_IsDuplicatedAsErrorNote()
    {
        // Arrange
        SeedSession();
        var cut = Render<AiChat>();

        // Act
        cut.InvokeAsync(() => ErrorLogger.LogError("HTTP transport", "Stream failed"));

        // Assert: one note, marked as an ERROR note, carrying source and message.
        var note = Assert.Single(Session.GetMessagesSnapshot(), m => m.IsTechnical);
        Assert.Equal(TechnicalNoteKind.Error, note.NoteKind);
        Assert.Equal("HTTP transport: Stream failed", note.Content);
    }

    [Fact]
    public void Warning_IsNotDuplicated()
    {
        // Arrange: a warning is a hint, not a failure - the transcript would fill with them.
        SeedSession();
        var cut = Render<AiChat>();

        // Act
        cut.InvokeAsync(() => ErrorLogger.LogWarning("Approval", "Approval required"));

        // Assert
        Assert.DoesNotContain(Session.GetMessagesSnapshot(), m => m.IsTechnical);
    }

    [Fact]
    public void EmptySession_NoNote_SoThePickerSurvives()
    {
        // Arrange: no messages yet - the transcript shows the recent-sessions picker, and a lone
        // divider row would replace it.
        var cut = Render<AiChat>();

        // Act
        cut.InvokeAsync(() => ErrorLogger.LogError("VsBridge", "Request failed"));

        // Assert
        Assert.Equal(0, Session.GetMessageCount());
    }

    [Fact]
    public void IdenticalError_IsCollapsedIntoOneLine()
    {
        // Arrange: a retry storm repeats the same failure.
        SeedSession();
        var cut = Render<AiChat>();

        // Act
        cut.InvokeAsync(() =>
        {
            ErrorLogger.LogError("HTTP transport", "Stream failed");
            ErrorLogger.LogError("HTTP transport", "Stream failed");
        });

        // Assert: one note, one line - the row did not grow.
        var note = Assert.Single(Session.GetMessagesSnapshot(), m => m.IsTechnical);
        Assert.Equal("HTTP transport: Stream failed", note.Content);
    }

    [Fact]
    public void DifferentErrors_AreAppendedInsideTheSameNote()
    {
        // Arrange: two different failures in a row are two facts - collapsing them would lose one.
        SeedSession();
        var cut = Render<AiChat>();

        // Act
        cut.InvokeAsync(() =>
        {
            ErrorLogger.LogError("HTTP transport", "Stream failed");
            ErrorLogger.LogError("Tools", "Tool batch failed");
        });

        // Assert: still ONE note, both lines inside it.
        var note = Assert.Single(Session.GetMessagesSnapshot(), m => m.IsTechnical);
        Assert.Equal("HTTP transport: Stream failed\nTools: Tool batch failed", note.Content);
    }

    [Fact]
    public void ErrorNote_IsNeverSentToTheModel()
    {
        // Arrange
        SeedSession();
        var cut = Render<AiChat>();

        // Act
        cut.InvokeAsync(() => ErrorLogger.LogError("HTTP transport", "Stream failed"));

        // Assert: a note is a trace, not context.
        var note = Assert.Single(Session.GetMessagesSnapshot(), m => m.IsTechnical);
        var wireContents = Session.BuildWire("sys").Messages.Select(m => m.Content ?? string.Empty).ToList();
        Assert.DoesNotContain(note.Content, wireContents);
    }

    [Fact]
    public void ErrorNote_GoesBeforeTheBubbleOfTheFailingTurn()
    {
        // Arrange: the run leaves its bubble in the session; the note explains it from above.
        CommonOptions.MaxRetries = 1;
        SetupFailingStream(postStreamContentSnapshots: null, failureMessage: "boom");

        var cut = Render<AiChat>();

        // Act
        cut.InvokeAsync(async () => await cut.Instance.SendMessageAsync("hi"));

        // Assert: user + note + bubble with the error text.
        var messages = Session.GetMessagesSnapshot();
        Assert.Equal(3, messages.Count);
        Assert.True(messages[1].IsTechnical);
        Assert.Equal(TechnicalNoteKind.Error, messages[1].NoteKind);
        Assert.Contains("boom", messages[1].Content);
        Assert.Contains("Error:", messages[2].Content);
    }

    /// <summary>
    /// Outside a run the transcript is complete: a note about an unrelated failure belongs at its
    /// END, not in front of the last turn it has nothing to do with.
    /// </summary>
    [Fact]
    public void ErrorNote_OutsideARun_GoesToTheEndOfTheTranscript()
    {
        // Arrange: a completed assistant turn is the last message.
        SeedSession();
        Session.AddMessage(new VisualChatMessage { Role = ChatMessageRole.Assistant, Content = "done" });
        var cut = Render<AiChat>();

        // Act
        cut.InvokeAsync(() => ErrorLogger.LogError("SessionStore", "Failed to save session"));

        // Assert
        var messages = Session.GetMessagesSnapshot();
        Assert.Equal(3, messages.Count);
        Assert.True(messages[2].IsTechnical);
        Assert.Equal("done", messages[1].Content);
    }

    [Fact]
    public async Task RetryLine_JoinsTheErrorNoteOfTheSameFailure()
    {
        // Arrange: a retryable failure - the notification logs the error, then the retry line is
        // written. Both describe ONE failure, so they share one row instead of two.
        CommonOptions.MaxRetries = 2;
        MockChatService.Setup(x => x.SaveSessionAsync()).Returns(Task.CompletedTask);
        SetupTurnScripts((_, ct) => ThrowLlmAsync(new LlmApiException("Request timed out after 100s"), ct));
        SetupProcessStreamConsume();

        var cut = Render<AiChat>();

        // Act
        await cut.InvokeAsync(async () => await cut.Instance.SendMessageAsync("hi"));

        // Assert: ONE note carries the whole story of the two attempts - both error lines and the
        // retry line between them - instead of a row per event.
        var note = Assert.Single(Session.GetMessagesSnapshot(), m => m.IsTechnical);
        Assert.Equal(TechnicalNoteKind.Error, note.NoteKind);
        var lines = note.Content.Split('\n');
        Assert.Equal(3, lines.Length);
        Assert.Contains("Request timed out after 100s", lines[0]);
        Assert.Contains(string.Format(SharedResource.RetryNoteFormat, 1, 2, ClockText.Format(2_000)), lines[1]);
        Assert.Contains("Request timed out after 100s", lines[2]);
    }
}
