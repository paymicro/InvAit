namespace UIBlazor.Tests.Services;

/// <summary>
/// Воркспейс сессии: штамповка из контекста IDE, «первый известный путь побеждает»,
/// оповещение <see cref="IChatService.WorkspaceChanged"/> и перенос значения в листинг.
/// </summary>
public partial class ChatServiceTests
{
    private const string WorkspaceA = @"C:\Repo\A";
    private const string WorkspaceB = @"C:\Repo\B";

    private static Mock<IContextService> ContextMock(string? solutionPath)
    {
        var context = new Mock<IContextService>();
        context.SetupGet(c => c.CurrentContext).Returns(solutionPath is null
            ? null
            : new VsContext { SolutionPath = solutionPath });
        return context;
    }

    private ChatService CreateChatServiceWithContext(IContextService contextService)
    {
        return new ChatService(
            new HttpClient(),
            _profileManagerMock.Object,
            Mock.Of<ISystemPromptBuilder>(),
            _localStorageMock.Object,
            _sessionStoreMock.Object,
            new LoggerMock<IChatService>(),
            _toolManagerMock.Object,
            Mock.Of<IContentFilter>(),
            _commonSettingsProvider.Object,
            contextService)
        {
            AutosaveDelay = TimeSpan.FromSeconds(30)
        };
    }

    /// <summary>
    /// Контекст IDE приходит ПОСЛЕ ui_ready, то есть уже после того, как сессия создана:
    /// пустая сессия обязана получить папку в момент прихода контекста.
    /// </summary>
    [Fact]
    public void ContextArrivesAfterUiReady_StampsWorkspaceOnEmptySession()
    {
        var context = new Mock<IContextService>();
        context.SetupGet(c => c.CurrentContext).Returns((VsContext?)null);
        var service = CreateChatServiceWithContext(context.Object);
        service.Initialize();

        Assert.Equal(string.Empty, service.Session.Workspace);

        // Контекст пришёл позже.
        context.SetupGet(c => c.CurrentContext).Returns(new VsContext { SolutionPath = WorkspaceA });
        context.Raise(c => c.OnContextChanged += null);

        Assert.Equal(WorkspaceA, service.Session.Workspace);
    }

    [Fact]
    public void ContextArrives_AfterFirstMessage_DoesNotStamp()
    {
        // Работа началась без папки — переписывать историю задним числом нельзя.
        var context = new Mock<IContextService>();
        context.SetupGet(c => c.CurrentContext).Returns((VsContext?)null);
        var service = CreateChatServiceWithContext(context.Object);
        service.Initialize();

        service.Session.AddMessage(new VisualChatMessage { Content = "hello" });

        context.SetupGet(c => c.CurrentContext).Returns(new VsContext { SolutionPath = WorkspaceA });
        context.Raise(c => c.OnContextChanged += null);

        Assert.Equal(string.Empty, service.Session.Workspace);
    }

    [Fact]
    public async Task NewSession_TakesWorkspaceFromAlreadyKnownContext()
    {
        // Контекст уже известен к моменту создания сессии — штамповка идёт в сеттере Session.
        var service = CreateChatServiceWithContext(ContextMock(WorkspaceA).Object);
        service.Initialize();

        await service.NewSessionAsync();

        Assert.Equal(WorkspaceA, service.Session.Workspace);
    }

    [Fact]
    public void ContextChange_DoesNotOverwriteExistingWorkspace()
    {
        // Сессия, начатая в A и продолженная в B, остаётся «сессией из A».
        var context = new Mock<IContextService>();
        context.SetupGet(c => c.CurrentContext).Returns(new VsContext { SolutionPath = WorkspaceA });
        var service = CreateChatServiceWithContext(context.Object);
        service.Initialize();

        Assert.Equal(WorkspaceA, service.Session.Workspace);

        context.SetupGet(c => c.CurrentContext).Returns(new VsContext { SolutionPath = WorkspaceB });
        context.Raise(c => c.OnContextChanged += null);

        Assert.Equal(WorkspaceA, service.Session.Workspace);
    }

