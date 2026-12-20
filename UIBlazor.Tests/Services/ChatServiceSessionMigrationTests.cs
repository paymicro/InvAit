namespace UIBlazor.Tests.Services;

/// <summary>
/// Одноразовый перенос сессий из localStorage в файлы.
/// <para>
/// Инвариант, который здесь держится: ключ удаляется ТОЛЬКО после успешной записи файла. Сбой
/// записи оставляет старую копию на месте — данные не теряются ни в одном из исходов, а
/// следующий запуск повторит попытку.
/// </para>
/// </summary>
public partial class ChatServiceTests
{
    private const string LegacyId = "session_2026-01-01T00:00:00_aaaa";
    private const string LegacyJson = "{\"messages\":[{\"content\":\"old work\"}]}";

    private void SetupLegacyKey(string id, string? json)
    {
        _localStorageMock.Setup(ls => ls.GetAllKeysAsync()).ReturnsAsync([id]);
        _localStorageMock.Setup(ls => ls.TryGetRawItemAsync(id))
            .ReturnsAsync(string.IsNullOrEmpty(json) ? StorageRawItem.Absent() : StorageRawItem.Ok(json));
    }

    [Fact]
    public async Task LegacySession_IsCopiedToAFile_AndRemovedFromLocalStorage()
    {
        SetupLegacyKey(LegacyId, LegacyJson);
        var saved = new List<(string Id, string Json)>();
        _sessionStoreMock
            .Setup(s => s.SaveAsync(It.IsAny<string>(), It.IsAny<string>()))
            .Callback<string, string>((id, json) => saved.Add((id, json)))
            .ReturnsAsync(true);

        var service = CreateChatService();
        await service.LoadLastSessionOrGenerateNewAsync();

        var write = Assert.Single(saved);
        Assert.Equal(LegacyId, write.Id);
        // Переносятся БАЙТЫ, а не модель: файл — ровно то, что лежало в ключе.
        Assert.Equal(LegacyJson, write.Json);
        _localStorageMock.Verify(ls => ls.RemoveItemAsync(LegacyId), Times.Once);
    }

    [Fact]
    public async Task LegacySession_WriteFailure_KeepsTheKeyAndRetriesOnTheNextCall()
    {
        // Сбой записи файла не имеет права стоить пользователю сессии: ключ остаётся, и
        // следующий вызов повторяет попытку — а не считает миграцию состоявшейся.
        SetupLegacyKey(LegacyId, LegacyJson);
        var failing = true;
        _sessionStoreMock
            .Setup(s => s.SaveAsync(It.IsAny<string>(), It.IsAny<string>()))
            .Returns(() => Task.FromResult(!failing));

        var service = CreateChatService();
        await service.LoadLastSessionOrGenerateNewAsync();
        _localStorageMock.Verify(ls => ls.RemoveItemAsync(It.IsAny<string>()), Times.Never);

        // Act — второй вызов, теперь запись успешна.
        failing = false;
        await service.LoadLastSessionOrGenerateNewAsync();

        // Assert — сессия перенесена и ключ убран.
        _sessionStoreMock.Verify(s => s.SaveAsync(LegacyId, LegacyJson), Times.Exactly(2));
        _localStorageMock.Verify(ls => ls.RemoveItemAsync(LegacyId), Times.Once);
    }

