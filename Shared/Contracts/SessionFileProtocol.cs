namespace Shared.Contracts;

/// <summary>
/// Контракт файлового хранилища сессий: правила, которые обязаны совпадать у UI, хоста Visual Studio
/// и хоста VS Code.
/// <para>
/// Сессии лежат ФАЙЛАМИ, а не в localStorage. Причина — квота localStorage (~5 МБ на origin):
/// сессия с вставленными скриншотами пишется одним ключом и уже упирается в неё, а переполнение
/// сносит чужие сессии. Файл на сессию снимает квоту совсем.
/// </para>
/// <para>
/// Каталог — тот же, где WebView2 держит свой профиль
/// (<c>%LOCALAPPDATA%\InvAitChatWebView2\sessions</c>): localStorage живёт ВНУТРИ этого профиля,
/// поэтому «удалить папку WebView2» и раньше означало «потерять сессии» — переезд не ухудшает
/// ничего, а два хоста (VS и VS Code) читают один и тот же каталог.
/// </para>
/// </summary>
public static class SessionFileProtocol
{
    /// <summary>Префикс идентификатора сессии. Он же — фильтр «это сессия, а не настройка».</summary>
    public const string IdPrefix = "session_";

    /// <summary>Расширение файла сессии. Временные файлы записи его НЕ имеют (см. <see cref="TempSuffix"/>).</summary>
    public const string FileExtension = ".json";

    /// <summary>Хвост временного файла атомарной записи.</summary>
    public const string TempSuffix = ".tmp";

    /// <summary>Ответ хоста на успешную запись/удаление.</summary>
    public const string OkPayload = "OK";

    /// <summary>Потолок длины идентификатора: он же имя файла, а имя файла ограничено ФС.</summary>
    public const int MaxIdLength = 128;

    /// <summary>
    /// Чем в ИМЕНИ ФАЙЛА заменяется <c>:</c> из идентификатора.
    /// <para>
    /// Идентификатор — это <c>session_{DateTime.Now:s}_{guid}</c>, то есть содержит двоеточия
    /// (<c>2026-01-02T03:04:05</c>), а <c>:</c> в имени файла Windows запрещён. Менять формат id
    /// нельзя: он уже лежит в ключах localStorage у пользователей и разбирается
    /// <c>ParseSessionCreatedAt</c>. Поэтому id остаётся как есть, а имя файла получается
    /// ОБРАТИМОЙ заменой.
    /// </para>
    /// <para>
    /// Замена именно на <c>~</c>, а не на <c>-</c>: <c>-</c> входит в разрешённый набор символов id,
    /// поэтому id, где на месте двоеточий уже стоят дефисы, отобразился бы в ТО ЖЕ имя файла — две
    /// сессии поделили бы один файл. <c>~</c> в id запрещён, так что столкновение невозможно.
    /// </para>
    /// </summary>
    public const char ColonReplacement = '~';

    /// <summary>
    /// Годится ли <paramref name="id"/> как идентификатор сессии.
    /// <para>
    /// Это НЕ косметика: идентификатор приходит из UI по IPC и превращается в путь. Разрешён только
    /// <c>session_</c> + <c>[A-Za-z0-9._:-]</c>, поэтому ни разделителя каталогов, ни <c>..</c>,
    /// ни чего-либо ещё в пути оказаться не может — обход каталога закрыт на входе, а не проверкой
    /// результата.
    /// </para>
    /// </summary>
    public static bool IsValidId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > MaxIdLength)
            return false;

        if (!id.StartsWith(IdPrefix, StringComparison.Ordinal) || id.Length == IdPrefix.Length)
            return false;

        for (var i = IdPrefix.Length; i < id.Length; i++)
        {
            var c = id![i];
            var allowed = (c >= 'a' && c <= 'z')
                          || (c >= 'A' && c <= 'Z')
                          || (c >= '0' && c <= '9')
                          || c == '.' || c == '_' || c == '-' || c == ':';
            if (!allowed)
                return false;
        }

        return true;
    }

    /// <summary>Имя файла сессии (без каталога) для <paramref name="id"/>.</summary>
    public static string ToFileName(string id)
        => id.Replace(':', ColonReplacement) + FileExtension;

    /// <summary>
    /// Идентификатор из имени файла, либо <c>null</c> — если файл не сессия (чужое имя, временный
    /// файл записи, недопустимые символы). Обратна <see cref="ToFileName"/>.
    /// </summary>
    public static string? FromFileName(string fileName)
    {
        if (string.IsNullOrEmpty(fileName) || !fileName.EndsWith(FileExtension, StringComparison.Ordinal))
            return null;

        var stem = fileName.Substring(0, fileName.Length - FileExtension.Length);
        var id = stem.Replace(ColonReplacement, ':');

        // Обратная замена обязана дать валидный id: иначе в каталоге лежит не наша сессия.
        return IsValidId(id) ? id : null;
    }
}
