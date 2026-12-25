namespace UIBlazor.Tests.Components;

/// <summary>
/// Tests for <see cref="ChatMessageView"/>
/// </summary>
public class ChatMessageViewTests : BunitContext
{
    private readonly Mock<ICommonSettingsProvider> _mockCommonSettings;
    private readonly CommonOptions _commonOptions;

    public ChatMessageViewTests()
    {
        _mockCommonSettings = new Mock<ICommonSettingsProvider>();
        _commonOptions = new CommonOptions
        {
            ShowMessageTimings = false
        };

        _mockCommonSettings.Setup(x => x.Current).Returns(_commonOptions);

        Services.AddSingleton(_mockCommonSettings.Object);
        Services.AddRadzenComponents();
        JSInterop.SetupVoid("Radzen.preventArrows", _ => true);

        // Stub for MessageContent component
        ComponentFactories.AddStub<MessageContent>(parameters => builder =>
        {
            var message = parameters.Get(p => p.Message);
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "class", "message-content-stub");
            builder.AddContent(2, message?.Content ?? "No content");
            builder.CloseElement();
        });

        // Stub for MarkdownBlock component
        ComponentFactories.AddStub<MarkdownBlock>(parameters => builder =>
        {
            var content = parameters.Get(p => p.Content);
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "class", "markdown-block-stub");
            builder.AddContent(2, content ?? "No markdown");
            builder.CloseElement();
        });
    }

    private static VisualChatMessage CreateMessage(string role = ChatMessageRole.User, string content = "Test message")
    {
        return new VisualChatMessage
        {
            Role = role,
            Content = content,
            Timestamp = new DateTime(2024, 1, 15, 10, 30, 0)
        };
    }

    #region Rendering Tests

    [Fact]
    public void ShouldRenderMessage_WithCorrectRoleClass()
    {
        // Arrange
        var message = CreateMessage(ChatMessageRole.User);

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var messageDiv = cut.Find(".rz-chat-message");
        Assert.Contains("rz-chat-message-user", messageDiv.ClassList);
    }

    [Fact]
    public void ShouldRenderMessage_WithAssistantRoleClass()
    {
        // Arrange
        var message = CreateMessage(ChatMessageRole.Assistant);

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var messageDiv = cut.Find(".rz-chat-message");
        Assert.Contains("rz-chat-message-assistant", messageDiv.ClassList);
    }

    [Fact]
    public void ShouldRenderMessage_WithToolRoleClass()
    {
        // Arrange
        var message = CreateMessage(ChatMessageRole.Tool);

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var messageDiv = cut.Find(".rz-chat-message");
        Assert.Contains("rz-chat-message-tool", messageDiv.ClassList);
    }

    [Fact]
    public void ShouldRenderUserAvatar_WithText()
    {
        // Arrange
        var message = CreateMessage(ChatMessageRole.User);

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message)
            .Add(p => p.UserAvatarText, "JD"));

        // Assert
        var avatarInitials = cut.Find(".rz-chat-avatar-initials");
        Assert.Contains("JD", avatarInitials.TextContent);
    }

    [Fact]
    public void ShouldRenderTimestamp()
    {
        // Arrange
        var message = CreateMessage();
        message.Timestamp = new DateTime(2024, 1, 15, 14, 45, 30);

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var timeDiv = cut.Find(".rz-chat-message-time");
        Assert.Contains("14:45", timeDiv.TextContent);
    }

    [Fact]
    public void ShouldRenderModel_WhenPresent()
    {
        // Arrange
        var message = CreateMessage(ChatMessageRole.Assistant);
        message.Model = "gpt-4";

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var timeDivs = cut.FindAll(".rz-chat-message-time");
        Assert.Contains(timeDivs, d => d.TextContent.Contains("gpt-4"));
    }

    [Fact]
    public void ShouldNotRenderModel_WhenNull()
    {
        // Arrange
        var message = CreateMessage(ChatMessageRole.Assistant);
        message.Model = null;

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert - only one time div (timestamp)
        var timeDivs = cut.FindAll(".rz-chat-message-time");
        Assert.Single(timeDivs);
    }

    #endregion

    #region Message Actions Tests

    [Fact]
    public void ShouldRenderEditButton()
    {
        // Arrange
        var message = CreateMessage();

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var buttons = cut.FindAll("button");
        var editButton = buttons.FirstOrDefault(b => b.InnerHtml.Contains("edit"));
        Assert.NotNull(editButton);
    }

    [Fact]
    public void ShouldRenderDeleteButton()
    {
        // Arrange
        var message = CreateMessage();

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var buttons = cut.FindAll("button");
        var deleteButton = buttons.FirstOrDefault(b => b.InnerHtml.Contains("delete"));
        Assert.NotNull(deleteButton);
    }

    [Fact]
    public void ShouldRenderRegenerateButton_ForAssistantAndIsLast()
    {
        // Arrange
        var message = CreateMessage(ChatMessageRole.Assistant);

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message)
            .Add(p => p.IsLast, true)
            .Add(p => p.IsLoading, false));

        // Assert
        var buttons = cut.FindAll("button");
        var regenerateButton = buttons.FirstOrDefault(b => b.InnerHtml.Contains("refresh"));
        Assert.NotNull(regenerateButton);
    }

    [Fact]
    public void ShouldNotRenderRegenerateButton_ForUserMessage()
    {
        // Arrange
        var message = CreateMessage(ChatMessageRole.User);

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message)
            .Add(p => p.IsLast, true));

        // Assert
        var buttons = cut.FindAll("button");
        var regenerateButton = buttons.FirstOrDefault(b => b.InnerHtml.Contains("refresh"));
        Assert.Null(regenerateButton);
    }

    [Fact]
    public void ShouldNotRenderRegenerateButton_WhenNotLast()
    {
        // Arrange
        var message = CreateMessage(ChatMessageRole.Assistant);

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message)
            .Add(p => p.IsLast, false));

        // Assert
        var buttons = cut.FindAll("button");
        var regenerateButton = buttons.FirstOrDefault(b => b.InnerHtml.Contains("refresh"));
        Assert.Null(regenerateButton);
    }

    [Fact]
    public void ShouldNotRenderRegenerateButton_WhenLoading()
    {
        // Arrange
        var message = CreateMessage(ChatMessageRole.Assistant);

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message)
            .Add(p => p.IsLast, true)
            .Add(p => p.IsLoading, true));

        // Assert
        var buttons = cut.FindAll("button");
        var regenerateButton = buttons.FirstOrDefault(b => b.InnerHtml.Contains("refresh"));
        Assert.Null(regenerateButton);
    }

    [Fact]
    public void ShouldNotRenderActions_WhenEditing()
    {
        // Arrange
        var message = CreateMessage();
        message.IsEditing = true;

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        Assert.Throws<ElementNotFoundException>(() => cut.Find(".rz-chat-message-actions"));
    }

    #endregion

    #region Editing Tests

    [Fact]
    public void ShouldRenderTextArea_WhenEditing()
    {
        // Arrange
        var message = CreateMessage();
        message.IsEditing = true;
        message.TempContent = "Edit content";

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var textArea = cut.FindComponent<RadzenTextArea>();
        Assert.NotNull(textArea);
    }

    [Fact]
    public void ShouldRenderSaveAndCancelButtons_WhenEditing()
    {
        // Arrange
        var message = CreateMessage();
        message.IsEditing = true;

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var buttons = cut.FindAll("button");
        var cancelButton = buttons.FirstOrDefault(b => b.InnerHtml.Contains("close"));
        var saveButton = buttons.FirstOrDefault(b => b.InnerHtml.Contains("check"));
        Assert.NotNull(cancelButton);
        Assert.NotNull(saveButton);
    }

    [Fact]
    public void ShouldHideContentWrapper_WhenEditing()
    {
        // Arrange
        var message = CreateMessage();
        message.IsEditing = true;

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var contentWrapper = cut.Find(".message-content-wrapper");
        var visibility = contentWrapper.GetAttribute("style");
        Assert.Contains("visibility: hidden", visibility);
    }

    [Fact]
    public async Task OnEditButton_Click_InvokesCallback()
    {
        // Arrange
        var message = CreateMessage();
        var callbackInvoked = false;
        VisualChatMessage? callbackMessage = null;

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message)
            .Add(p => p.OnEdit, EventCallback.Factory.Create<VisualChatMessage>(this, msg =>
            {
                callbackInvoked = true;
                callbackMessage = msg;
            })));

        var buttons = cut.FindAll("button");
        var editButton = buttons.First(b => b.InnerHtml.Contains("edit"));
        await cut.InvokeAsync(() => editButton.Click());

        // Assert
        Assert.True(callbackInvoked);
        Assert.Equal(message, callbackMessage);
    }

    [Fact]
    public async Task OnSaveEdit_Click_InvokesCallback()
    {
        // Arrange
        var message = CreateMessage();
        message.IsEditing = true;
        var callbackInvoked = false;

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message)
            .Add(p => p.OnSaveEdit, EventCallback.Factory.Create<VisualChatMessage>(this, msg => callbackInvoked = true)));

        var buttons = cut.FindAll("button");
        var saveButton = buttons.First(b => b.InnerHtml.Contains("check"));
        await cut.InvokeAsync(() => saveButton.Click());

        // Assert
        Assert.True(callbackInvoked);
    }

    [Fact]
    public async Task OnCancelEdit_Click_InvokesCallback()
    {
        // Arrange
        var message = CreateMessage();
        message.IsEditing = true;
        var callbackInvoked = false;

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message)
            .Add(p => p.OnCancelEdit, EventCallback.Factory.Create<VisualChatMessage>(this, msg => callbackInvoked = true)));

        var buttons = cut.FindAll("button");
        var cancelButton = buttons.First(b => b.InnerHtml.Contains("close"));
        await cut.InvokeAsync(() => cancelButton.Click());

        // Assert
        Assert.True(callbackInvoked);
    }

    #endregion

    #region Streaming Tests

    [Fact]
    public void ShouldRenderStreamingIcon_WhenStreaming()
    {
        // Arrange
        var message = CreateMessage();
        message.IsStreaming = true;

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var streamingIcon = cut.Find(".rz-chat-message-streaming-icon");
        Assert.NotNull(streamingIcon);
    }

    [Fact]
    public void ShouldNotRenderStreamingIcon_WhenNotStreaming()
    {
        // Arrange
        var message = CreateMessage();
        message.IsStreaming = false;

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        Assert.Throws<ElementNotFoundException>(() => cut.Find(".rz-chat-message-streaming-icon"));
    }

    [Fact]
    public void ShouldRenderFirstTokenWaitBadge_ForEmptyStreamingBubble()
    {
        // The bubble exists from the moment the request goes out, and until the provider's first
        // byte the wait badge is the only feedback that the run is alive.
        var message = VisualChatMessage.CreateStreaming();

        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        Assert.NotEmpty(cut.FindAll(".first-token-wait-badge"));
        // The dots and the badge share ONE row: the container is a grid, so a second child would
        // be pushed onto its own line.
        var row = cut.Find(".rz-chat-message-streaming-row");
        Assert.NotNull(row);
        Assert.NotEmpty(row.QuerySelectorAll(".rz-chat-message-streaming-icon"));
    }

    [Fact]
    public void ShouldNotRenderFirstTokenWaitBadge_OnceContentArrived()
    {
        var message = VisualChatMessage.CreateStreaming("Hello");

        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        Assert.Empty(cut.FindAll(".first-token-wait-badge"));
        // The dots stay: the turn is still streaming.
        Assert.NotEmpty(cut.FindAll(".rz-chat-message-streaming-icon"));
    }

    #endregion

    #region Retry Tests

    [Fact]
    public void ShouldRenderRetryCountdown_WhenRetrying()
    {
        // Arrange
        var message = CreateMessage(ChatMessageRole.Assistant);
        message.RetryCountdown = 5;
        message.RetryAttempt = 2;
        message.MaxRetryAttempts = 3;

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var retryDiv = cut.Find(".retry-countdown");
        Assert.NotNull(retryDiv);
        // m:ss, the same clock the tool timeout badge uses (ClockText) - a bare "5" would pass
        // with the old seconds-only rendering too, so the format itself is asserted.
        Assert.Contains("0:05", retryDiv.TextContent);
        Assert.Contains("2 / 3", retryDiv.TextContent);
    }

    [Fact]
    public void ShouldNotRenderRetryCountdown_WhenNotRetrying()
    {
        // Arrange
        var message = CreateMessage(ChatMessageRole.Assistant);
        message.RetryCountdown = 0;

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        Assert.Throws<ElementNotFoundException>(() => cut.Find(".retry-countdown"));
    }

    #endregion

    #region Show More Tests

    [Fact]
    public void ShouldRenderShowMoreButton_WhenNotExpandedAndNotStreaming()
    {
        // Arrange
        var message = CreateMessage();
        message.IsExpanded = false;
        message.IsStreaming = false;
        message.IsEditing = false;

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var showMoreButton = cut.Find(".show-more-button");
        Assert.NotNull(showMoreButton);
        Assert.Contains(SharedResource.ShowMore, cut.Markup);
    }

    [Fact]
    public void ShouldNotRenderShowMoreButton_WhenExpanded()
    {
        // Arrange
        var message = CreateMessage();
        message.IsExpanded = true;

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        Assert.Throws<ElementNotFoundException>(() => cut.Find(".show-more-button"));
    }

    [Fact]
    public void ShouldNotRenderShowMoreButton_WhenStreaming()
    {
        // Arrange
        var message = CreateMessage();
        message.IsExpanded = false;
        message.IsStreaming = true;

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        Assert.Throws<ElementNotFoundException>(() => cut.Find(".show-more-button"));
    }

    [Fact]
    public void ShouldNotRenderShowMoreButton_WhenEditing()
    {
        // Arrange
        var message = CreateMessage();
        message.IsExpanded = false;
        message.IsEditing = true;

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        Assert.Throws<ElementNotFoundException>(() => cut.Find(".show-more-button"));
    }

    [Fact]
    public async Task ShowMoreButton_Click_SetsIsExpanded()
    {
        // Arrange
        var message = CreateMessage();
        message.IsExpanded = false;

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        var showMoreButton = cut.Find(".show-more-button");
        await cut.InvokeAsync(() => showMoreButton.Click());

        // Assert
        Assert.True(message.IsExpanded);
    }

    #endregion

    #region Timings Tests

    [Fact]
    public void ShouldRenderTimings_WhenEnabledAndHasTimings()
    {
        // Arrange
        _commonOptions.ShowMessageTimings = true;
        var message = CreateMessage(ChatMessageRole.Assistant);
        message.Timings = new MessageTimings
        {
            FirstToken = TimeSpan.FromMilliseconds(500),
            TokensInSec = 50.5f,
            Total = TimeSpan.FromSeconds(2)
        };

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var badges = cut.FindAll(".rz-badge");
        Assert.True(badges.Count >= 3);
    }

    [Fact]
    public void ShouldNotRenderTimings_WhenDisabled()
    {
        // Arrange
        _commonOptions.ShowMessageTimings = false;
        var message = CreateMessage(ChatMessageRole.Assistant);
        message.Timings = new MessageTimings
        {
            FirstToken = TimeSpan.FromMilliseconds(500),
            TokensInSec = 50.5f,
            Total = TimeSpan.FromSeconds(2)
        };

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var badges = cut.FindAll(".rz-badge");
        Assert.Empty(badges);
    }

    [Fact]
    public void ShouldNotRenderTimings_WhenFirstTokenTooSmall()
    {
        // Arrange
        _commonOptions.ShowMessageTimings = true;
        var message = CreateMessage(ChatMessageRole.Assistant);
        message.Timings = new MessageTimings
        {
            FirstToken = TimeSpan.FromMilliseconds(50), // Less than 100ms
            TokensInSec = 50.5f,
            Total = TimeSpan.FromSeconds(2)
        };

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var badges = cut.FindAll(".rz-badge");
        Assert.Empty(badges);
    }

    [Fact]
    public void ShouldRenderCacheBadge_WhenTheProviderReportedACacheHit()
    {
        // Arrange
        _commonOptions.ShowMessageTimings = true;
        var message = CreateMessage(ChatMessageRole.Assistant);
        message.Timings = new MessageTimings
        {
            FirstToken = TimeSpan.FromMilliseconds(500),
            TokensInSec = 50.5f,
            Total = TimeSpan.FromSeconds(2),
            CachePercent = 87
        };

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var cacheBadge = cut.FindAll(".rz-badge").Single(b => b.TextContent.Contains("87%"));
        Assert.Contains("fa-bolt", cacheBadge.InnerHtml);
    }

    /// <summary>
    /// The cache badge is NOT under the first-token gate: a fully cached prompt is exactly what
    /// produces the shortest TTFT, so gating it there would hide the badge precisely where it is
    /// most informative.
    /// </summary>
    [Fact]
    public void ShouldRenderCacheBadge_EvenWhenFirstTokenIsFast()
    {
        // Arrange
        _commonOptions.ShowMessageTimings = true;
        var message = CreateMessage(ChatMessageRole.Assistant);
        message.Timings = new MessageTimings
        {
            FirstToken = TimeSpan.FromMilliseconds(50), // under the 100 ms gate
            TokensInSec = 50.5f,
            Total = TimeSpan.FromSeconds(2),
            CachePercent = 92
        };

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert: the timing badges are hidden, the cache badge is not.
        var badges = cut.FindAll(".rz-badge");
        Assert.Single(badges);
        Assert.Contains("92%", badges[0].TextContent);
    }

    [Fact]
    public void ShouldNotRenderCacheBadge_WhenTheProviderReportedNoCache()
    {
        // Arrange
        _commonOptions.ShowMessageTimings = true;
        var message = CreateMessage(ChatMessageRole.Assistant);
        message.Timings = new MessageTimings
        {
            FirstToken = TimeSpan.FromMilliseconds(500),
            TokensInSec = 50.5f,
            Total = TimeSpan.FromSeconds(2)
        };

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        Assert.DoesNotContain("fa-bolt", cut.Markup);
    }

    [Fact]
    public void ShouldNotRenderCacheBadge_WhenTheCacheShareIsZero()
    {
        // Arrange: a provider that reports 0 cached tokens says "the cache did not help"; a 0%
        // badge on every message would read as "this provider does not report it at all".
        _commonOptions.ShowMessageTimings = true;
        var message = CreateMessage(ChatMessageRole.Assistant);
        message.Timings = new MessageTimings
        {
            FirstToken = TimeSpan.FromMilliseconds(500),
            TokensInSec = 50.5f,
            Total = TimeSpan.FromSeconds(2),
            CachePercent = 0
        };

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        Assert.DoesNotContain("fa-bolt", cut.Markup);
    }

    #endregion

    #region Delete Tests

    [Fact]
    public async Task OnDeleteButton_Click_InvokesCallback()
    {
        // Arrange
        var message = CreateMessage();
        var callbackInvoked = false;
        VisualChatMessage? callbackMessage = null;

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message)
            .Add(p => p.OnDelete, EventCallback.Factory.Create<VisualChatMessage>(this, msg =>
            {
                callbackInvoked = true;
                callbackMessage = msg;
            })));

        var buttons = cut.FindAll("button");
        var deleteButton = buttons.First(b => b.InnerHtml.Contains("delete"));
        await cut.InvokeAsync(() => deleteButton.Click());

        // Assert
        Assert.True(callbackInvoked);
        Assert.Equal(message, callbackMessage);
    }

    #endregion

    #region Regenerate Tests

    [Fact]
    public async Task OnRegenerateButton_Click_InvokesCallback()
    {
        // Arrange
        var message = CreateMessage(ChatMessageRole.Assistant);
        var callbackInvoked = false;

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message)
            .Add(p => p.IsLast, true)
            .Add(p => p.IsLoading, false)
            .Add(p => p.OnRegenerate, EventCallback.Factory.Create(this, () => callbackInvoked = true)));

        var buttons = cut.FindAll("button");
        var regenerateButton = buttons.First(b => b.InnerHtml.Contains("refresh"));
        await cut.InvokeAsync(() => regenerateButton.Click());

        // Assert
        Assert.True(callbackInvoked);
    }

    #endregion

    #region Message Key Tests

    [Fact]
    public void ShouldRenderMessage_WithKey()
    {
        // Arrange
        var message = CreateMessage();

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert - the message div should have a key attribute (Blazor handles this internally)
        var messageDiv = cut.Find(".rz-chat-message");
        Assert.NotNull(messageDiv);
        // Key is used by Blazor for diffing, not directly visible in DOM
    }

    #endregion

    #region Alignment Tests

    [Fact]
    public void ShouldAlignUserMessage_ToEnd()
    {
        // Arrange
        var message = CreateMessage(ChatMessageRole.User);

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var contentStack = cut.Find(".rz-chat-message-content");
        // Radzen generates "rz-align-items-flex-end" for AlignItems.End
        Assert.Contains("rz-align-items-flex-end", contentStack.ClassList);
    }

    [Fact]
    public void ShouldAlignAssistantMessage_ToStart()
    {
        // Arrange
        var message = CreateMessage(ChatMessageRole.Assistant);

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var contentStack = cut.Find(".rz-chat-message-content");
        // Radzen generates "rz-align-items-flex-start" for AlignItems.Start
        Assert.Contains("rz-align-items-flex-start", contentStack.ClassList);
    }

    #endregion

    #region Expanded/Collapsed Tests

    [Fact]
    public void ShouldRenderCollapsedClass_WhenNotExpanded()
    {
        // Arrange
        var message = CreateMessage();
        message.IsExpanded = false;

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var contentWrapper = cut.Find(".message-content-wrapper");
        Assert.Contains("collapsed", contentWrapper.ClassList);
    }

    [Fact]
    public void ShouldRenderExpandedClass_WhenExpanded()
    {
        // Arrange
        var message = CreateMessage();
        message.IsExpanded = true;

        // Act
        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        var contentWrapper = cut.Find(".message-content-wrapper");
        Assert.Contains("expanded", contentWrapper.ClassList);
    }

    #endregion

    #region ToolCall Change Tests

    [Fact]
    public void ShouldRender_WhenToolCallResultAssigned()
    {
        // Arrange - a non-streaming message with a tool call (auto-approve path: the tool
        // finishes executing AFTER the final stream render)
        var message = CreateMessage(ChatMessageRole.Assistant);
        message.IsStreaming = false;
        var toolCall = new ToolCall
        {
            Id = "call-1",
            Function = new ToolCallFunction { Name = "create_file", Arguments = "{\"filePath\":\"a.cs\"}" }
        };
        message.ToolCalls = [toolCall];

        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Act - Result assigned after the initial render (no Content change, no streaming,
        // no IsShouldRender bump - only the ToolCall mutation)
        var rendersBefore = cut.RenderCount;
        toolCall.Result = new ToolResult { Content = "done", Name = "create_file", Success = true };
        cut.Render();

        // Assert - the mutation must trigger a re-render (toolCallsChanged in ShouldRender)
        // even though Content/IsStreaming/sub-agents are unchanged
        Assert.True(cut.RenderCount > rendersBefore, "ToolCall mutation should trigger a re-render");
    }

    #endregion

    #region Late update delivery

    /// <summary>
    /// The reported defect: the last chunks of the main agent's answer were missing from the bubble
    /// while the session file was complete. The snapshot was taken in <c>OnAfterRender</c>, i.e.
    /// AFTER the DOM update <c>await</c> - a delta arriving in that window was already in the model
    /// when the snapshot ran, so it recorded the new content and the closed stream, cleared the
    /// one-shot flags, and the render the delta had requested was vetoed.
    /// <para>
    /// The stub mutates the message during its own render, which is the same window. The mutation
    /// is a tail chunk plus the end of the stream: while <c>IsStreaming</c> is still true
    /// <c>ShouldRender</c> answers "render" anyway and the loss cannot happen.
    /// </para>
    /// </summary>
    [Fact]
    public void LateDeltaAndStreamEndDuringRender_AreRenderedByTheNextPass()
    {
        // Arrange
        var message = CreateMessage(ChatMessageRole.Assistant, "answer without tail");
        message.IsStreaming = true;

        // Armed only after the first render, so the mutation belongs to the render the act below
        // triggers. No notification is raised: bUnit runs InvokeAsync synchronously, so it would
        // produce the follow-up render immediately and hide the window this test is about.
        var armed = false;
        ComponentFactories.Add(t => t == typeof(MessageContent), _ => new LateMutatingMessageContent(() =>
        {
            // Idempotent: the stub runs on EVERY render, and the tail must be appended once.
            if (!armed || message.Content.EndsWith(" and the tail", StringComparison.Ordinal))
                return;

            // The last chunk and the end of the stream, both inside the DOM-update window.
            message.Content += " and the tail";
            message.IsStreaming = false;
            message.IsShouldRender = true;
        }));

        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));
        armed = true;

        // Act - the delta arrived while the first render was in flight; the render it asked for
        // is the next pass.
        cut.Render(parameters => parameters
            .Add(p => p.Message, message));
        cut.Render(parameters => parameters
            .Add(p => p.Message, message));

        // Assert - the bubble shows the tail, not the text from before the delta.
        Assert.Contains("and the tail", cut.Find(".message-content-stub").TextContent);
    }

    /// <summary>
    /// Nothing else changes here, so the ONLY thing that can make <c>ShouldRender</c> answer
    /// "render" is the flag itself (a <c>Content</c> change would be caught by the snapshot
    /// comparison and the test would pass without the flag being consumed).
    /// </summary>
    [Fact]
    public void IsShouldRenderFlag_AfterCompletedRender_StillTriggersAnotherRender()
    {
        // Arrange - a finished message: no streaming to mask a vetoed render.
        var message = CreateMessage(ChatMessageRole.Assistant, "first");

        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Act - a flag raised with no parent cascade behind it.
        message.IsShouldRender = true;
        cut.Render(parameters => parameters
            .Add(p => p.Message, message));

        // Assert - the flag was still armed, so the render happened and consumed it.
        Assert.True(cut.RenderCount > 1);
        Assert.False(message.IsShouldRender);
    }

    /// <summary>
    /// A view reused for ANOTHER message repaints: the snapshot describes the old one, so an
    /// identical-looking new message would be vetoed and the DOM would keep the old bubble.
    /// </summary>
    [Fact]
    public void ReusedView_ForAnotherMessage_Repaints()
    {
        // Arrange - two messages with the SAME content, so the snapshot comparison cannot tell
        // them apart; only the id in the markup differs.
        var first = CreateMessage(ChatMessageRole.Assistant, "same text");
        var second = CreateMessage(ChatMessageRole.Assistant, "same text");

        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, first));

        // Act - the same component instance now shows the other message.
        cut.Render(parameters => parameters
            .Add(p => p.Message, second));

        // Assert
        Assert.Contains(second.Id, cut.Find(".rz-chat-message").GetAttribute("data-message-id"));
    }

    /// <summary>
    /// A token repaints the bubble - the production path for EVERY delta (<c>OnMessageChanged</c>
    /// sets <c>_renderRequested</c> and calls <c>StateHasChanged</c>).
    /// </summary>
    [Fact]
    public void NotifyChanged_RepaintsTheBubble()
    {
        // Arrange - a streaming message whose text is already painted.
        var message = CreateMessage(ChatMessageRole.Assistant, "first");
        message.IsStreaming = true;

        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // Act - a delta arrives with no parent cascade behind it.
        message.Content = "first and second";
        message.NotifyChanged();
        cut.Render(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        Assert.Contains("first and second", cut.Find(".message-content-stub").TextContent);
    }

    /// <summary>
    /// The snapshot exists after the FIRST render too: <c>ComponentBase</c> never asks
    /// <c>ShouldRender</c> until the component has rendered, so a snapshot taken only there would
    /// leave every field at its default and the first cascade after mount would re-render every
    /// bubble of the window for nothing.
    /// </summary>
    [Fact]
    public void FirstRender_SnapshotsState_SoAnUnchangedCascadeDoesNotRerender()
    {
        // Arrange
        var message = CreateMessage(ChatMessageRole.Assistant, "answer");
        message.IsShouldRender = true;

        var cut = Render<ChatMessageView>(parameters => parameters
            .Add(p => p.Message, message));

        // The flag is consumed by the first render.
        Assert.False(message.IsShouldRender);

        // Act - an identical cascade: nothing changed, so nothing may be re-rendered.
        var rendersBefore = cut.RenderCount;
        cut.Render(parameters => parameters
            .Add(p => p.Message, message));

        // Assert
        Assert.Equal(rendersBefore, cut.RenderCount);
    }

    /// <summary>Stub that mutates the message while its own render runs - the window between the
    /// parent's snapshot and the DOM update.</summary>
    private sealed class LateMutatingMessageContent(Action onRender) : ComponentBase
    {
        [Parameter] public VisualChatMessage Message { get; set; } = null!;
        [Parameter] public EventCallback<(string MessageId, string ToolCallId, bool Approved)> OnToolApproval { get; set; }

        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            // The text of THIS render is read FIRST, then the mutation runs: the parent's
            // ShouldRender has already run, so the tree below carries the text from BEFORE the
            // delta, like the production bubble did.
            var content = Message.Content;
            onRender();

            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "class", "message-content-stub");
            builder.AddContent(2, content);
            builder.CloseElement();
        }
    }

    #endregion

    #region Technical notes

    /// <summary>
    /// A technical note renders as a divider row (the same visual language as the archive plaque),
    /// NOT through the markdown content pipeline: its text is raw ("HttpCode: 429 | ..."), and
    /// pushing that through markdown would let an error body's markup decide the layout of the
    /// transcript.
    /// </summary>
    [Fact]
    public void TechnicalNote_RendersDividerRow_NotMarkdownContent()
    {
        // Arrange
        var message = VisualChatMessage.CreateTechnical("2/10 in 2:00 — HttpCode: 429 | slow down");

        // Act
        var cut = Render<ChatMessageView>(p => p.Add(x => x.Message, message));

        // Assert: the note is a divider row with a title and a raw detail line, and the normal
        // content pipeline is bypassed.
        var note = cut.Find(".tech-note");
        Assert.Contains("divider-row", note.ClassList);
        Assert.Contains(SharedResource.RetryNoteTitle, note.TextContent);
        Assert.Contains("2/10 in 2:00", note.TextContent);
        Assert.Empty(cut.FindAll(".message-content-stub"));
    }

    /// <summary>
    /// A note has no message action bar at all: edit and regenerate are conversation operations
    /// (regenerating from a retry note would resend the request that just failed), and the delete
    /// action lives INSIDE the divider row - in the same action slot the archive plaque uses for
    /// "show earlier". A lone floating cross under a divider read as a stray button.
    /// </summary>
    [Fact]
    public void TechnicalNote_HasNoActionBar_DeleteLivesInsideTheRow()
    {
        // Arrange
        var message = VisualChatMessage.CreateTechnical("Request timed out after 100s");

        // Act
        var cut = Render<ChatMessageView>(p => p
            .Add(x => x.Message, message)
            .Add(x => x.IsLast, false));

        // Assert: no floating action bar, exactly one dismiss button inside the row.
        Assert.Empty(cut.FindAll(".rz-chat-message-actions"));
        var rowButtons = cut.FindAll(".tech-note .divider-row-actions button");
        Assert.Single(rowButtons);
    }

    /// <summary>
    /// The dismiss button of a note raises the same delete callback a normal message does, so the
    /// note is removed through the existing path (session removal + autosave).
    /// </summary>
    [Fact]
    public void TechnicalNote_DismissClick_InvokesDeleteCallback()
    {
        // Arrange
        var message = VisualChatMessage.CreateTechnical("Request timed out after 100s");
        VisualChatMessage? deleted = null;

        var cut = Render<ChatMessageView>(p => p
            .Add(x => x.Message, message)
            .Add(x => x.OnDelete, (VisualChatMessage m) => deleted = m));

        // Act
        cut.Find(".tech-note .divider-row-actions button").Click();

        // Assert
        Assert.Same(message, deleted);
    }

    /// <summary>
    /// An error note is recognised by its icon and its danger accent, not by a worded title: the
    /// title is the retry note's, and a second one would make the two rows read as the same event.
    /// </summary>
    [Fact]
    public void ErrorNote_UsesDangerAccentAndIcon_WithoutRetryTitle()
    {
        // Arrange
        var message = VisualChatMessage.CreateTechnical(
            "HTTP transport: Stream failed", TechnicalNoteKind.Error);

        // Act
        var cut = Render<ChatMessageView>(p => p.Add(x => x.Message, message));

        // Assert
        var note = cut.Find(".tech-note");
        Assert.Contains("divider-row--danger", note.ClassList);
        Assert.DoesNotContain("divider-row--warning", note.ClassList);
        Assert.NotNull(note.QuerySelector("i.fa-circle-exclamation"));
        Assert.DoesNotContain(SharedResource.RetryNoteTitle, note.TextContent);
        Assert.Contains("Stream failed", note.TextContent);
    }

    /// <summary>
    /// The retry note keeps its worded title and warning accent: a note written before the kind
    /// existed must render exactly as it did.
    /// </summary>
    [Fact]
    public void RetryNote_KeepsWarningAccentAndTitle()
    {
        // Arrange
        var message = VisualChatMessage.CreateTechnical("1/3 in 0:02 — boom");

        // Act
        var cut = Render<ChatMessageView>(p => p.Add(x => x.Message, message));

        // Assert
        var note = cut.Find(".tech-note");
        Assert.Contains("divider-row--warning", note.ClassList);
        Assert.NotNull(note.QuerySelector("i.fa-rotate-right"));
        Assert.Contains(SharedResource.RetryNoteTitle, note.TextContent);
    }

    #endregion
}
