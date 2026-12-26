namespace UIBlazor.Tests.Components;

using UIBlazor.Components.Chat;
using UIBlazor.Components.Settings;
using UIBlazor.Localization;

/// <summary>
/// Tests for <see cref="AiChatInput"/>
/// </summary>
public class AiChatInputTests : BunitContext
{
    private readonly Mock<IChatService> _mockChatService;
    private readonly Mock<IContextService> _mockVsCodeContextService;
    private readonly Mock<IVsBridge> _mockVsBridge;
    private readonly Mock<ICommonSettingsProvider> _mockCommonSettings;
    private readonly Mock<IProfileManager> _mockProfileManager;
    private readonly Mock<IJSRuntime> _mockJsRuntime;
    private readonly Mock<ISkillService> _mockSkillService;
    private readonly Mock<IContentFilter> _mockContentFilter;
    private readonly Mock<ILocalStorageService> _mockLocalStorage;
    private readonly ConversationSession _session;
    private readonly ConnectionProfile _profile;
    private readonly VsContext _vsCodeContext;

    public AiChatInputTests()
    {
        _mockChatService = new Mock<IChatService>();
        _mockVsCodeContextService = new Mock<IContextService>();
        _mockVsBridge = new Mock<IVsBridge>();
        _mockCommonSettings = new Mock<ICommonSettingsProvider>();
        _mockProfileManager = new Mock<IProfileManager>();
        _mockJsRuntime = new Mock<IJSRuntime>();
        _mockSkillService = new Mock<ISkillService>();
        _mockContentFilter = new Mock<IContentFilter>();

        // CompressHint (rendered in the toolbar) reads its dismissal from localStorage; a cleared
        // storage simply means "not dismissed", which is what every test here expects.
        _mockLocalStorage = new Mock<ILocalStorageService>();
        _mockLocalStorage.Setup(x => x.TryGetItemAsync<int>(It.IsAny<string>())).ReturnsAsync(0);
        _mockLocalStorage.Setup(x => x.SetItemAsync(It.IsAny<string>(), It.IsAny<int>()))
            .Returns(Task.CompletedTask);

        // Setup session
        _session = new ConversationSession
        {
            Id = "test-session-id",
            Mode = AppMode.Chat
        };

        // Setup profile
        _profile = new ConnectionProfile
        {
            SendCurrentFile = true,
            SendSolutionStructure = true
        };

        // Setup VS Code context with sample files (raw paths, no emojis)
        _vsCodeContext = new VsContext
        {
            SolutionFiles =
            [
                "C:/TestProject/TestFile.cs",
                "C:/TestProject/AnotherFile.razor",
                "C:/TestProject/Config.json",
                "C:/TestProject/README.md"
            ]
        };

        // Setup mock returns
        _mockChatService.Setup(x => x.Session).Returns(_session);
        _mockCommonSettings.Setup(x => x.Current).Returns(new CommonOptions());
        _mockProfileManager.Setup(x => x.ActiveProfile).Returns(_profile);
        _mockVsCodeContextService.Setup(x => x.CurrentContext).Returns(_vsCodeContext);
        _mockSkillService.Setup(x => x.GetSkillsMetadataAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        // Настоящий сервис считает включённым всё, чего нет в списке отключённых;
        // у мока default(bool) = false отфильтровал бы все скиллы из слэш-меню.
        _mockSkillService.Setup(x => x.IsSkillEnabled(It.IsAny<string>())).Returns(true);

        // Setup content filter mock — pass through content unchanged by default
        _mockContentFilter.Setup(x => x.Filter(It.IsAny<string>(), It.IsAny<string>()))
            .Returns<string, string>((content, _) => content);
        _mockContentFilter.Setup(x => x.IsActive).Returns(false);

        // Register services
        Services.AddSingleton(_mockChatService.Object);
        Services.AddSingleton(_mockVsCodeContextService.Object);
        Services.AddSingleton(_mockVsBridge.Object);
        Services.AddSingleton(_mockContentFilter.Object);
        Services.AddSingleton(_mockCommonSettings.Object);
        Services.AddSingleton(_mockProfileManager.Object);
        Services.AddSingleton(_mockJsRuntime.Object);
        Services.AddSingleton(_mockSkillService.Object);
        Services.AddSingleton(new Mock<ILogger<AiChatInput>>().Object);
        Services.AddSingleton(_mockLocalStorage.Object);
        Services.AddSingleton(new LoggerMock<CompressHint>());

        // Add Radzen components
        Services.AddRadzenComponents();

        // AddImageFromDataUrl rejections surface as Radzen notifications logged via UiErrorLogger
        Services.AddSingleton(new UiErrorLogger(new Mock<IJSRuntime>().Object));
        Services.AddSingleton<Radzen.NotificationService>();

        // Setup JSInterop for Radzen
        JSInterop.SetupVoid("Radzen.preventArrows", _ => true);

        // Register component stubs
        RegisterComponentStubs();
    }

    private void RegisterComponentStubs()
    {
        // Stub for AttachmentChip - includes remove button for testing
        ComponentFactories.AddStub<AttachmentChip>(parameters => builder =>
        {
            var token = parameters.Get(p => p.Token);
            var onRemoveClick = parameters.Get(p => p.OnRemoveClick);

            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "class", token is ImageToken ? "attachment-chip-stub image-chip" : "attachment-chip-stub");
            if (token is ImageToken img)
            {
                builder.OpenElement(2, "img");
                builder.AddAttribute(3, "src", img.DataUrl);
                builder.AddAttribute(4, "alt", img.FileName);
                builder.CloseElement();
            }
            else if (token is FileToken file)
            {
                // Icon читаем здесь: ветка картинок в AiChatInput его не передаёт,
                // а parameters.Get бросает исключение для не переданного параметра
                var icon = parameters.Get(p => p.Icon);
                builder.AddAttribute(5, "data-file-path", file.FilePath);
                builder.AddAttribute(6, "data-icon", icon);
                builder.AddContent(7, file.FileName);
            }

            // Add remove button
            builder.OpenElement(8, "button");
            builder.AddAttribute(9, "class", "chip-remove");
            builder.AddAttribute(10, "type", "button");
            if (onRemoveClick.HasDelegate)
            {
                builder.AddAttribute(11, "onclick", EventCallback.Factory.Create(this, () => onRemoveClick.InvokeAsync(token)));
            }
            builder.AddContent(12, "×");
            builder.CloseElement();

            builder.CloseElement();
        });

        // Stub for ModelSelector
        ComponentFactories.AddStub<ModelSelector>(builder =>
        {
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "class", "model-selector-stub");
            builder.AddContent(2, "ModelSelector Stub");
            builder.CloseElement();
        });
    }

    #region Rendering Tests

    [Fact]
    public void ShouldRenderTextarea()
    {
        // Arrange & Act
        var cut = Render<AiChatInput>();

        // Assert
        var textarea = cut.Find("textarea.text-input");
        Assert.NotNull(textarea);
        Assert.Equal("1", textarea.GetAttribute("rows"));
    }

    [Fact]
    public void ShouldRenderCorrectPlaceholder_ForChatMode()
    {
        // Arrange
        _session.Mode = AppMode.Chat;

        // Act
        var cut = Render<AiChatInput>();

        // Assert
        var textarea = cut.Find("textarea.text-input");
        Assert.Equal(SharedResource.InputPlaceholder, textarea.GetAttribute("placeholder"));
    }

    [Fact]
    public void ShouldRenderCorrectPlaceholder_ForPlanMode()
    {
        // Arrange
        _session.Mode = AppMode.Plan;

        // Act
        var cut = Render<AiChatInput>();

        // Assert
        var textarea = cut.Find("textarea.text-input");
        Assert.Equal(SharedResource.InputPlaceholderPlan, textarea.GetAttribute("placeholder"));
    }

    [Fact]
    public void ShouldRenderCorrectPlaceholder_ForAgentMode()
    {
        // Arrange
        _session.Mode = AppMode.Agent;

        // Act
        var cut = Render<AiChatInput>();

        // Assert
        var textarea = cut.Find("textarea.text-input");
        Assert.Equal(SharedResource.InputPlaceholderAgent, textarea.GetAttribute("placeholder"));
    }

    [Fact]
    public void ShouldRenderSendButton_WhenNotLoading()
    {
        // Arrange & Act
        var cut = Render<AiChatInput>(parameters => parameters
            .Add(p => p.IsLoading, false));

        // Assert
        var sendButton = cut.Find(".rz-chat-send-btn");
        Assert.NotNull(sendButton);
    }

    [Fact]
    public void ShouldRenderSendButton_WhenLoading()
    {
        // Arrange & Act: во время стрима кнопка отправки остаётся видимой — сообщение уходит
        // в сессию как interject и подхватывается агентным циклом на границе туров.
        var cut = Render<AiChatInput>(parameters => parameters
            .Add(p => p.IsLoading, true));

        // Assert
        var sendButton = cut.Find(".rz-chat-send-btn");
        Assert.NotNull(sendButton);
    }

    [Fact]
    public void ShouldRenderCancelButton_WhenLoading()
    {
        // Arrange & Act
        var cut = Render<AiChatInput>(parameters => parameters
            .Add(p => p.IsLoading, true));

        // Assert
        var cancelButton = cut.Find(".chat-cancel-btn");
        Assert.NotNull(cancelButton);
    }

    [Fact]
    public void ShouldNotRenderCancelButton_WhenNotLoading()
    {
        // Arrange & Act
        var cut = Render<AiChatInput>(parameters => parameters
            .Add(p => p.IsLoading, false));

        // Assert
        Assert.Throws<ElementNotFoundException>(() => cut.Find(".chat-cancel-btn"));
    }

    [Fact]
    public void ShouldRenderModeDropdown_WithAllAppModes()
    {
        // Arrange & Act
        var cut = Render<AiChatInput>();

        // Assert
        var modeDropdown = cut.FindComponent<RadzenDropDown<AppMode>>();
        Assert.NotNull(modeDropdown);
        var expectedModes = Enum.GetValues<AppMode>().ToList();
        Assert.Equal(expectedModes, modeDropdown.Instance.Data as IEnumerable<AppMode>);
    }

    [Fact]
    public void ShouldRenderModelSelector()
    {
        // Arrange & Act
        var cut = Render<AiChatInput>();

        // Assert
        Assert.NotNull(cut.Find(".model-selector-stub"));
    }

    [Fact]
    public void ShouldRenderToggleButtons_ForSettings()
    {
        // Arrange & Act
        var cut = Render<AiChatInput>();

        // Assert
        var toggleButtons = cut.FindComponents<RadzenToggleButton>();
        Assert.Equal(2, toggleButtons.Count);
    }

    [Fact]
    public void ShouldNotDisableTextarea_WhenLoading()
    {
        // Arrange & Act: поле ввода остаётся активным во время стрима — пользователь может
        // набрать interject-сообщение (добавляется в сессию сразу после стримящегося).
        var cut = Render<AiChatInput>(parameters => parameters
            .Add(p => p.IsLoading, true));

        // Assert
        var textarea = cut.Find("textarea.text-input");
        Assert.Null(textarea.GetAttribute("disabled"));
    }

    #endregion

    #region Input Behavior Tests

    [Fact]
    public void SendButton_ShouldBeDisabled_WhenInputEmptyAndNoTokens()
    {
        // Arrange & Act
        var cut = Render<AiChatInput>(parameters => parameters
            .Add(p => p.IsLoading, false));

        // Assert - check that the button has aria-disabled or disabled attribute
        var sendButton = cut.Find(".rz-chat-send-btn");
        // Radzen renders disabled as aria-disabled="true" or disabled attribute
        var hasDisabled = sendButton.GetAttribute("disabled") != null ||
                          sendButton.GetAttribute("aria-disabled") == "true";
        Assert.True(hasDisabled);
    }

    [Fact]
    public async Task SendButton_ShouldBeEnabled_WhenInputHasText()
    {
        // Arrange
        var cut = Render<AiChatInput>(parameters => parameters
            .Add(p => p.IsLoading, false));

        var textarea = cut.Find("textarea.text-input");

        // Act - simulate input using Input event (triggers @oninput)
        await cut.InvokeAsync(() => textarea.Input("Hello world"));

        // Assert
        var sendButton = cut.Find(".rz-chat-send-btn");
        var isDisabled = sendButton.GetAttribute("disabled") != null ||
                         sendButton.GetAttribute("aria-disabled") == "true";
        Assert.False(isDisabled);
    }

    [Fact]
    public async Task HandleInput_ShowsAllFiles_OnAtPattern()
    {
        // Arrange
        var cut = Render<AiChatInput>();
        var textarea = cut.Find("textarea.text-input");

        // Act - simulate input ending with " @" (space + @ triggers the pattern)
        await cut.InvokeAsync(() => textarea.Input("Some text @"));

        // Assert - hints menu should appear
        var hintsMenu = cut.Find(".hints-menu");
        Assert.NotNull(hintsMenu);
        var hintItems = cut.FindAll(".hint-item");
        Assert.True(hintItems.Count > 0);
    }

    [Fact]
    public async Task HandleInput_FiltersFiles_ByQuery()
    {
        // Arrange
        var cut = Render<AiChatInput>();
        var textarea = cut.Find("textarea.text-input");

        // Act - simulate input with @ and query (space + @ + query)
        await cut.InvokeAsync(() => textarea.Input("Some text @TestFile"));

        // Assert - hints menu should show filtered files
        var hintItems = cut.FindAll(".hint-item");
        Assert.Single(hintItems);
        Assert.Contains("TestFile.cs", hintItems[0].TextContent);
    }

    [Fact]
    public async Task HandleInput_ClearsFilteredFiles_WhenNoAtPresent()
    {
        // Arrange
        var cut = Render<AiChatInput>();
        var textarea = cut.Find("textarea.text-input");

        // First, show hints
        await cut.InvokeAsync(() => textarea.Input("text @"));

        // Act - remove @ pattern
        await cut.InvokeAsync(() => textarea.Input("text without at"));

        // Assert - hints menu should not be visible
        Assert.Throws<ElementNotFoundException>(() => cut.Find(".hints-menu"));
    }

    [Fact]
    public async Task HandleInput_ShowsNoFiles_WhenNoContext()
    {
        // Arrange
        _mockVsCodeContextService.Setup(x => x.CurrentContext).Returns((VsContext?)null);
        var cut = Render<AiChatInput>();
        var textarea = cut.Find("textarea.text-input");

        // Act
        await cut.InvokeAsync(() => textarea.Input("text @"));

        // Assert - no fallback files, hints menu should not appear
        Assert.Throws<ElementNotFoundException>(() => cut.Find(".hints-menu"));
    }

    #endregion

    #region Keyboard Navigation Tests

    [Fact]
    public async Task ArrowDown_MovesSelectionDown()
    {
        // Arrange
        var cut = Render<AiChatInput>();
        var textarea = cut.Find("textarea.text-input");

        // Show hints first
        await cut.InvokeAsync(() => textarea.Input("text @"));

        var hintItems = cut.FindAll(".hint-item");
        Assert.True(hintItems.Count >= 2, "Need at least 2 items to test navigation");

        // Initial selection should be at index 0
        var initialSelected = cut.Find(".hint-item.selected");
        Assert.True(initialSelected.ClassList.Contains("selected"), "First item should be selected initially");

        // Act - press ArrowDown
        await cut.InvokeAsync(() => textarea.KeyDown("ArrowDown"));

        // Assert - second item should now be selected
        hintItems = cut.FindAll(".hint-item");
        Assert.True(hintItems[1].ClassList.Contains("selected"), "Second item should be selected after ArrowDown");
    }

    [Fact]
    public async Task ArrowUp_MovesSelectionUp()
    {
        // Arrange
        var cut = Render<AiChatInput>();
        var textarea = cut.Find("textarea.text-input");

        // Show hints first
        await cut.InvokeAsync(() => textarea.Input("text @"));

        // Move down first
        await cut.InvokeAsync(() => textarea.KeyDown("ArrowDown"));
        var selectedAfterDown = cut.Find(".hint-item.selected");

        // Act - press ArrowUp
        await cut.InvokeAsync(() => textarea.KeyDown("ArrowUp"));

        // Assert - should move back up
        var newSelected = cut.Find(".hint-item.selected");
        Assert.NotNull(newSelected);
    }

    [Fact]
    public async Task ArrowDown_WrapsAround_ToFirstItem()
    {
        // Arrange
        var cut = Render<AiChatInput>();
        var textarea = cut.Find("textarea.text-input");

        // Show hints
        await cut.InvokeAsync(() => textarea.Input("text @"));
        var hintItems = cut.FindAll(".hint-item");
        var lastIndex = hintItems.Count - 1;

        // Move to last item
        for (var i = 0; i < lastIndex; i++)
        {
            await cut.InvokeAsync(() => textarea.KeyDown("ArrowDown"));
        }

        // Act - press ArrowDown one more time
        await cut.InvokeAsync(() => textarea.KeyDown("ArrowDown"));

        // Assert - should wrap to first item
        var selected = cut.Find(".hint-item.selected");
        var allItems = cut.FindAll(".hint-item");
        var selectedIndex = 0;
        for (var i = 0; i < allItems.Count; i++)
        {
            if (allItems[i] == selected)
            {
                selectedIndex = i;
                break;
            }
        }
        Assert.Equal(0, selectedIndex);
    }

    [Fact]
    public async Task Tab_SelectsCurrentFile_FromHints()
    {
        // Arrange
        var cut = Render<AiChatInput>();
        var textarea = cut.Find("textarea.text-input");

        // Show hints
        await cut.InvokeAsync(() => textarea.Input("text @"));

        // Act - press Tab
        await cut.InvokeAsync(() => textarea.KeyDown("Tab"));

        // Assert - file chip should be added
        var fileChip = cut.Find(".attachment-chip-stub");
        Assert.NotNull(fileChip);
        Assert.Throws<ElementNotFoundException>(() => cut.Find(".hints-menu"));
    }

    [Fact]
    public async Task Enter_SelectsCurrentFile_FromHints()
    {
        // Arrange
        var cut = Render<AiChatInput>();
        var textarea = cut.Find("textarea.text-input");

        // Show hints
        await cut.InvokeAsync(() => textarea.Input("text @"));

        // Act - press Enter
        await cut.InvokeAsync(() => textarea.KeyDown("Enter"));

        // Assert - file chip should be added
        var fileChip = cut.Find(".attachment-chip-stub");
        Assert.NotNull(fileChip);
    }

    [Fact]
    public async Task Escape_ClosesHintsMenu()
    {
        // Arrange
        var cut = Render<AiChatInput>();
        var textarea = cut.Find("textarea.text-input");

        // Show hints
        await cut.InvokeAsync(() => textarea.Input("text @"));
        Assert.NotNull(cut.Find(".hints-menu"));

        // Act - press Escape
        await cut.InvokeAsync(() => textarea.KeyDown("Escape"));

        // Assert - hints menu should be closed
        Assert.Throws<ElementNotFoundException>(() => cut.Find(".hints-menu"));
    }

    [Fact]
    public async Task Enter_SendsMessage_WhenNoHintsVisible()
    {
        // Arrange
        var sendMessageCalled = false;
        string? sentMessage = null;

        var cut = Render<AiChatInput>(parameters => parameters
            .Add(p => p.SendMessage, EventCallback.Factory.Create<OutgoingMessage>(this, msg =>
            {
                sendMessageCalled = true;
                sentMessage = msg.Text;
            })));

        var textarea = cut.Find("textarea.text-input");

        // Add some text
        await cut.InvokeAsync(() => textarea.Input("Hello world"));

        // Act - press Enter
        await cut.InvokeAsync(() => textarea.KeyDown("Enter"));

        // Assert
        Assert.True(sendMessageCalled);
        Assert.Contains("Hello world", sentMessage);
    }

    [Fact]
    public async Task Enter_DoesNotSend_WhenHintsVisible()
    {
        // Arrange
        var sendMessageCalled = false;

        var cut = Render<AiChatInput>(parameters => parameters
            .Add(p => p.SendMessage, EventCallback.Factory.Create<OutgoingMessage>(this, _ => sendMessageCalled = true)));

        var textarea = cut.Find("textarea.text-input");

        // Show hints
        await cut.InvokeAsync(() => textarea.Input("text @"));

        // Act - press Enter
        await cut.InvokeAsync(() => textarea.KeyDown("Enter"));

        // Assert - should select file, not send message
        Assert.False(sendMessageCalled);
    }

    #endregion

    #region Token Management Tests

    [Fact]
    public async Task AddFileToken_AddsTokenAndClearsQuery()
    {
        // Arrange
        var cut = Render<AiChatInput>();
        var textarea = cut.Find("textarea.text-input");

        // Show hints
        await cut.InvokeAsync(() => textarea.Input("some text @Test"));

        // Act - select a file (press Enter)
        await cut.InvokeAsync(() => textarea.KeyDown("Enter"));

        // Assert
        var fileChip = cut.Find(".attachment-chip-stub");
        Assert.NotNull(fileChip);
        Assert.Contains("TestFile.cs", fileChip.TextContent);
    }

    [Fact]
    public async Task RemoveToken_RemovesTokenFromList()
    {
        // Arrange
        var cut = Render<AiChatInput>();
        var textarea = cut.Find("textarea.text-input");

        // Add a file token
        await cut.InvokeAsync(() => textarea.Input("text @"));
        await cut.InvokeAsync(() => textarea.KeyDown("Enter"));

        // Verify chip is present
        Assert.NotNull(cut.Find(".attachment-chip-stub"));

        // Act - click remove button on chip
        var removeButton = cut.Find(".chip-remove");
        await cut.InvokeAsync(() => removeButton.Click());

        // Assert - chip should be removed
        Assert.Throws<ElementNotFoundException>(() => cut.Find(".attachment-chip-stub"));
    }

    [Fact]
    public async Task SendButton_Enabled_WhenTokensExist()
    {
        // Arrange
        var cut = Render<AiChatInput>();
        var textarea = cut.Find("textarea.text-input");

        // Add a file token
        await cut.InvokeAsync(() => textarea.Input("text @"));
        await cut.InvokeAsync(() => textarea.KeyDown("Enter"));

        // Clear text input
        await cut.InvokeAsync(() => textarea.Input(""));

        // Assert - send button should still be enabled due to token
        var sendButton = cut.Find(".rz-chat-send-btn");
        var isDisabled = sendButton.GetAttribute("disabled") != null ||
                         sendButton.GetAttribute("aria-disabled") == "true";
        Assert.False(isDisabled);
    }

    #endregion

    #region Send Message Tests

    [Fact]
    public async Task OnSendClick_InvokesSendMessage_WithTextOnly()
    {
        // Arrange
        string? sentMessage = null;

        var cut = Render<AiChatInput>(parameters => parameters
            .Add(p => p.SendMessage, EventCallback.Factory.Create<OutgoingMessage>(this, msg => sentMessage = msg.Text)));

        var textarea = cut.Find("textarea.text-input");

        // Add text
        await cut.InvokeAsync(() => textarea.Input("Hello AI!"));

        // Act - press Enter
        await cut.InvokeAsync(() => textarea.KeyDown("Enter"));

        // Assert
        Assert.NotNull(sentMessage);
        Assert.Contains("Hello AI!", sentMessage);
    }

    [Fact]
    public async Task OnSendClick_ClearsState_AfterSending()
    {
        // Arrange
        var cut = Render<AiChatInput>(parameters => parameters
            .Add(p => p.SendMessage, EventCallback.Factory.Create<OutgoingMessage>(this, _ => { })));

        var textarea = cut.Find("textarea.text-input");

        // Add text
        await cut.InvokeAsync(() => textarea.Input("Test message"));

        // Act
        await cut.InvokeAsync(() => textarea.KeyDown("Enter"));

        // Assert - input should be cleared (value attribute reflects the bound value)
        var textareaAfter = cut.Find("textarea.text-input");
        Assert.Equal("", textareaAfter.GetAttribute("value") ?? "");
    }

    [Fact]
    public async Task OnSendClick_DoesNotSend_WhenEmptyAndNoTokens()
    {
        // Arrange
        var sendMessageCalled = false;

        var cut = Render<AiChatInput>(parameters => parameters
            .Add(p => p.SendMessage, EventCallback.Factory.Create<OutgoingMessage>(this, _ => sendMessageCalled = true)));

        var textarea = cut.Find("textarea.text-input");

        // Act - press Enter without input
        await cut.InvokeAsync(() => textarea.KeyDown("Enter"));

        // Assert
        Assert.False(sendMessageCalled);
    }

    [Fact]
    public async Task OnSendClick_LoadsFileContent_ViaVsBridge()
    {
        // Arrange
        string? sentMessage = null;

        _mockVsBridge.Setup(x => x.ExecuteToolAsync(
                BuiltInToolEnum.ReadFiles,
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VsToolResult { Result = "file content here" });

        var cut = Render<AiChatInput>(parameters => parameters
            .Add(p => p.SendMessage, EventCallback.Factory.Create<OutgoingMessage>(this, msg => sentMessage = msg.Text)));

        var textarea = cut.Find("textarea.text-input");

        // Add a file token
        await cut.InvokeAsync(() => textarea.Input("@"));
        await cut.InvokeAsync(() => textarea.KeyDown("Enter"));

        // Add some text
        await cut.InvokeAsync(() => textarea.Input("Check this file"));

        // Act - send
        await cut.InvokeAsync(() => textarea.KeyDown("Enter"));

        // Assert
        _mockVsBridge.Verify(x => x.ExecuteToolAsync(
            BuiltInToolEnum.ReadFiles,
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Once);
        Assert.Contains("file content here", sentMessage);
    }

    [Fact]
    public async Task OnSendClick_CombinesTextAndFileContent()
    {
        // Arrange
        string? sentMessage = null;

        _mockVsBridge.Setup(x => x.ExecuteToolAsync(
                BuiltInToolEnum.ReadFiles,
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VsToolResult { Result = "FILE_CONTENT" });

        var cut = Render<AiChatInput>(parameters => parameters
            .Add(p => p.SendMessage, EventCallback.Factory.Create<OutgoingMessage>(this, msg => sentMessage = msg.Text)));

        var textarea = cut.Find("textarea.text-input");

        // Add a file token
        await cut.InvokeAsync(() => textarea.Input("@"));
        await cut.InvokeAsync(() => textarea.KeyDown("Enter"));

        // Add text
        await cut.InvokeAsync(() => textarea.Input("My message"));

        // Act
        await cut.InvokeAsync(() => textarea.KeyDown("Enter"));

        // Assert
        Assert.Contains("My message", sentMessage);
        Assert.Contains("FILE_CONTENT", sentMessage);
    }

    #endregion

    #region Event Subscription Tests

    [Fact]
    public void ShouldSubscribeToSessionChanged_OnInitialized()
    {
        // Arrange & Act
        var cut = Render<AiChatInput>();

        // Assert - verify subscription by triggering event
        _mockChatService.Raise(x => x.SessionChanged += null,
            new PropertyChangedEventArgs(nameof(ConversationSession)));

        // Component should still render without errors
        Assert.NotNull(cut.Find(".chat-input-wrapper"));
    }

    [Fact]
    public void ShouldSubscribeToPropertyChanged_OnInitialized()
    {
        // Arrange & Act
        var cut = Render<AiChatInput>();

        // Assert - verify subscription by triggering event
        _profile.SendCurrentFile = false;

        // Component should still render without errors
        Assert.NotNull(cut.Find(".chat-input-wrapper"));
    }

    #endregion

    #region Cancel Button Tests

    [Fact]
    public async Task CancelButton_InvokesCancelCallback()
    {
        // Arrange
        var cancelCalled = false;

        var cut = Render<AiChatInput>(parameters => parameters
            .Add(p => p.IsLoading, true)
            .Add(p => p.Cancel, EventCallback.Factory.Create<string>(this, _ => cancelCalled = true)));

        // Act
        var cancelButton = cut.Find(".chat-cancel-btn");
        await cut.InvokeAsync(() => cancelButton.Click());

        // Assert
        Assert.True(cancelCalled);
    }

    #endregion

    #region Compress Hint Tests

    [Fact]
    public async Task CompressHint_ShouldRaiseOnCompressRequested_WhenClicked()
    {
        // Arrange - the hint only shows its face once the history is long enough
        for (var i = 0; i < CompressHint.MinMessages; i++)
        {
            _session.AddMessage(new VisualChatMessage { Content = $"message-{i}" });
        }

        var compressRequested = 0;
        var cut = Render<AiChatInput>(parameters => parameters
            .Add(p => p.OnCompressRequested, EventCallback.Factory.Create(this, () => compressRequested++)));

        // Act
        await cut.InvokeAsync(() => cut.Find(".compress-hint").Click());

        // Assert - the input only re-emits the callback, it never talks to the compression path
        Assert.Equal(1, compressRequested);
    }

    #endregion

    #region Open Rules/Skills Tests

    [Fact]
    public async Task OpenRulesButton_CallsVsBridge()
    {
        // Arrange
        _mockVsBridge.Setup(x => x.ExecuteToolAsync(
                BasicEnum.OpenFile,
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VsToolResult());

        var cut = Render<AiChatInput>();

        // Find the rules button by icon
        var buttons = cut.FindAll("button.rz-button");
        var rulesButton = buttons.FirstOrDefault(b => b.InnerHtml.Contains("gavel"));

        // Act
        if (rulesButton != null)
        {
            await cut.InvokeAsync(() => rulesButton.Click());
        }

        // Assert
        _mockVsBridge.Verify(x => x.ExecuteToolAsync(
            BasicEnum.OpenFile,
            It.Is<string>(s => s.Contains(".agents/rules.md")),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task OpenSkillsButton_CallsVsBridge()
    {
        // Arrange
        _mockVsBridge.Setup(x => x.ExecuteToolAsync(
                BasicEnum.OpenFolder,
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VsToolResult());

        var cut = Render<AiChatInput>();

        // Find the skills button by icon
        var buttons = cut.FindAll("button.rz-button");
        var skillsButton = buttons.FirstOrDefault(b => b.InnerHtml.Contains("extension"));

        // Act
        if (skillsButton != null)
        {
            await cut.InvokeAsync(() => skillsButton.Click());
        }

        // Assert
        _mockVsBridge.Verify(x => x.ExecuteToolAsync(
            BasicEnum.OpenFolder,
            It.Is<string>(s => s.Contains(".agents/skills/")),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    #endregion

    #region Mode Change Tests

    [Fact]
    public void ModeDropdown_IsBoundToSessionMode()
    {
        // Arrange
        _session.Mode = AppMode.Chat;

        // Act
        var cut = Render<AiChatInput>();
        var modeDropdown = cut.FindComponent<RadzenDropDown<AppMode>>();

        // Assert - dropdown value should match session mode
        Assert.Equal(AppMode.Chat, modeDropdown.Instance.Value);
    }

    [Fact]
    public void ModeDropdown_ReflectsSessionModeChanges()
    {
        // Arrange
        _session.Mode = AppMode.Chat;
        var cut = Render<AiChatInput>();

        // Act - change session mode
        _session.Mode = AppMode.Agent;
        cut.Render();

        // Assert - dropdown should reflect the change
        var modeDropdown = cut.FindComponent<RadzenDropDown<AppMode>>();
        Assert.Equal(AppMode.Agent, modeDropdown.Instance.Value);
    }

    #endregion

    #region Slash Command / Skill Tests

    [Fact]
    public async Task Slash_ShowsCompressCommand()
    {
        // Arrange
        var cut = Render<AiChatInput>();
        var textarea = cut.Find("textarea.text-input");

        // Act
        await cut.InvokeAsync(() => textarea.Input("/"));

        // Assert
        var hintItems = cut.FindAll(".hint-item");
        Assert.Single(hintItems);
        Assert.Contains(BuiltInCommand.Compress, hintItems[0].TextContent);
    }

    [Fact]
    public async Task Slash_ShowsSkills_InMenu()
    {
        // Arrange
        _mockSkillService.Setup(x => x.GetSkillsMetadataAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new SkillMetadata { Name = "code-review", Description = "Review code quality" },
                new SkillMetadata { Name = "refactor", Description = "Refactoring guide" }
            ]);
        var cut = Render<AiChatInput>();
        var textarea = cut.Find("textarea.text-input");

        // Act
        await cut.InvokeAsync(() => textarea.Input("/"));

        // Assert - compress + 2 skills
        var hintItems = cut.FindAll(".hint-item");
        Assert.Equal(3, hintItems.Count);
        Assert.Contains("code-review", hintItems[1].TextContent);
        Assert.Contains("Review code quality", hintItems[1].TextContent);
    }

    [Fact]
    public async Task Slash_FiltersCommandsAndSkills_ByQuery()
    {
        // Arrange
        _mockSkillService.Setup(x => x.GetSkillsMetadataAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SkillMetadata { Name = "skill-a", Description = "A" }]);
        var cut = Render<AiChatInput>();
        var textarea = cut.Find("textarea.text-input");

        // Act
        await cut.InvokeAsync(() => textarea.Input("/ski"));

        // Assert
        var hintItems = cut.FindAll(".hint-item");
        Assert.Single(hintItems);
        Assert.Contains("skill-a", hintItems[0].TextContent);
    }

    [Fact]
    public async Task Enter_OnSkillCommand_InvokesCommandTriggered_WithSkillPrefix()
    {
        // Arrange
        string? triggered = null;
        _mockSkillService.Setup(x => x.GetSkillsMetadataAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SkillMetadata { Name = "my-skill", Description = "My skill" }]);

        var cut = Render<AiChatInput>(parameters => parameters
            .Add(p => p.CommandTriggered, EventCallback.Factory.Create<string>(this, cmd => triggered = cmd)));
        var textarea = cut.Find("textarea.text-input");

        // Act
        await cut.InvokeAsync(() => textarea.Input("/my-skill"));
        await cut.InvokeAsync(() => textarea.KeyDown("Enter"));

        // Assert
        Assert.Equal($"{AiChatInput.SkillCommandPrefix}my-skill", triggered);
    }

    [Fact]
    public async Task Slash_FindsSkill_BySubstring()
    {
        // Arrange
        _mockSkillService.Setup(x => x.GetSkillsMetadataAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SkillMetadata { Name = "test-skill", Description = "A" }]);
        var cut = Render<AiChatInput>();
        var textarea = cut.Find("textarea.text-input");

        // Act - "skill" является частью имени "test-skill"
        await cut.InvokeAsync(() => textarea.Input("/skill"));

        // Assert
        var hintItems = cut.FindAll(".hint-item");
        Assert.Single(hintItems);
        Assert.Contains("test-skill", hintItems[0].TextContent);
    }

    [Fact]
    public async Task Slash_PrefixMatches_ComeBefore_SubstringMatches()
    {
        // Arrange
        _mockSkillService.Setup(x => x.GetSkillsMetadataAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new SkillMetadata { Name = "my-skill", Description = "A" },
                new SkillMetadata { Name = "skill-helper", Description = "B" }
            ]);
        var cut = Render<AiChatInput>();
        var textarea = cut.Find("textarea.text-input");

        // Act - оба содержат "skill", но skill-helper начинается с него
        await cut.InvokeAsync(() => textarea.Input("/skill"));

        // Assert
        var hintItems = cut.FindAll(".hint-item");
        Assert.Equal(2, hintItems.Count);
        Assert.Contains("skill-helper", hintItems[0].TextContent);
        Assert.Contains("my-skill", hintItems[1].TextContent);
    }

    [Fact]
    public async Task SkillsRefreshedFromDisk_MenuShowsNewSkill()
    {
        // Arrange — скилл появился на диске и пользователь нажал «обновить» в настройках:
        // состав списка меняется без перезагрузки WebView.
        var cut = Render<AiChatInput>();
        _mockSkillService.Setup(x => x.GetSkillsMetadataAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SkillMetadata { Name = "new-skill", Description = "Appeared on disk" }]);

        // Act — событие сервиса, а не повторный рендер
        await cut.InvokeAsync(() =>
        {
            _mockSkillService.Raise(x => x.OnSkillsChanged += null);
            return Task.CompletedTask;
        });

        var textarea = cut.Find("textarea.text-input");
        await cut.InvokeAsync(() => textarea.Input("/new"));

        // Assert
        var hintItems = cut.FindAll(".hint-item");
        Assert.Single(hintItems);
        Assert.Contains("new-skill", hintItems[0].TextContent);
    }

    [Fact]
    public async Task Slash_HidesDisabledSkill_FromMenu()
    {
        // Arrange — скилл отключён в настройках: в слэш-меню его быть не должно,
        // а включённый рядом — остаётся.
        _mockSkillService.Setup(x => x.GetSkillsMetadataAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new SkillMetadata { Name = "enabled-skill", Description = "A" },
                new SkillMetadata { Name = "disabled-skill", Description = "B" }
            ]);
        _mockSkillService.Setup(x => x.IsSkillEnabled("disabled-skill")).Returns(false);
        var cut = Render<AiChatInput>();
        var textarea = cut.Find("textarea.text-input");

        // Act
        await cut.InvokeAsync(() => textarea.Input("/skill"));

        // Assert
        var hintItems = cut.FindAll(".hint-item");
        Assert.Single(hintItems);
        Assert.Contains("enabled-skill", hintItems[0].TextContent);
    }

    [Fact]
    public async Task BuiltinCommand_TakesPriorityOver_SkillWithSameName()
    {
        // Arrange
        _mockSkillService.Setup(x => x.GetSkillsMetadataAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SkillMetadata { Name = BuiltInCommand.Compress, Description = "Duplicate" }]);
        var cut = Render<AiChatInput>();
        var textarea = cut.Find("textarea.text-input");

        // Act
        await cut.InvokeAsync(() => textarea.Input("/"));

        // Assert - only one compress entry with builtin description
        var hintItems = cut.FindAll(".hint-item");
        Assert.Single(hintItems);
        Assert.Contains(SharedResource.CommandCompress, hintItems[0].TextContent);
    }

    [Fact]
    public async Task OnSendClick_AppliesContentFilter_ToFileContent()
    {
        // Arrange
        string? sentMessage = null;

        var rawJson = "[{\"path\":\"test.cs\",\"lines\":[\"code line\"]}]";
        // The formatter's shape for ONE file read in full: raw text, no header, no numbers.
        // The path is printed by the message builder, not by the formatter — see the assert below.
        var formattedContent = "code line" + Environment.NewLine;

        _mockVsBridge.Setup(x => x.ExecuteToolAsync(
                BuiltInToolEnum.ReadFiles,
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VsToolResult { Result = rawJson });

        // Mock filter: formats JSON into the text the model reads (one whole file -> raw text)
        _mockContentFilter.Setup(x => x.Filter(rawJson, BuiltInToolEnum.ReadFiles))
            .Returns(formattedContent);

        var cut = Render<AiChatInput>(parameters => parameters
            .Add(p => p.SendMessage, EventCallback.Factory.Create<OutgoingMessage>(this, msg => sentMessage = msg.Text)));

        var textarea = cut.Find("textarea.text-input");

        // Add a file token
        await cut.InvokeAsync(() => textarea.Input("@"));
        await cut.InvokeAsync(() => textarea.KeyDown("Enter"));

        // Act - send
        await cut.InvokeAsync(() => textarea.KeyDown("Enter"));

        // Assert - filter was called and formatted content was sent
        _mockContentFilter.Verify(x => x.Filter(rawJson, BuiltInToolEnum.ReadFiles), Times.Once);
        // `@file` removes the mention from the input, and a whole-file answer carries no header,
        // so the message builder is the ONLY place the file name can come from. The path is the
        // token's (the mocked solution tree's), NOT the one inside the tool's JSON.
        Assert.Contains("### C:/TestProject/TestFile.cs", sentMessage);
        Assert.Contains("code line", sentMessage);
        Assert.DoesNotContain(rawJson, sentMessage);
        // EXACTLY one header: the builder skips its own when the formatter already printed one, so
        // a failed or empty entry (which the formatter names) is not named twice.
        Assert.Equal(1, sentMessage!.Split("### ").Length - 1);
    }

    [Fact]
    public async Task OnSendClick_FileContentAlreadyNamed_DoesNotRepeatTheHeader()
    {
        // A failed or empty entry is named by the FORMATTER (the error text names no file), so the
        // message builder must not print the path a second time — the model would read two headers
        // for one file and take them for two entries. The formatter's own naming is pinned in
        // `FileContentFormatterTests`; the mock here returns a pre-built string, so what this test
        // exercises is the BUILDER's skip logic.
        string? sentMessage = null;

        var rawJson = "[{\"path\":\"test.cs\",\"error\":\"File doesn't exist.\"}]";
        var formattedContent = "### C:/TestProject/TestFile.cs" + Environment.NewLine +
                               "File doesn't exist." + Environment.NewLine;

        _mockVsBridge.Setup(x => x.ExecuteToolAsync(
                BuiltInToolEnum.ReadFiles,
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VsToolResult { Result = rawJson });

        _mockContentFilter.Setup(x => x.Filter(rawJson, BuiltInToolEnum.ReadFiles))
            .Returns(formattedContent);

        var cut = Render<AiChatInput>(parameters => parameters
            .Add(p => p.SendMessage, EventCallback.Factory.Create<OutgoingMessage>(this, msg => sentMessage = msg.Text)));

        var textarea = cut.Find("textarea.text-input");

        await cut.InvokeAsync(() => textarea.Input("@"));
        await cut.InvokeAsync(() => textarea.KeyDown("Enter"));

        // Act - send
        await cut.InvokeAsync(() => textarea.KeyDown("Enter"));

        // Assert
        Assert.Equal(1, sentMessage!.Split("### ").Length - 1);
        Assert.Contains("File doesn't exist.", sentMessage);
    }

    [Fact]
    public async Task OnSendClick_ContentStartingWithALongerHeader_StillGetsItsOwnHeader()
    {
        // The skip is an EQUALITY test on the first line, not a prefix test: a file whose first line
        // merely STARTS with `### <its own path>` (a `.bak` sibling, a self-referential heading) is
        // not a header for this file, and suppressing the builder's header would make the model
        // attribute the content to the wrong path.
        string? sentMessage = null;

        var rawJson = "[{\"path\":\"test.cs\",\"lines\":[\"### C:/TestProject/TestFile.cs.bak\"]}]";
        var formattedContent = "### C:/TestProject/TestFile.cs.bak" + Environment.NewLine;

        _mockVsBridge.Setup(x => x.ExecuteToolAsync(
                BuiltInToolEnum.ReadFiles,
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VsToolResult { Result = rawJson });

        _mockContentFilter.Setup(x => x.Filter(rawJson, BuiltInToolEnum.ReadFiles))
            .Returns(formattedContent);

        var cut = Render<AiChatInput>(parameters => parameters
            .Add(p => p.SendMessage, EventCallback.Factory.Create<OutgoingMessage>(this, msg => sentMessage = msg.Text)));

        var textarea = cut.Find("textarea.text-input");

        await cut.InvokeAsync(() => textarea.Input("@"));
        await cut.InvokeAsync(() => textarea.KeyDown("Enter"));

        // Act - send
        await cut.InvokeAsync(() => textarea.KeyDown("Enter"));

        // Assert — two headers: the builder's own, then the content's first line
        Assert.Equal(2, sentMessage!.Split("### ").Length - 1);
        Assert.Contains("### C:/TestProject/TestFile.cs", sentMessage);
    }

    [Fact]
    public async Task OnSendClick_ContentWithCrlfHeader_IsNotRepeated()
    {
        // The formatter emits `Environment.NewLine`, which is CRLF on Windows: the first-line
        // comparison must trim the `\r`, or every CRLF answer would get a second header.
        string? sentMessage = null;

        var rawJson = "[{\"path\":\"test.cs\",\"error\":\"File doesn't exist.\"}]";
        var formattedContent = "### C:/TestProject/TestFile.cs\r\nFile doesn't exist.\r\n";

        _mockVsBridge.Setup(x => x.ExecuteToolAsync(
                BuiltInToolEnum.ReadFiles,
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VsToolResult { Result = rawJson });

        _mockContentFilter.Setup(x => x.Filter(rawJson, BuiltInToolEnum.ReadFiles))
            .Returns(formattedContent);

        var cut = Render<AiChatInput>(parameters => parameters
            .Add(p => p.SendMessage, EventCallback.Factory.Create<OutgoingMessage>(this, msg => sentMessage = msg.Text)));

        var textarea = cut.Find("textarea.text-input");

        await cut.InvokeAsync(() => textarea.Input("@"));
        await cut.InvokeAsync(() => textarea.KeyDown("Enter"));

        // Act - send
        await cut.InvokeAsync(() => textarea.KeyDown("Enter"));

        // Assert
        Assert.Equal(1, sentMessage!.Split("### ").Length - 1);
    }

    #endregion

    #region Image Paste Tests

    private const string ValidPngDataUrl =
        "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    [Fact]
    public async Task AddImageFromDataUrl_ValidImage_AddsChip()
    {
        // Arrange
        var cut = Render<AiChatInput>();

        // Act
        await cut.InvokeAsync(() => cut.Instance.AddImageFromDataUrl(ValidPngDataUrl, "shot.png"));

        // Assert - chip with preview; имя больше не текст, а alt картинки
        var chip = cut.Find(".image-chip");
        Assert.NotNull(chip);
        var img = chip.QuerySelector("img");
        Assert.NotNull(img);
        Assert.Equal("shot.png", img.GetAttribute("alt"));
    }

    [Fact]
    public async Task AddImageFromDataUrl_UnsupportedMime_Rejected()
    {
        // Arrange
        var cut = Render<AiChatInput>();

        // Act - svg is not in the supported set
        await cut.InvokeAsync(() => cut.Instance.AddImageFromDataUrl("data:image/svg+xml;base64,PHN2Zz4=", "icon.svg"));

        // Assert
        Assert.Throws<ElementNotFoundException>(() => cut.Find(".image-chip"));
    }

    [Fact]
    public async Task AddImageFromDataUrl_TooLarge_Rejected()
    {
        // Arrange - base64 payload longer than 2 MB * 4/3 chars
        var dataUrl = $"data:image/png;base64,{new string('A', 3_000_000)}";
        var cut = Render<AiChatInput>();

        // Act
        await cut.InvokeAsync(() => cut.Instance.AddImageFromDataUrl(dataUrl, "big.png"));

        // Assert
        Assert.Throws<ElementNotFoundException>(() => cut.Find(".image-chip"));
    }

    [Fact]
    public async Task AddImageFromDataUrl_FifthImage_Rejected()
    {
        // Arrange
        var cut = Render<AiChatInput>();

        // Act - add the allowed four
        for (var i = 0; i < 4; i++)
        {
            await cut.InvokeAsync(() => cut.Instance.AddImageFromDataUrl(ValidPngDataUrl, $"shot{i}.png"));
        }

        // ...and the fifth, which must be rejected
        await cut.InvokeAsync(() => cut.Instance.AddImageFromDataUrl(ValidPngDataUrl, "fifth.png"));

        // Assert - still exactly four chips
        Assert.Equal(4, cut.FindAll(".image-chip").Count);
    }

    [Fact]
    public async Task AddImageFromDataUrl_TotalBudgetExceeded_Rejected()
    {
        // Arrange: два изображения по 1.5 МБ каждое — каждое в пределах MaxImageBytes (2 МБ),
        // но суммарно 3 МБ > MaxTotalImageBytesPerMessage (2 МБ): сессия пишется одним ключом
        // localStorage (квота ~5 МБ), и такой payload е║ не влез бы.
        var oneAndHalfMb = new string('A', 2_000_000); // 2 000 000 * 3/4 = 1.5 МБ декодированных
        var dataUrl = $"data:image/png;base64,{oneAndHalfMb}";
        var cut = Render<AiChatInput>();

        // Act - первая проходит, вторая превышает суммарный бюджет
        await cut.InvokeAsync(() => cut.Instance.AddImageFromDataUrl(dataUrl, "first.png"));
        await cut.InvokeAsync(() => cut.Instance.AddImageFromDataUrl(dataUrl, "second.png"));

        // Assert - только одна картинка принята
        Assert.Single(cut.FindAll(".image-chip"));
    }

    [Fact]
    public async Task Send_WithImageToken_InvokesCallbackWithImages()
    {
        // Arrange
        OutgoingMessage? sent = null;

        var cut = Render<AiChatInput>(parameters => parameters
            .Add(p => p.SendMessage, EventCallback.Factory.Create<OutgoingMessage>(this, msg => sent = msg)));

        var textarea = cut.Find("textarea.text-input");

        await cut.InvokeAsync(() => cut.Instance.AddImageFromDataUrl(ValidPngDataUrl, "shot.png"));
        await cut.InvokeAsync(() => textarea.Input("check this"));

        // Act - press Enter
        await cut.InvokeAsync(() => textarea.KeyDown("Enter"));

        // Assert
        Assert.NotNull(sent);
        Assert.Contains("check this", sent.Text);
        Assert.Single(sent.Images);
        Assert.Equal("image/png", sent.Images[0].MimeType);
        Assert.Equal("shot.png", sent.Images[0].FileName);
    }

    [Fact]
    public async Task RemoveImageToken_RemovesChip()
    {
        // Arrange
        var cut = Render<AiChatInput>();
        await cut.InvokeAsync(() => cut.Instance.AddImageFromDataUrl(ValidPngDataUrl, "shot.png"));
        Assert.NotNull(cut.Find(".image-chip"));

        // Act
        var removeButton = cut.Find(".image-chip .chip-remove");
        await cut.InvokeAsync(() => removeButton.Click());

        // Assert
        Assert.Throws<ElementNotFoundException>(() => cut.Find(".image-chip"));
    }

    #endregion

    #region GetFileIcon Tests

    [Theory]
    [InlineData(".cs", "fa-solid fa-file-code")]
    [InlineData(".razor", "fa-solid fa-bolt")]
    [InlineData(".html", "fa-solid fa-globe")]
    [InlineData(".css", "fa-solid fa-palette")]
    [InlineData(".js", "fa-solid fa-file-code")]
    [InlineData(".json", "fa-solid fa-list-check")]
    [InlineData(".xml", "fa-solid fa-file-lines")]
    [InlineData(".txt", "fa-solid fa-file-lines")]
    [InlineData(".md", "fa-solid fa-book")]
    [InlineData(".png", "fa-solid fa-image")]
    [InlineData(".jpg", "fa-solid fa-image")]
    [InlineData(".dll", "fa-solid fa-gear")]
    [InlineData(".exe", "fa-solid fa-gear")]
    [InlineData(".config", "fa-solid fa-wrench")]
    [InlineData(".csproj", "fa-solid fa-cube")]
    [InlineData(".sln", "fa-solid fa-cube")]
    [InlineData(".unknown", "fa-solid fa-file")]
    public async Task AttachmentChip_ShowsCorrectIcon_ForFileExtension(string extension, string expectedIcon)
    {
        // Arrange
        var fileName = $"Test{extension}";
        _vsCodeContext.SolutionFiles = [$"C:\\path\\{fileName}"];

        var cut = Render<AiChatInput>();
        var textarea = cut.Find("textarea.text-input");

        // Show hints
        await cut.InvokeAsync(() => textarea.Input("@"));

        // Act - select the file
        await cut.InvokeAsync(() => textarea.KeyDown("Enter"));

        // Assert
        var fileChip = cut.Find(".attachment-chip-stub");
        Assert.Equal(expectedIcon, fileChip.GetAttribute("data-icon"));
    }

    #endregion
}
