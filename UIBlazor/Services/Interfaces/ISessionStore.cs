namespace UIBlazor.Services.Interfaces;

/// <summary>
/// Итог чтения сессии. Три состояния, а не «строка или null»: «файла нет» и «прочитать не
/// удалось» требуют РАЗНЫХ действий — вызывающий удаляет сессию только в первом случае.
/// <para>
/// Схлопывание обоих в <c>null</c> стоило бы пользователю сессии: файл, занятый другим хостом
/// (VS и VS Code пишут одну папку) или нечитаемый из-за сбоя IO, выглядел бы «битым» и был бы
/// удалён вместе с историей.
/// </para>
/// </summary>
public enum SessionLoadStatus
{
    /// <summary>Сессия прочитана.</summary>
    Ok,

    /// <summary>Файла нет.</summary>
    NotFound,

    /// <summary>Прочитать не удалось; содержимое файла неизвестно.</summary>
    Error
}

/// <summary>Результат <c>ISessionStore.LoadAsync</c>.</summary>
public sealed record SessionLoadResult(SessionLoadStatus Status, string? Json)
{
    public static SessionLoadResult Ok(string json) => new(SessionLoadStatus.Ok, json);

    public static SessionLoadResult NotFound() => new(SessionLoadStatus.NotFound, null);

    public static SessionLoadResult Error() => new(SessionLoadStatus.Error, null);
}

/// <summary>
/// Хранилище сессий. Сегодня это ФАЙЛЫ на стороне хоста (по файлу на сессию), а не localStorage:
/// квота localStorage (~5 МБ на origin) не переживает сессию со скриншотами, а её переполнение
/// сносило чужие сессии.
/// <para>
/// Интерфейс намеренно про СЫРОЙ JSON, а не про <see cref="Models.ConversationSession"/>:
/// сериализация — решение <c>ChatService</c> (одна точка), а хранилище только кладёт строку в файл
/// и отдаёт её обратно. Так формат файла и формат сессии не могут разойтись.
/// </para>
/// </summary>
public interface ISessionStore
{
    /// <summary>
    /// Пишет сессию. Сбой не бросает: он логируется, а сессия остаётся «грязной» до повтора.
    /// Возвращает <c>false</c> при отказе — это нужно миграции, которая удаляет старую копию
    /// только ПОСЛЕ успешной записи файла.
    /// </summary>
    Task<bool> SaveAsync(string id, string json);

    /// <summary>Читает сессию. Отличает «файла нет» от «прочитать не удалось».</summary>
    Task<SessionLoadResult> LoadAsync(string id);

    /// <summary>Удаляет сессию. Отсутствующая сессия — не ошибка.</summary>
    Task DeleteAsync(string id);

    /// <summary>
    /// Идентификаторы всех сессий в хранилище: пустой список, когда их нет, и <c>null</c>,
    /// когда список НЕ ПОЛУЧЕН (отказ хоста, сбой чтения каталога).
    /// <para>
    /// Различать обязательно: миграция по этому списку решает, можно ли писать файл. Приняв
    /// отказ за «сессий нет», она перезаписала бы свежий файл старыми байтами из localStorage.
    /// </para>
    /// </summary>
    Task<List<string>?> ListIdsAsync();
}
