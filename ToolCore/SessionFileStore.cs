using System.IO.Abstractions;
using System.Text;
using Shared.Contracts;

namespace ToolCore;

/// <summary>
/// Итог файловой операции над сессией. <see cref="Payload"/> — то, что уходит в <c>VsResponse</c>:
/// при успехе это содержимое (для <c>load</c>) либо <see cref="SessionFileProtocol.OkPayload"/>,
/// при отказе — причина. Отдельного канала ошибки у <c>VsResponse</c> нет (дискриминатор —
/// <c>Success</c>), поэтому причина и результат живут в одном поле.
/// </summary>
public sealed class SessionFileResult
{
    private SessionFileResult(bool success, string payload)
    {
        Success = success;
        Payload = payload;
    }

    public static SessionFileResult Ok(string payload) => new(true, payload);

    public static SessionFileResult Fail(string error) => new(false, error);

    public bool Success { get; }

    public string Payload { get; }
}

/// <summary>
/// Файловое хранилище сессий: один JSON-файл на сессию в
/// <c>%LOCALAPPDATA%\InvAitChatWebView2\sessions</c>.
///
/// ЗАЧЕМ: сессии лежали в localStorage, а его квота — ~5 МБ на origin. Сессия пишется ОДНИМ ключом,
/// поэтому сессия с вставленными скриншотами уже упиралась в квоту, а переполнение сносило чужие
/// сессии (вытеснение oldest-first было лечением симптома, а не причины). Файл на сессию снимает
/// квоту совсем.
///
/// КАТАЛОГ — внутри профиля WebView2 намеренно: localStorage живёт ВНУТРИ него, так что «удалить
/// папку InvAitChatWebView2» и раньше означало «потерять сессии». Зато оба хоста (Visual Studio и
/// VS Code) читают ОДИН каталог, и сессия переносится между ними.
///
/// ПРАВИЛА (каждое — решение, а не случайность):
/// - Идентификатор — имя файла, и он приходит по IPC. <see cref="SessionFileProtocol.IsValidId"/>
///   пускает только <c>session_</c> + <c>[A-Za-z0-9._-]</c>, поэтому обход каталога закрыт на входе.
/// - Запись АТОМАРНАЯ: содержимое пишется во временный файл в ТОМ ЖЕ каталоге, и только целиком
///   записанный temp подменяет цель. Открытие цели на запись (старое поведение) обнулило бы её
///   до того, как существует хоть один байт нового содержимого — падение хоста посреди записи
///   стоило бы пользователю всей сессии.
/// - Кодировка — UTF-8 БЕЗ BOM: файл читает строгий JSON-парсер, а BOM для него не пробел.
/// - <c>ListIds</c> видит только <c>*.json</c>: временный файл записи (<c>.tmp</c>) не должен
///   попадать в список сессий, даже если хост убили посреди записи.
/// - Удаление отсутствующего файла — не ошибка: пользователь нажал «удалить» у сессии, которой
///   уже нет, и это ровно тот результат, которого он хотел.
/// </summary>
public sealed class SessionFileStore
{
    /// <summary>Папка профиля WebView2 — тот же корень, что у <c>ChatControl</c>.</summary>
    public const string ProfileFolderName = "InvAitChatWebView2";

    /// <summary>Подпапка сессий внутри профиля.</summary>
    public const string SessionsFolderName = "sessions";

    private static readonly Encoding _utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly IFileSystem _fs;
    private readonly string _root;

    /// <summary>
    /// <paramref name="root"/> — только для тестов и для хоста, которому нужен свой каталог;
    /// по умолчанию — <see cref="DefaultRoot"/>.
    /// </summary>
    public SessionFileStore(IFileSystem? fs = null, string? root = null)
    {
        _fs = fs ?? new FileSystem();
        _root = root ?? DefaultRoot();
    }

