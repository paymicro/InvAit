namespace UIBlazor.Tests.Components.Settings;

/// <summary>
/// Rendering tests for <see cref="SkillsSettingsTab"/>.
/// </summary>
public class SkillsSettingsTabTests : BunitContext
{
    private readonly Mock<ISkillService> _mockSkillService;
    private readonly Mock<ISkillSettingsProvider> _mockSkillSettings;
    private readonly Mock<IVsBridge> _mockVsBridge;
    private readonly SkillOptions _options;

    public SkillsSettingsTabTests()
    {
        _mockSkillService = new Mock<ISkillService>();
        _mockSkillSettings = new Mock<ISkillSettingsProvider>();
        _mockVsBridge = new Mock<IVsBridge>();
        _options = new SkillOptions();

        _mockSkillService.Setup(x => x.GetSkillsMetadataAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        // По умолчанию — как настоящий провайдер: всё, чего нет в списке отключённых, включено.
        _mockSkillSettings.Setup(x => x.Current).Returns(_options);
        _mockSkillSettings.Setup(x => x.IsEnabled(It.IsAny<string>()))
            .Returns<string>(name => !_options.DisabledSkills.Contains(name));
        _mockSkillSettings.Setup(x => x.SetSkillEnabledAsync(It.IsAny<string>(), It.IsAny<bool>()))
            .Returns(Task.CompletedTask);
        _mockSkillService.Setup(x => x.RefreshCacheAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        // Moq отдаёт null для Task<VsToolResult>: без этой настройки любой клик по кнопке
        // открытия файла падал бы NRE на result.Success.
        _mockVsBridge.Setup(x => x.ExecuteToolAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VsToolResult { Success = true, Result = "Opened" });
        Services.AddSingleton(new LoggerMock<SkillsSettingsTab>());

        Services.AddSingleton(_mockSkillService.Object);
        Services.AddSingleton(_mockSkillSettings.Object);
        Services.AddSingleton(_mockVsBridge.Object);
        Services.AddRadzenComponents();
        Services.AddSingleton<Radzen.NotificationService>();

        var mockJsRuntime = new Mock<IJSRuntime>();
        mockJsRuntime
            .Setup(x => x.InvokeAsync<IJSObjectReference>(It.IsAny<string>(), It.IsAny<object[]>()))
            .ReturnsAsync((IJSObjectReference?)null!);
        mockJsRuntime
            .Setup(x => x.InvokeAsync<IJSObjectReference>(It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<object[]>()))
            .ReturnsAsync((IJSObjectReference?)null!);
        Services.AddSingleton(mockJsRuntime.Object);
        Services.AddSingleton(new UiErrorLogger(new SilentJsRuntime()));

        JSInterop.SetupVoid("Radzen.preventArrows", _ => true);
    }

    [Fact]
    public void NoSkills_ShowsEmptyState()
    {
        // Act
        var cut = Render<SkillsSettingsTab>();

        // Assert
        Assert.Contains(SharedResource.NoSkills, cut.Markup);
    }

    [Fact]
    public async Task FirstOpen_WhileLoading_ShowsSpinnerInsteadOfEmptyState()
    {
        // Arrange — хост ещё не ответил: без спиннера пользователь на пару секунд
        // видел «скиллов нет» и только потом настоящий список.
        var pending = new TaskCompletionSource<List<SkillMetadata>>();
        _mockSkillService.Setup(x => x.GetSkillsMetadataAsync(It.IsAny<CancellationToken>()))
            .Returns(pending.Task);

        // Act — рендер на момент, когда задача ещё в пути
        var cut = Render<SkillsSettingsTab>();

        // Assert
        Assert.NotEmpty(cut.FindAll("i.fa-sync.fa-spin"));
        Assert.DoesNotContain(SharedResource.NoSkills, cut.Markup);

        pending.SetResult([new SkillMetadata { Name = "code-review", Description = "Review code quality" }]);

        await cut.WaitForAssertionAsync(() => Assert.Contains("code-review", cut.Markup));
        Assert.Empty(cut.FindAll("i.fa-sync.fa-spin"));
    }

    [Fact]
    public async Task ManualRefresh_ShowsSpinner_UntilTheListArrives()
    {
        // Arrange — спиннер на ручном обновлении — то же состояние, что и первая загрузка.
        var pending = new TaskCompletionSource<List<SkillMetadata>>();
        _mockSkillService.Setup(x => x.RefreshCacheAsync(It.IsAny<CancellationToken>()))
            .Returns(pending.Task);
        var cut = Render<SkillsSettingsTab>();

        // Act
        cut.Find($"button[title='{SharedResource.RefreshSkills}']").Click();

        // Assert
        Assert.NotEmpty(cut.FindAll("i.fa-sync.fa-spin"));
        Assert.DoesNotContain(SharedResource.NoSkills, cut.Markup);

        pending.SetResult([new SkillMetadata { Name = "fresh-skill", Description = "Appeared on disk" }]);

        await cut.WaitForAssertionAsync(() => Assert.Contains("fresh-skill", cut.Markup));
        Assert.Empty(cut.FindAll("i.fa-sync.fa-spin"));
    }

    [Fact]
    public async Task RefreshDuringTheFirstLoad_KeepsSpinnerUntilBothFinish()
    {
        // Arrange — два наложившихся обновления: булев флаг погасил бы спиннер, когда ответит
        // первое, хотя второе ещё в пути. Поэтому счётчик.
        var firstLoad = new TaskCompletionSource<List<SkillMetadata>>();
        var refresh = new TaskCompletionSource<List<SkillMetadata>>();
        _mockSkillService.Setup(x => x.GetSkillsMetadataAsync(It.IsAny<CancellationToken>()))
            .Returns(firstLoad.Task);
        _mockSkillService.Setup(x => x.RefreshCacheAsync(It.IsAny<CancellationToken>()))
            .Returns(refresh.Task);
        var cut = Render<SkillsSettingsTab>();

        // Act — первая загрузка ещё идёт, пользователь жмёт обновление
        cut.Find($"button[title='{SharedResource.RefreshSkills}']").Click();
        firstLoad.SetResult([new SkillMetadata { Name = "stale", Description = "Answered first" }]);

        // Assert — второе обновление ещё в пути, спиннер на месте. Круг через диспетчер, а не
        // Task.Yield: FindAll не заставляет перерисовать, и на старом маркапе ассерт прошёл бы
        // даже у сломанного компонента.
        await cut.InvokeAsync(() => { });
        Assert.NotEmpty(cut.FindAll("i.fa-sync.fa-spin"));

        refresh.SetResult([new SkillMetadata { Name = "fresh", Description = "Answered second" }]);
        await cut.WaitForAssertionAsync(() => Assert.Contains("fresh", cut.Markup));
        Assert.Empty(cut.FindAll("i.fa-sync.fa-spin"));
    }

    [Fact]
    public void WithSkills_RendersNameAndDescription()
    {
        // Arrange
        _mockSkillService.Setup(x => x.GetSkillsMetadataAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SkillMetadata { Name = "code-review", Description = "Review code quality" }]);

        // Act
        var cut = Render<SkillsSettingsTab>();

        // Assert
        Assert.Contains("code-review", cut.Markup);
        Assert.Contains("Review code quality", cut.Markup);
        Assert.DoesNotContain(SharedResource.NoSkills, cut.Markup);
    }

    [Fact]
    public void DisabledSkill_IsStillListed()
    {
        // Arrange — отключённый скилл обязан остаться в списке, иначе включить его обратно нечем.
        _options.DisabledSkills.Add("code-review");
        _mockSkillService.Setup(x => x.GetSkillsMetadataAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SkillMetadata { Name = "code-review", Description = "Review code quality" }]);

        // Act
        var cut = Render<SkillsSettingsTab>();

        // Assert
        Assert.Contains("code-review", cut.Markup);
    }

