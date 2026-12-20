using System.IO.Abstractions.TestingHelpers;
using System.Text;
using Shared.Contracts;

namespace ToolCore.Tests;

/// <summary>
/// Файловое хранилище сессий: один JSON на сессию. Тесты держат ровно те правила, которые
/// нельзя увидеть глазами в UI: атомарная перезапись, отсутствие BOM, отказ на недопустимом
/// идентификаторе (он же имя файла и приходит по IPC) и то, что временный файл записи не
/// становится «сессией» в списке.
/// </summary>
public class SessionFileStoreTests
{
    private const string Id = "session_2026-01-02T03:04:05_abcdef0123456789";
    private const string OtherId = "session_2026-01-01T00:00:00_0000000000000000";

    private static readonly string _root = MockPaths.Mock(@"C:\Users\dev\AppData\Local\InvAitChatWebView2\sessions");

    private static SessionFileStore CreateStore(MockFileSystem fs) => new(fs, _root);

    [Fact]
    public void Save_ThenLoad_RoundTripsTheExactJson()
    {
        var fs = new MockFileSystem();
        var store = CreateStore(fs);
        const string json = "{\"messages\":[{\"content\":\"привет\"}]}";

        var saved = store.Save(Id, json);
        var loaded = store.Load(Id);

        Assert.True(saved.Success, saved.Payload);
        Assert.True(loaded.Success, loaded.Payload);
        Assert.Equal(json, loaded.Payload);
    }

    [Fact]
    public void Save_CreatesTheSessionsFolderOnFirstWrite()
    {
        // До первой сессии каталога нет: его создаёт первая запись, а не установка продукта.
        var fs = new MockFileSystem();
        var store = CreateStore(fs);
        Assert.False(fs.Directory.Exists(_root));

        store.Save(Id, "{}");

        Assert.True(fs.Directory.Exists(_root));
    }

