namespace UIBlazor.Tests.Services;

/// <summary>
/// <see cref="SessionStore"/> — тонкий слой над мостом: четыре действия <c>session_*</c> и
/// разбор их ответов. Здесь держится то, что иначе видно только в живом продукте: payload
/// <c>session_save</c> несёт id и готовый JSON, а сбой хоста не превращается в исключение.
/// </summary>
public class SessionStoreTests
{
    private const string Id = "session_2026-01-02T03:04:05_abcdef";

    private readonly Mock<IVsBridge> _bridge = new();
    private readonly SessionStore _store;

    public SessionStoreTests()
    {
        _store = new SessionStore(_bridge.Object, new LoggerMock<SessionStore>());
    }

    private void SetupHost(string action, bool success, string payload)
        => _bridge
            .Setup(b => b.ExecuteToolAsync(action, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VsToolResult { Name = action, Success = success, Result = payload, ErrorMessage = success ? string.Empty : payload });

    [Fact]
    public async Task SaveAsync_SendsIdAndJsonInOnePayload()
    {
        SetupHost(BasicEnum.SessionSave, true, SessionFileProtocol.OkPayload);

        var saved = await _store.SaveAsync(Id, "{\"messages\":[]}");

        Assert.True(saved);
        _bridge.Verify(b => b.ExecuteToolAsync(
            BasicEnum.SessionSave,
            It.Is<string?>(p => p!.Contains(Id, StringComparison.Ordinal) && p.Contains("messages", StringComparison.Ordinal)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SaveAsync_HostRefuses_ReturnsFalseInsteadOfThrowing()
    {
        // Сбой записи — это не авария приложения: вызывающий (autosave) оставит сессию «грязной».
        SetupHost(BasicEnum.SessionSave, false, "Error saving session: disk full");

        var saved = await _store.SaveAsync(Id, "{}");

        Assert.False(saved);
    }

    [Fact]
    public async Task LoadAsync_ReturnsTheHostPayload()
    {
        SetupHost(BasicEnum.SessionLoad, true, "{\"messages\":[{\"content\":\"hi\"}]}");

        var loaded = await _store.LoadAsync(Id);

        Assert.Equal(SessionLoadStatus.Ok, loaded.Status);
        Assert.Equal("{\"messages\":[{\"content\":\"hi\"}]}", loaded.Json);
        _bridge.Verify(b => b.ExecuteToolAsync(BasicEnum.SessionLoad, Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task LoadAsync_MissingSession_ReportsNotFound()
    {
        // «Не найдена» и «не прочиталась» — разные ответы: по первому вызывающий удаляет
        // сессию, по второму — нет.
        SetupHost(BasicEnum.SessionLoad, false, "Session 'x' not found.");

        Assert.Equal(SessionLoadStatus.NotFound, (await _store.LoadAsync(Id)).Status);
    }

    [Fact]
    public async Task LoadAsync_ReadFailure_ReportsErrorNotNotFound()
    {
        // Файл, занятый другим хостом, или сбой IO не должны выглядеть «сессии нет»:
        // иначе список сессий снесёт живой файл.
        SetupHost(BasicEnum.SessionLoad, false, "Error reading session 'x': sharing violation");

        Assert.Equal(SessionLoadStatus.Error, (await _store.LoadAsync(Id)).Status);
    }

    [Fact]
    public async Task DeleteAsync_SendsTheBareId()
    {
        SetupHost(BasicEnum.SessionDelete, true, SessionFileProtocol.OkPayload);

        await _store.DeleteAsync(Id);

        _bridge.Verify(b => b.ExecuteToolAsync(BasicEnum.SessionDelete, Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ListIdsAsync_ParsesTheJsonArray()
    {
        SetupHost(BasicEnum.SessionList, true, "[\"session_a\",\"session_b\"]");

        var ids = await _store.ListIdsAsync();

        Assert.Equal(["session_a", "session_b"], ids);
    }

    [Fact]
    public async Task ListIdsAsync_EmptyPayload_IsAnEmptyList()
    {
        SetupHost(BasicEnum.SessionList, true, string.Empty);

        Assert.Empty(await _store.ListIdsAsync());
    }

    [Fact]
    public async Task ListIdsAsync_GarbagePayload_IsNullNotAThrow()
    {
        // Битый ответ хоста не должен валить список сессий, но и «пустым списком» он быть
        // не может: миграция по пустому списку решила бы, что файлов нет, и перезаписала бы
        // свежий файл старыми байтами. null — «список неизвестен».
        SetupHost(BasicEnum.SessionList, true, "not json");

        Assert.Null(await _store.ListIdsAsync());
    }

    [Fact]
    public async Task ListIdsAsync_HostRefusal_IsNullNotAnEmptyList()
    {
        // Отказ хоста — тоже «список неизвестен», а не «сессий нет».
        SetupHost(BasicEnum.SessionList, false, "boom");

        Assert.Null(await _store.ListIdsAsync());
    }
}