    /// <summary>
    /// <c>%LOCALAPPDATA%\InvAitChatWebView2\sessions</c>. <c>LocalApplicationData</c> — то же
    /// самое, что <c>Environment.SpecialFolder.LocalApplicationData</c> в <c>ChatControl</c>, где
    /// создаётся профиль WebView2; хост VS Code повторяет это отображение у себя.
    /// </summary>
    public static string DefaultRoot()
        => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            ProfileFolderName,
            SessionsFolderName);

    /// <summary>Корень по умолчанию, но с подставленным профилем — для тестов и для хоста VS Code.</summary>
    public static string RootFor(string localApplicationData)
        => Path.Combine(localApplicationData, ProfileFolderName, SessionsFolderName);

    /// <summary>Каталог, в котором лежат файлы сессий (нужен логам и тестам).</summary>
    public string Root => _root;

    /// <summary>Путь файла сессии. Бросает на недопустимом id — см. <see cref="SessionFileProtocol.IsValidId"/>.</summary>
    public string GetPath(string id)
    {
        if (!SessionFileProtocol.IsValidId(id))
            throw new ArgumentException($"Invalid session id '{id}'.", nameof(id));

        return _fs.Path.Combine(_root, SessionFileProtocol.ToFileName(id));
    }

    /// <summary>
    /// Атомарно пишет сессию. <paramref name="json"/> кладётся в файл ДОСЛОВНО: хост не
    /// пересобирает и не переформатирует документ, поэтому файл — это ровно то, что вернул UI.
    /// </summary>
    public SessionFileResult Save(string id, string json)
    {
        if (!SessionFileProtocol.IsValidId(id))
            return SessionFileResult.Fail($"Invalid session id '{id}'.");

        if (json is null)
            return SessionFileResult.Fail("Session content is missing.");

        var target = GetPath(id);
        var temp = target + "." + Guid.NewGuid().ToString("N") + SessionFileProtocol.TempSuffix;

        try
        {
            if (!_fs.Directory.Exists(_root))
                _fs.Directory.CreateDirectory(_root);

            using (var stream = _fs.FileStream.New(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, _utf8NoBom))
            {
                writer.Write(json);
            }

            // Replace переносит содержимое на существующий файл; Move — для нового (Replace
            // требует существующего назначения). Оба работают только внутри одного тома, поэтому
            // temp лежит рядом с целью, а не в temp-каталоге системы.
            if (_fs.File.Exists(target))
                _fs.File.Replace(temp, target, null);
            else
                _fs.File.Move(temp, target);

            return SessionFileResult.Ok(SessionFileProtocol.OkPayload);
        }
        catch (Exception ex)
        {
            TryDelete(temp);
            return SessionFileResult.Fail($"Error saving session '{id}': {ex.Message}");
        }
    }

    /// <summary>Читает сессию. Отказ (в том числе «не найдена») — <see cref="SessionFileResult.Fail"/>.</summary>
    public SessionFileResult Load(string id)
    {
        if (!SessionFileProtocol.IsValidId(id))
            return SessionFileResult.Fail($"Invalid session id '{id}'.");

        var path = GetPath(id);
        try
        {
            if (!_fs.File.Exists(path))
                return SessionFileResult.Fail($"Session '{id}' not found.");

            return SessionFileResult.Ok(_fs.File.ReadAllText(path, _utf8NoBom));
        }
        catch (Exception ex)
        {
            return SessionFileResult.Fail($"Error reading session '{id}': {ex.Message}");
        }
    }

    /// <summary>Удаляет сессию. Отсутствующий файл — успех (см. правило в описании класса).</summary>
    public SessionFileResult Delete(string id)
    {
        if (!SessionFileProtocol.IsValidId(id))
            return SessionFileResult.Fail($"Invalid session id '{id}'.");

        var path = GetPath(id);
        try
        {
            if (_fs.File.Exists(path))
                _fs.File.Delete(path);

            return SessionFileResult.Ok(SessionFileProtocol.OkPayload);
        }
        catch (Exception ex)
        {
            return SessionFileResult.Fail($"Error deleting session '{id}': {ex.Message}");
        }
    }

    /// <summary>
    /// Идентификаторы всех сессий в каталоге. Отсутствующий каталог — пустой список, а не ошибка:
    /// до первой сессии его просто нет.
    /// </summary>
    public List<string> ListIds()
    {
        var ids = new List<string>();

        try
        {
            if (!_fs.Directory.Exists(_root))
                return ids;

            foreach (var path in _fs.Directory.GetFiles(_root, "*" + SessionFileProtocol.FileExtension))
            {
                // Фильтр по имени, а не только по расширению: в каталоге может лежать что угодно
                // (пользователь открыл папку и создал файл), и «сессией» считается только то,
                // что разбирается обратно в валидный id.
                var id = SessionFileProtocol.FromFileName(_fs.Path.GetFileName(path));
                if (id is not null)
                    ids.Add(id);
            }
        }
        catch (Exception)
        {
            // Список — вспомогательная операция: сбой чтения каталога не должен валить UI.
            return ids;
        }

        return ids;
    }

    /// <summary>
    /// Best-effort уборка временного файла: сбой удаления не должен маскировать причину записи.
    /// Ловится ЛЮБОЕ исключение, а не только <see cref="IOException"/>: read-only temp или
    /// сменившийся ACL дают <see cref="UnauthorizedAccessException"/>, и оно вылетело бы из
    /// <see cref="Save"/> наружу, ломая его контракт «никогда не бросает».
    /// </summary>
    private void TryDelete(string path)
    {
        try
        {
            if (_fs.File.Exists(path))
                _fs.File.Delete(path);
        }
        catch (Exception)
        {
            // ignore — cleanup only
        }
    }
}