    [Fact]
    public async Task LoadedSession_KeepsItsOwnWorkspace()
    {
        // Файл говорит A, контекст IDE — B: побеждает файл.
        const string id = "session_2025-01-01T00:00:00";
        var stored = new ConversationSession { Id = id, Workspace = WorkspaceA };
        stored.SetMessages([new VisualChatMessage { Content = "old work" }]);
        _sessionStoreMock.Setup(s => s.ListIdsAsync()).ReturnsAsync([id]);
        _sessionStoreMock.Setup(s => s.LoadAsync(id)).ReturnsAsync(SessionLoadResult.Ok(JsonSerializer.Serialize(stored)));

        var service = CreateChatServiceWithContext(ContextMock(WorkspaceB).Object);
        service.Initialize();

        await service.LoadSessionAsync(id);

        Assert.Equal(WorkspaceA, service.Session.Workspace);
    }

    [Fact]
    public void CurrentWorkspace_IsNormalized()
    {
        var service = CreateChatServiceWithContext(ContextMock(@"  C:\Repo\A\  ").Object);

        Assert.Equal(WorkspaceA, service.CurrentWorkspace);
    }

    [Fact]
    public void CurrentWorkspace_NoContext_IsEmpty()
    {
        var service = CreateChatServiceWithContext(ContextMock(null).Object);

        Assert.Equal(string.Empty, service.CurrentWorkspace);
    }

    [Fact]
    public void WorkspaceChanged_RaisedOncePerRealChange()
    {
        // Контекст пушится на каждое переключение документа: повтор того же пути события не даёт.
        var context = new Mock<IContextService>();
        context.SetupGet(c => c.CurrentContext).Returns(new VsContext { SolutionPath = WorkspaceA });
        var service = CreateChatServiceWithContext(context.Object);
        service.Initialize();

        var raised = 0;
        service.WorkspaceChanged += () => raised++;

        context.Raise(c => c.OnContextChanged += null);
        Assert.Equal(0, raised);

        // Тот же путь с хвостовым разделителем — тоже не изменение.
        context.SetupGet(c => c.CurrentContext).Returns(new VsContext { SolutionPath = WorkspaceA + @"\" });
        context.Raise(c => c.OnContextChanged += null);
        Assert.Equal(0, raised);

        // Тот же каталог с ДРУГИМИ разделителями и регистром (VS Code отдаёт C:/Repo/A) — тоже.
        context.SetupGet(c => c.CurrentContext).Returns(new VsContext { SolutionPath = "c:/repo/a" });
        context.Raise(c => c.OnContextChanged += null);
        Assert.Equal(0, raised);

        context.SetupGet(c => c.CurrentContext).Returns(new VsContext { SolutionPath = WorkspaceB });
        context.Raise(c => c.OnContextChanged += null);
        Assert.Equal(1, raised);
    }

    [Fact]
    public async Task GetRecentSessionsAsync_ReportsWorkspace()
    {
        const string id = "session_2025-01-01T00:00:00";
        var stored = new ConversationSession { Id = id, Workspace = WorkspaceA };
        stored.SetMessages([new VisualChatMessage { Content = "work" }]);
        _sessionStoreMock.Setup(s => s.ListIdsAsync()).ReturnsAsync([id]);
        _sessionStoreMock.Setup(s => s.LoadAsync(id)).ReturnsAsync(SessionLoadResult.Ok(JsonSerializer.Serialize(stored)));

        var summaries = await CreateChatServiceWithContext(ContextMock(WorkspaceB).Object).GetRecentSessionsAsync(5);

        var summary = Assert.Single(summaries);
        Assert.Equal(WorkspaceA, summary.Workspace);
    }

    [Fact]
    public async Task UpdateSessionCache_CarriesWorkspace()
    {
        // Кэш обязан следовать за сессией, иначе пикер покажет строку без папки.
        var service = CreateChatServiceWithContext(ContextMock(WorkspaceA).Object);
        service.Initialize();

        // Первый листинг — пустой: он и создаёт кэш.
        Assert.Empty(await service.GetRecentSessionsAsync(5));

        service.Session.AddMessage(new VisualChatMessage { Content = "work" });
        await service.SaveSessionAsync();

        var summary = Assert.Single(await service.GetRecentSessionsAsync(5));
        Assert.Equal(WorkspaceA, summary.Workspace);
    }
}
