namespace UIBlazor.Tests.Components;

/// <summary>
/// Tests for <see cref="MessageContent"/>
/// </summary>
public class MessageContentTests : BunitContext
{
    private readonly Mock<IToolManager> _mockToolManager;

    public MessageContentTests()
    {
        _mockToolManager = new Mock<IToolManager>();
        Services.AddSingleton(_mockToolManager.Object);
        Services.AddRadzenComponents();
        JSInterop.SetupVoid("Radzen.preventArrows", _ => true);

        // Stub MarkdownBlock to avoid JS interop for markdown rendering
        ComponentFactories.AddStub<MarkdownBlock>(parameters => builder =>
        {
            var content = parameters.Get(p => p.Content);
            var streaming = parameters.Get(p => p.IsStreaming);
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "class", "markdown-block-stub");
            builder.AddAttribute(2, "data-streaming", streaming ? "true" : "false");
            builder.AddContent(3, content ?? string.Empty);
            builder.CloseElement();
        });

        // Stub Details but keep child content visible
        ComponentFactories.AddStub<Details>(parameters => builder =>
        {
            var text = parameters.Get(p => p.Text);
            var icon = parameters.Get(p => p.Icon);
            var childContent = parameters.Get(p => p.ChildContent);
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "class", "details-stub");
            builder.AddAttribute(2, "data-icon", icon);
            builder.AddContent(3, text ?? string.Empty);
            if (childContent is not null)
            {
                builder.AddContent(4, childContent);
            }
            builder.CloseElement();
        });

        // Stub ToolCallBlock with a button that triggers OnApproval
        ComponentFactories.AddStub<ToolCallBlock>(parameters => builder =>
        {
            var toolCall = parameters.Get(p => p.ToolCall);
            var onApproval = parameters.Get(p => p.OnApproval);
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "class", "toolcall-block-stub");
            builder.AddAttribute(2, "data-toolcall-id", toolCall?.Id);
            builder.OpenElement(3, "button");
            builder.AddAttribute(4, "class", "stub-approve");
            builder.AddAttribute(5, "onclick",
                EventCallback.Factory.Create(this, () => onApproval.InvokeAsync((toolCall!.Id, true))));
            builder.AddContent(6, "approve");
            builder.CloseElement();
            builder.OpenElement(7, "button");
            builder.AddAttribute(8, "class", "stub-reject");
            builder.AddAttribute(9, "onclick",
                EventCallback.Factory.Create(this, () => onApproval.InvokeAsync((toolCall!.Id, false))));
            builder.AddContent(10, "reject");
            builder.CloseElement();
            builder.CloseElement();
        });
    }

    private static VisualChatMessage CreateUserMessage(string content = "Hello")
    {
        return new VisualChatMessage { Role = ChatMessageRole.User, Content = content };
    }

    private static VisualChatMessage CreateAssistantMessage(
        string content = "",
        string? reasoning = null,
        List<ToolCall>? toolCalls = null)
    {
        return new VisualChatMessage
        {
            Role = ChatMessageRole.Assistant,
            Content = content,
            ReasoningContent = reasoning ?? string.Empty,
            ToolCalls = toolCalls
        };
    }

    #region User / Non-Assistant Messages

    [Fact]
    public void UserMessage_RendersSingleMarkdownBlock_WithFullContent()
    {
        // Arrange
        var message = CreateUserMessage("User question text");

        // Act
        var cut = Render<MessageContent>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert - single stub containing message content
        var blocks = cut.FindAll(".markdown-block-stub");
        Assert.Single(blocks);
        Assert.Contains("User question text", blocks[0].TextContent);
    }

    [Theory]
    [InlineData(ChatMessageRole.User)]
    [InlineData(ChatMessageRole.System)]
    [InlineData(ChatMessageRole.Tool)]
    public void NonAssistantRole_RendersPlainMarkdown(string role)
    {
        // Arrange
        var message = new VisualChatMessage { Role = role, Content = $"content of {role}" };

        // Act
        var cut = Render<MessageContent>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert - no reasoning details, no tool call blocks
        Assert.Single(cut.FindAll(".markdown-block-stub"));
        Assert.Empty(cut.FindAll(".details-stub"));
        Assert.Empty(cut.FindAll(".toolcall-block-stub"));
    }

    [Fact]
    public void Render_UserMessageWithImages_ShowsThumbnails()
    {
        // Arrange
        var message = CreateUserMessage("hello");
        message.Images =
        [
            new ChatImage("image/png",
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==",
                "shot.png")
        ];

        // Act
        var cut = Render<MessageContent>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert - миниатюра под текстом: img с классом и data-URL источником
        var img = cut.Find(".chat-user-image");
        Assert.NotNull(img);
        Assert.StartsWith("data:image/png;base64,", img.GetAttribute("src"));
        Assert.Equal("shot.png", img.GetAttribute("alt"));
        Assert.Single(cut.FindAll(".chat-user-images"));
    }

    /// <summary>
    /// Старые сессии приходят с Images == null или пустым списком — пузырь не должен
    /// получать пустой контейнер под миниатюры.
    /// </summary>
    [Fact]
    public void Render_UserMessageWithoutImages_NoThumbnails()
    {
        // Arrange - null (старая сессия) и пустой список
        var nullImages = CreateUserMessage("hello");
        var emptyImages = CreateUserMessage("hello");
        emptyImages.Images = [];

        // Act
        var cutNull = Render<MessageContent>(parameters => parameters
            .Add(p => p.Message, nullImages));
        var cutEmpty = Render<MessageContent>(parameters => parameters
            .Add(p => p.Message, emptyImages));

        // Assert
        Assert.Empty(cutNull.FindAll(".chat-user-image"));
        Assert.Empty(cutNull.FindAll(".chat-user-images"));
        Assert.Empty(cutEmpty.FindAll(".chat-user-image"));
        Assert.Empty(cutEmpty.FindAll(".chat-user-images"));
    }

    #endregion

    #region Reasoning Tests

    [Fact]
    public void AssistantWithoutReasoning_DoesNotRenderReasoningDetails()
    {
        // Arrange
        var message = CreateAssistantMessage(content: "Answer");

        // Act
        var cut = Render<MessageContent>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        Assert.Throws<ElementNotFoundException>(() => cut.Find(".details-stub"));
    }

    [Fact]
    public void AssistantWithReasoning_RendersReasoningDetails_WithThinkingHeader()
    {
        // Arrange
        var message = CreateAssistantMessage(reasoning: "Deep thought process");

        // Act
        var cut = Render<MessageContent>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var details = cut.Find(".details-stub");
        Assert.Contains(SharedResource.Thinking, details.TextContent);
        Assert.Equal("fa-solid fa-lightbulb", details.GetAttribute("data-icon"));
        var innerBlock = details.QuerySelector(".markdown-block-stub");
        Assert.NotNull(innerBlock);
        Assert.Contains("Deep thought process", innerBlock.TextContent);
    }

    [Fact]
    public void AssistantWithLongReasoning_ShowsSecondsInHeader()
    {
        // Arrange - reasoning > 100 ms must include seconds
        var message = CreateAssistantMessage(reasoning: "Slow reasoning");
        message.Timings = new MessageTimings { Reasoning = TimeSpan.FromMilliseconds(2500) };

        // Act
        var cut = Render<MessageContent>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var details = cut.Find(".details-stub");
        Assert.Contains("2.5 sec", details.TextContent);
        Assert.Contains(SharedResource.Thinking, details.TextContent);
    }

    [Fact]
    public void AssistantWithShortReasoningTiming_ShowsPlainHeader()
    {
        // Arrange - reasoning <= 100 ms must NOT include seconds
        var message = CreateAssistantMessage(reasoning: "Quick reasoning");
        message.Timings = new MessageTimings { Reasoning = TimeSpan.FromMilliseconds(50) };

        // Act
        var cut = Render<MessageContent>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var details = cut.Find(".details-stub");
        Assert.DoesNotContain("sec", details.TextContent);
    }

    #endregion

    #region Content rendering

    /// <summary>
    /// The message text is rendered ONCE, straight from Content. A compression summary and a
    /// restored/edited message used to render NOTHING (an empty bubble) because the renderer read
    /// the segment list only.
    /// </summary>
    [Fact]
    public void AssistantContent_RendersAsSingleMarkdownBlock()
    {
        // Arrange
        var message = CreateAssistantMessage(content: "## Goal\n- fix compression");

        // Act
        var cut = Render<MessageContent>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var block = Assert.Single(cut.FindAll(".markdown-block-stub"));
        Assert.Contains("fix compression", block.TextContent);
    }

    [Fact]
    public void AssistantWithEmptyContent_RendersNoMarkdownBlock()
    {
        // Arrange
        var message = CreateAssistantMessage(content: string.Empty);

        // Act
        var cut = Render<MessageContent>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        Assert.Empty(cut.FindAll(".markdown-block-stub"));
    }

    [Fact]
    public void StreamingMessage_MarksItsMarkdownBlockStreaming()
    {
        // Arrange
        var message = CreateAssistantMessage(content: "still streaming");
        message.IsStreaming = true;

        // Act
        var cut = Render<MessageContent>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var block = Assert.Single(cut.FindAll(".markdown-block-stub"));
        Assert.Equal("true", block.GetAttribute("data-streaming"));
    }

    [Fact]
    public void FinishedMessage_IsNotMarkedStreaming()
    {
        // Arrange
        var message = CreateAssistantMessage(content: "done");
        message.IsStreaming = false;

        // Act
        var cut = Render<MessageContent>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        Assert.All(cut.FindAll(".markdown-block-stub"),
            e => Assert.Equal("false", e.GetAttribute("data-streaming")));
    }

    #endregion

    #region Plan marker

    /// <summary>
    /// The plan is ordinary markdown; the marker is a UI signal, not prose. It must not reach the
    /// rendered text, otherwise the user reads a tag the model was told to write.
    /// </summary>
    [Fact]
    public void PlanMarker_IsStrippedFromRenderedContent()
    {
        // Arrange
        var message = CreateAssistantMessage(content: "1. Step one\n2. Step two\n\n<implementPlan />");

        // Act
        var cut = Render<MessageContent>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var block = Assert.Single(cut.FindAll(".markdown-block-stub"));
        Assert.Contains("Step one", block.TextContent);
        Assert.DoesNotContain("implementPlan", block.TextContent);
    }

    /// <summary>
    /// A marker cut by the chunk boundary must not flash as text while the answer streams. The
    /// same half-written text IS what the model sent once the stream is over, so then it is shown.
    /// </summary>
    [Fact]
    public void IncompletePlanMarker_IsDroppedOnlyWhileStreaming()
    {
        // Arrange
        var streaming = CreateAssistantMessage(content: "1. Step one\n\n<implement");
        streaming.IsStreaming = true;
        var finished = CreateAssistantMessage(content: "1. Step one\n\n<implement");

        // Act
        var streamingCut = Render<MessageContent>(parameters => parameters
            .Add(p => p.Message, streaming));
        var finishedCut = Render<MessageContent>(parameters => parameters
            .Add(p => p.Message, finished));

        // Assert
        Assert.DoesNotContain("implement", streamingCut.Find(".markdown-block-stub").TextContent);
        Assert.Contains("implement", finishedCut.Find(".markdown-block-stub").TextContent);
    }

    #endregion

    #region Tool Calls Tests

    [Fact]
    public void AssistantToolCalls_RenderToolCallBlocks()
    {
        // Arrange
        var toolCall1 = new ToolCall { Id = "call-1" };
        var toolCall2 = new ToolCall { Id = "call-2" };
        var message = CreateAssistantMessage(toolCalls: [toolCall1, toolCall2]);

        // Act
        var cut = Render<MessageContent>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var blocks = cut.FindAll(".toolcall-block-stub");
        Assert.Equal(2, blocks.Count);
        Assert.Equal("call-1", blocks[0].GetAttribute("data-toolcall-id"));
        Assert.Equal("call-2", blocks[1].GetAttribute("data-toolcall-id"));
    }

    [Fact]
    public void NoToolCalls_DoesNotRenderToolCallBlocks()
    {
        // Arrange
        var message = CreateAssistantMessage(content: "plain answer", toolCalls: null);

        // Act
        var cut = Render<MessageContent>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        Assert.Empty(cut.FindAll(".toolcall-block-stub"));
    }

    #endregion

    #region Approval Callback Tests

    [Fact]
    public async Task ToolApproval_PassesMessageId_ToolCallIdAndApprovedFlag()
    {
        // Arrange
        var message = CreateAssistantMessage(toolCalls: [new ToolCall { Id = "call-42" }]);
        var received = default((string MessageId, string ToolCallId, bool Approved));

        var cut = Render<MessageContent>(parameters => parameters
            .Add(p => p.Message, message)
            .Add(p => p.OnToolApproval, EventCallback.Factory.Create<(string, string, bool)>(
                this, args => received = args)));

        // Act
        await cut.InvokeAsync(() => cut.Find(".stub-approve").Click());

        // Assert
        Assert.Equal((message.Id, "call-42", true), received);
    }

    [Fact]
    public async Task ToolRejection_PassesApprovedFalse()
    {
        // Arrange
        var message = CreateAssistantMessage(toolCalls: [new ToolCall { Id = "call-7" }]);
        var received = default((string MessageId, string ToolCallId, bool Approved));

        var cut = Render<MessageContent>(parameters => parameters
            .Add(p => p.Message, message)
            .Add(p => p.OnToolApproval, EventCallback.Factory.Create<(string, string, bool)>(
                this, args => received = args)));

        // Act
        await cut.InvokeAsync(() => cut.Find(".stub-reject").Click());

        // Assert
        Assert.Equal((message.Id, "call-7", false), received);
    }

    #endregion
}