    [Fact]
    public async Task LegacySession_ReadFailure_KeepsTheKey()
    {
        // «Прочитать не удалось» — НЕ «ключа нет»: удалить его здесь значило бы потерять
        // сессию из-за одного сбоя interop.
        _localStorageMock.Setup(ls => ls.GetAllKeysAsync()).ReturnsAsync([LegacyId]);
        _localStorageMock.Setup(ls => ls.TryGetRawItemAsync(LegacyId)).ReturnsAsync(StorageRawItem.Error());

        var service = CreateChatService();
        await service.LoadLastSessionOrGenerateNewAsync();

        _sessionStoreMock.Verify(s => s.SaveAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _localStorageMock.Verify(ls => ls.RemoveItemAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task LegacySession_FileAlreadyExists_IsNotOverwrittenByTheStaleKey()
    {
        // Проход 1 записал файл, но не успел удалить ключ; пользователь работал в сессии —
        // файл ушёл вперёд. Повторный проход не имеет права вернуть его к старым байтам.
        SetupLegacyKey(LegacyId, LegacyJson);
        _sessionStoreMock.Setup(s => s.ListIdsAsync()).ReturnsAsync([LegacyId]);

        var service = CreateChatService();
        await service.LoadLastSessionOrGenerateNewAsync();

        _sessionStoreMock.Verify(s => s.SaveAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _localStorageMock.Verify(ls => ls.RemoveItemAsync(LegacyId), Times.Once);
    }

    [Fact]
    public async Task LegacySession_ListFailure_DoesNotWriteAnyFile()
    {
        // Список файлов НЕ ПОЛУЧЕН (null) — это не «файлов нет». Записать в таком состоянии
        // значило бы открыть перезапись свежего файла старыми байтами из ключа.
        SetupLegacyKey(LegacyId, LegacyJson);
        _sessionStoreMock.Setup(s => s.ListIdsAsync()).ReturnsAsync((List<string>?)null);

        var service = CreateChatService();
        await service.LoadLastSessionOrGenerateNewAsync();

        _sessionStoreMock.Verify(s => s.SaveAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _localStorageMock.Verify(ls => ls.RemoveItemAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task LegacySession_EmptyValue_IsDroppedWithoutAFile()
    {
        // Ключ есть, а значения нет — переносить нечего, пустышка не должна стать пустым файлом.
        SetupLegacyKey(LegacyId, null);

        var service = CreateChatService();
        await service.LoadLastSessionOrGenerateNewAsync();

        _sessionStoreMock.Verify(s => s.SaveAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _localStorageMock.Verify(ls => ls.RemoveItemAsync(LegacyId), Times.Once);
    }

    [Fact]
    public async Task Migration_RunsOncePerService_NotOnEveryCall()
    {
        // Миграция идемпотентна, но перечислять ключи localStorage на каждый вход незачем:
        // после успешного прохода их там уже нет.
        //
        // Два РАЗНЫХ входа, а не дважды один: GetRecentSessionsAsync отвечает из кэша на втором
        // вызове и до миграции не доходит — такой тест прошёл бы и без флага.
        SetupLegacyKey(LegacyId, LegacyJson);
        _sessionStoreMock
            .Setup(s => s.SaveAsync(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(true);

        var service = CreateChatService();
        await service.GetRecentSessionsAsync(5);
        await service.LoadSessionAsync(LegacyId);

        _localStorageMock.Verify(ls => ls.GetAllKeysAsync(), Times.Once);
    }

    [Fact]
    public async Task Migration_StorageFailure_IsRetriedOnTheNextCall()
    {
        // Хранилище отказало на перечислении ключей — это не «миграция уже была»: следующий
        // вызов обязан попробовать снова, иначе сессии остались бы в localStorage навсегда.
        var attempts = 0;
        _localStorageMock
            .Setup(ls => ls.GetAllKeysAsync())
            .Returns(() =>
            {
                attempts++;
                return attempts == 1
                    ? Task.FromException<List<string>>(new InvalidOperationException("storage down"))
                    : Task.FromResult<List<string>>([]);
            });

        var service = CreateChatService();
        await service.LoadLastSessionOrGenerateNewAsync();
        await service.LoadLastSessionOrGenerateNewAsync();

        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task WaitingCaller_RetriesWhenTheRunningPassFailed()
    {
        // Ожидающий не имеет права вернуться, как будто миграция состоялась: если идущий
        // проход не довёл дело до конца, его сессия так и осталась бы в localStorage.
        var release = new TaskCompletionSource<List<string>>();
        var calls = 0;
        _localStorageMock
            .Setup(ls => ls.GetAllKeysAsync())
            .Returns(() =>
            {
                // Первый проход падает, второй — пустой список (миграция завершена).
                return Interlocked.Increment(ref calls) == 1
                    ? release.Task
                    : Task.FromResult<List<string>>([]);
            });

        var service = CreateChatService();
        var first = service.LoadLastSessionOrGenerateNewAsync();
        var second = service.LoadLastSessionOrGenerateNewAsync();

        release.SetException(new InvalidOperationException("storage down"));
        await Task.WhenAll(first, second);

        // Второй вызов не повис на упавшем проходе и попробовал сам.
        Assert.Equal(2, Volatile.Read(ref calls));
    }

    [Fact]
    public async Task ConcurrentCallers_RunTheMigrationOnce()
    {
        // Список сессий рисуется на OnInitializedAsync, а пользователь уже кликает по строке:
        // два прохода подряд записали бы одни и те же файлы дважды и дважды удаляли бы ключи.
        var release = new TaskCompletionSource<List<string>>();
        var calls = 0;
        _localStorageMock
            .Setup(ls => ls.GetAllKeysAsync())
            .Returns(() =>
            {
                Interlocked.Increment(ref calls);
                return release.Task;
            });

        var service = CreateChatService();
        var first = service.LoadLastSessionOrGenerateNewAsync();
        var second = service.LoadLastSessionOrGenerateNewAsync();

        release.SetResult([]);
        await Task.WhenAll(first, second);

        Assert.Equal(1, Volatile.Read(ref calls));
    }

    [Fact]
    public async Task KeyWithAnInvalidId_IsNotSentToTheHost()
    {
        // Хост откажет такому ключу (имя файла из него не сделать), и звать его ради него —
        // только шуметь в логе отказом. Фильтр тот же, что у хоста.
        _localStorageMock.Setup(ls => ls.GetAllKeysAsync()).ReturnsAsync(["session_has a space"]);

        var service = CreateChatService();
        await service.LoadLastSessionOrGenerateNewAsync();

        _sessionStoreMock.Verify(s => s.SaveAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task NonSessionKeys_AreNotTouchedByMigration()
    {
        // Настройки и UI-флаги живут в localStorage и остаются там: миграция — только про сессии.
        _localStorageMock.Setup(ls => ls.GetAllKeysAsync()).ReturnsAsync(["ProfileSettings", "compressHintDismissedAtCount"]);

        var service = CreateChatService();
        await service.LoadLastSessionOrGenerateNewAsync();

        _sessionStoreMock.Verify(s => s.SaveAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _localStorageMock.Verify(ls => ls.RemoveItemAsync(It.IsAny<string>()), Times.Never);
    }
}