    [Fact]
    public void Save_WritesUtf8WithoutBom()
    {
        // BOM ломает строгий JSON-парсер: файл читает не только наш хост, и «невидимый» префикс
        // превращает валидный документ в нечитаемый.
        var fs = new MockFileSystem();
        var store = CreateStore(fs);

        store.Save(Id, "{\"a\":\"привет\"}");

        var bytes = fs.File.ReadAllBytes(store.GetPath(Id));
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
            "session file must not start with a UTF-8 BOM");
        Assert.Equal("{\"a\":\"привет\"}", Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public void Save_OverExistingSession_ReplacesContentAtomically()
    {
        // Перезапись идёт через temp + Replace: цель не открывается на запись, поэтому падение
        // посреди записи не может оставить от сессии пустой файл.
        var fs = new MockFileSystem();
        var store = CreateStore(fs);
        store.Save(Id, "{\"v\":1}");

        var second = store.Save(Id, "{\"v\":2}");

        Assert.True(second.Success, second.Payload);
        Assert.Equal("{\"v\":2}", store.Load(Id).Payload);
        Assert.Empty(fs.Directory.GetFiles(_root, "*" + SessionFileProtocol.TempSuffix));
    }

    [Fact]
    public void Save_FailingWrite_LeavesNoTempFileBehind()
    {
        // Temp-файл рядом с пользовательскими данными — мусор, который переживает сбой.
        // Сбой происходит ПОСЛЕ записи temp: цель занята каталогом, поэтому Move падает.
        // (Сбой до создания temp ничего бы не проверил — чистить было бы нечего.)
        var fs = new MockFileSystem();
        var store = CreateStore(fs);
        fs.Directory.CreateDirectory(store.GetPath(Id));

        var result = store.Save(Id, "{}");

        Assert.False(result.Success);
        Assert.DoesNotContain(fs.AllFiles, f => f.EndsWith(SessionFileProtocol.TempSuffix, StringComparison.Ordinal));
    }

    [Fact]
    public void Save_WhenTheSessionsFolderIsAFile_FailsWithoutThrowing()
    {
        // Контракт «никогда не бросает»: каталог, занятый файлом, — отказ, а не исключение.
        var fs = new MockFileSystem();
        var store = CreateStore(fs);
        fs.AddFile(_root, new MockFileData("not a directory"));

        var result = store.Save(Id, "{}");

        Assert.False(result.Success);
    }

    [Fact]
    public void Load_MissingSession_FailsWithNotFound()
    {
        var store = CreateStore(new MockFileSystem());

        var result = store.Load(Id);

        Assert.False(result.Success);
        Assert.Contains("not found", result.Payload, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Delete_MissingSession_Succeeds()
    {
        // Пользователь нажал «удалить» у сессии, которой уже нет: результат — тот, которого он хотел.
        var store = CreateStore(new MockFileSystem());

        var result = store.Delete(Id);

        Assert.True(result.Success, result.Payload);
    }

    [Fact]
    public void Delete_ExistingSession_RemovesTheFile()
    {
        var fs = new MockFileSystem();
        var store = CreateStore(fs);
        store.Save(Id, "{}");

        var result = store.Delete(Id);

        Assert.True(result.Success, result.Payload);
        Assert.False(fs.File.Exists(store.GetPath(Id)));
    }

    [Fact]
    public void ListIds_ReturnsOnlySessionFiles()
    {
        var fs = new MockFileSystem();
        var store = CreateStore(fs);
        store.Save(Id, "{}");
        store.Save(OtherId, "{}");
        // Мусор в каталоге: пользователь открыл папку и создал файл, а хост мог умереть посреди
        // записи и оставить temp. Ни то, ни другое не сессия.
        fs.AddFile(Path.Combine(_root, "notes.json"), new MockFileData("{}"));
        fs.AddFile(Path.Combine(_root, SessionFileProtocol.ToFileName(Id) + ".deadbeef" + SessionFileProtocol.TempSuffix), new MockFileData("{}"));

        var ids = store.ListIds();

        Assert.Equal([OtherId, Id], ids.OrderBy(i => i, StringComparer.Ordinal));
    }

    [Fact]
    public void ListIds_MissingFolder_IsEmptyNotAnError()
    {
        var store = CreateStore(new MockFileSystem());

        Assert.Empty(store.ListIds());
    }

    [Theory]
    [InlineData("")]
    [InlineData("not_a_session")]
    [InlineData("session_")]
    [InlineData("session_../secret")]
    [InlineData("session_a/b")]
    [InlineData("session_a\\b")]
    [InlineData("session_a b")]
    [InlineData("session_a~b")]
    public void InvalidId_IsRefusedByEveryOperation(string id)
    {
        // Идентификатор приходит по IPC и склеивается в путь: обход каталога закрыт на входе.
        var fs = new MockFileSystem();
        var store = CreateStore(fs);

        Assert.False(store.Save(id, "{}").Success);
        Assert.False(store.Load(id).Success);
        Assert.False(store.Delete(id).Success);
        Assert.Throws<ArgumentException>(() => store.GetPath(id));
        Assert.Empty(fs.AllFiles);
    }

    [Fact]
    public void IsValidId_AcceptsTheGeneratedShape()
    {
        // Форма id из ChatService.GenerateSessionId: "session_{yyyy-MM-ddTHH:mm:ss}_{guid:N}".
        Assert.True(SessionFileProtocol.IsValidId(Id));
        Assert.True(SessionFileProtocol.IsValidId("session_2026-01-02T03:04:05_abcdef"));
    }

    [Fact]
    public void FileName_RoundTripsThroughTheColonReplacement()
    {
        // Двоеточие из id в имени файла Windows запрещено, поэтому имя — ОБРАТИМОЕ отображение,
        // а не сам id. Проверяем именно обратимость: список сессий восстанавливает id из имён.
        var fileName = SessionFileProtocol.ToFileName(Id);

        Assert.DoesNotContain(':', fileName);
        Assert.EndsWith(SessionFileProtocol.FileExtension, fileName);
        Assert.Equal(Id, SessionFileProtocol.FromFileName(fileName));
    }

    [Fact]
    public void FileName_TwoIdsDifferingOnlyByColonAndDash_DoNotCollide()
    {
        // Замена на '-' дала бы ТО ЖЕ имя файла для id, где на месте двоеточий уже стоят дефисы,
        // и две сессии поделили бы один файл. Замена на '~' (в id запрещён) этого не допускает.
        var withColons = "session_2026-01-02T03:04:05_aa";
        var withDashes = "session_2026-01-02T03-04-05_aa";

        Assert.NotEqual(SessionFileProtocol.ToFileName(withColons), SessionFileProtocol.ToFileName(withDashes));
        Assert.Equal(withColons, SessionFileProtocol.FromFileName(SessionFileProtocol.ToFileName(withColons)));
        Assert.Equal(withDashes, SessionFileProtocol.FromFileName(SessionFileProtocol.ToFileName(withDashes)));
    }
}
