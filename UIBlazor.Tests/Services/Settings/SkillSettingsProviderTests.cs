namespace UIBlazor.Tests.Services.Settings;

public class SkillSettingsProviderTests
{
    private readonly Mock<ILocalStorageService> _storageMock;
    private readonly SkillSettingsProvider _provider;

    public SkillSettingsProviderTests()
    {
        _storageMock = new Mock<ILocalStorageService>();
        _provider = new SkillSettingsProvider(_storageMock.Object, new LoggerMock<SkillSettingsProvider>());
    }

    [Fact]
    public void IsEnabled_UnknownSkill_IsTrue()
    {
        // Arrange — список хранит только ОТКЛЮЧЁННЫЕ, поэтому всё незнакомое включено
        // (новый скилл на диске работает без визита в настройки).

        // Act & Assert
        Assert.True(_provider.IsEnabled("brand-new-skill"));
    }

    [Fact]
    public async Task SetSkillEnabledAsync_False_DisablesAndSaves()
    {
        // Act
        await _provider.SetSkillEnabledAsync("my-skill", false);

        // Assert
        Assert.False(_provider.IsEnabled("my-skill"));
        Assert.Contains("my-skill", _provider.Current.DisabledSkills);
        _storageMock.Verify(s => s.SetItemAsync("SkillSettings", It.IsAny<SkillOptions>()), Times.Once);
    }

    [Fact]
    public async Task SetSkillEnabledAsync_True_ReEnablesAndRemovesFromDisabled()
    {
        // Arrange
        await _provider.SetSkillEnabledAsync("my-skill", false);

        // Act
        await _provider.SetSkillEnabledAsync("my-skill", true);

        // Assert
        Assert.True(_provider.IsEnabled("my-skill"));
        Assert.Empty(_provider.Current.DisabledSkills);
    }

    [Fact]
    public async Task SetSkillEnabledAsync_IsCaseInsensitive()
    {
        // Arrange — имена скиллов приходят и из frontmatter, и из имени папки;
        // разный регистр не должен давать два разных состояния одного скилла.
        await _provider.SetSkillEnabledAsync("My-Skill", false);

        // Act & Assert
        Assert.False(_provider.IsEnabled("my-skill"));
        Assert.False(_provider.IsEnabled("MY-SKILL"));
    }

    [Fact]
    public async Task SetSkillEnabledAsync_SameSkillTwice_DoesNotDuplicate()
    {
        // Act
        await _provider.SetSkillEnabledAsync("my-skill", false);
        await _provider.SetSkillEnabledAsync("my-skill", false);

        // Assert
        Assert.Single(_provider.Current.DisabledSkills);
    }

    [Fact]
    public async Task SetSkillEnabledAsync_EmptyName_IsIgnored()
    {
        // Act
        await _provider.SetSkillEnabledAsync(string.Empty, false);

        // Assert
        Assert.Empty(_provider.Current.DisabledSkills);
        _storageMock.Verify(s => s.SetItemAsync(It.IsAny<string>(), It.IsAny<SkillOptions>()), Times.Never);
    }

    [Fact]
    public async Task SetSkillEnabledAsync_RaisesOnSaved()
    {
        // Arrange — на OnSaved подписан SystemPromptBuilder: без него кэш промпта
        // остался бы со старым списком скиллов.
        var saved = 0;
        _provider.OnSaved += () => saved++;

        // Act
        await _provider.SetSkillEnabledAsync("my-skill", false);

        // Assert
        Assert.Equal(1, saved);
    }

    [Fact]
    public void IsEnabled_NullDisabledList_DoesNotThrow()
    {
        // Arrange — BaseSettingsProvider копирует загруженный объект ПО СВОЙСТВАМ,
        // поэтому «DisabledSkills: null» в localStorage затрёт инициализатор `= []`.
        // IsEnabled зовётся на каждой сборке промпта и на каждом нажатии клавиши.
        _provider.Current.DisabledSkills = null!;

        // Act & Assert
        Assert.True(_provider.IsEnabled("any-skill"));
    }

    [Fact]
    public async Task ResetAsync_ClearsDisabledList()
    {
        // Arrange
        await _provider.SetSkillEnabledAsync("my-skill", false);

        // Act
        await _provider.ResetAsync();

        // Assert
        Assert.Empty(_provider.Current.DisabledSkills);
        Assert.True(_provider.IsEnabled("my-skill"));
    }
}