    [Fact]
    public void RefreshButton_ReloadsSkillsFromDisk()
    {
        // Arrange — кнопка ищется по title, а не по порядку: новая кнопка в шапке
        // не должна молча ломать тест.
        _mockSkillService.Setup(x => x.RefreshCacheAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SkillMetadata { Name = "fresh-skill", Description = "Appeared on disk" }]);
        var cut = Render<SkillsSettingsTab>();
        _mockSkillService.Invocations.Clear();

        // Act
        cut.Find($"button[title='{SharedResource.RefreshSkills}']").Click();

        // Assert — список берётся из возврата RefreshCacheAsync, второго чтения нет
        _mockSkillService.Verify(x => x.RefreshCacheAsync(It.IsAny<CancellationToken>()), Times.Once);
        _mockSkillService.Verify(x => x.GetSkillsMetadataAsync(It.IsAny<CancellationToken>()), Times.Never);
        Assert.Contains("fresh-skill", cut.Markup);
    }

    [Fact]
    public void NoOpenFolderButton_OnlyTheRefreshOne()
    {
        // Arrange — скиллы лежат в РАЗНЫХ папках (локальные в решении, глобальные в
        // ~/.agents/skills), поэтому общей кнопки «открыть папку» быть не должно.
        _mockSkillService.Setup(x => x.GetSkillsMetadataAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SkillMetadata { Name = "code-review", Description = "Desc", FilePath = "C:/repo/skills/code-review/SKILL.md" }]);

        // Act
        var cut = Render<SkillsSettingsTab>();

        // Assert — в шапке только обновление, ни одной кнопки OpenFolder
        Assert.Empty(cut.FindAll($"button[title='{SharedResource.OpenSkills}']"));
        Assert.Single(cut.FindAll($"button[title='{SharedResource.RefreshSkills}']"));
    }

    [Fact]
    public void OpenSkillFileButton_OpensThatSkillsFile()
    {
        // Arrange — путь АБСОЛЮТНЫЙ и приходит из метаданных: папку по имени не угадать.
        const string skillPath = "C:/repo/skills/code-review/SKILL.md";
        _mockSkillService.Setup(x => x.GetSkillsMetadataAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SkillMetadata { Name = "code-review", Description = "Desc", FilePath = skillPath }]);
        var cut = Render<SkillsSettingsTab>();

        // Act
        cut.Find($"button[title='{SharedResource.OpenSkillFile}']").Click();

        // Assert — open_existing_file, а НЕ open_file: путь взят из кеша, а VS Code-хост
        // в open_file создаёт файл, если его нет (воскрешение удалённого скилла).
        _mockVsBridge.Verify(x => x.ExecuteToolAsync(BasicEnum.OpenExistingFile, skillPath, It.IsAny<CancellationToken>()), Times.Once);
        _mockVsBridge.Verify(x => x.ExecuteToolAsync(BasicEnum.OpenFile, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void OpenSkillFileButton_EachRowOpensItsOwnFile()
    {
        // Arrange — две строки: клик по второй обязан открыть файл ВТОРОГО скилла,
        // а не первого (кнопки идут в одном порядке со списком).
        const string firstPath = "C:/repo/skills/code-review/SKILL.md";
        const string secondPath = "C:/Users/me/.agents/skills/deploy/SKILL.md";
        _mockSkillService.Setup(x => x.GetSkillsMetadataAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new SkillMetadata { Name = "code-review", Description = "Desc 1", FilePath = firstPath },
                new SkillMetadata { Name = "deploy", Description = "Desc 2", FilePath = secondPath },
            ]);
        var cut = Render<SkillsSettingsTab>();

        // Act
        var buttons = cut.FindAll($"button[title='{SharedResource.OpenSkillFile}']");
        Assert.Equal(2, buttons.Count);
        buttons[1].Click();

        // Assert
        _mockVsBridge.Verify(x => x.ExecuteToolAsync(BasicEnum.OpenExistingFile, secondPath, It.IsAny<CancellationToken>()), Times.Once);
        _mockVsBridge.Verify(x => x.ExecuteToolAsync(BasicEnum.OpenExistingFile, firstPath, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void OpenSkillFileButton_FailureShowsNotification()
    {
        // Arrange — файл могли удалить, пока метаданные лежали в кеше: молчаливый
        // отказ читается как «кнопка не работает».
        const string skillPath = "C:/repo/skills/code-review/SKILL.md";
        _mockSkillService.Setup(x => x.GetSkillsMetadataAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SkillMetadata { Name = "code-review", Description = "Desc", FilePath = skillPath }]);
        _mockVsBridge.Setup(x => x.ExecuteToolAsync(BasicEnum.OpenExistingFile, skillPath, It.IsAny<CancellationToken>()))
            .ReturnsAsync(VsToolResult.Failed(BasicEnum.OpenExistingFile, "File not found"));
        var cut = Render<SkillsSettingsTab>();
        var notification = cut.Services.GetRequiredService<Radzen.NotificationService>();

        // Act
        cut.Find($"button[title='{SharedResource.OpenSkillFile}']").Click();

        // Assert
        Assert.Contains(notification.Messages, m => m.Severity == NotificationSeverity.Error);
    }

    [Fact]
    public void SkillWithoutFilePath_HasNoOpenButton()
    {
        // Arrange — старый хост (или мок) может не отдать путь: кнопка, открывающая
        // пустой путь, хуже её отсутствия.
        _mockSkillService.Setup(x => x.GetSkillsMetadataAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SkillMetadata { Name = "code-review", Description = "Desc" }]);

        // Act
        var cut = Render<SkillsSettingsTab>();

        // Assert
        Assert.Contains("code-review", cut.Markup);
        Assert.Empty(cut.FindAll($"button[title='{SharedResource.OpenSkillFile}']"));
    }

    [Fact]
    public void LoadFailure_ShowsErrorInsteadOfEmptyState()
    {
        // Arrange — хост не ответил: «Добавьте файл *SKILL.md» было бы враньём
        // о причине.
        _mockSkillService.Setup(x => x.GetSkillsMetadataAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("host is down"));

        // Act
        var cut = Render<SkillsSettingsTab>();

        // Assert
        Assert.Contains(SharedResource.SkillsLoadFailed, cut.Markup);
        Assert.DoesNotContain(SharedResource.NoSkills, cut.Markup);
    }

    [Fact]
    public void TogglingCheckbox_DisablesSkill()
    {
        // Arrange
        _mockSkillService.Setup(x => x.GetSkillsMetadataAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SkillMetadata { Name = "code-review", Description = "Review code quality" }]);
        var cut = Render<SkillsSettingsTab>();

        // Act — клик по чекбоксу снимает галочку
        cut.Find(".rz-chkbox-box").Click();

        // Assert
        _mockSkillSettings.Verify(x => x.SetSkillEnabledAsync("code-review", false), Times.Once);
    }
}
