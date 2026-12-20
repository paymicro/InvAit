namespace UIBlazor.Services.Settings;

/// <summary>
/// Итог чтения сырого значения ключа localStorage.
/// <para>
/// Три состояния, а не «строка или null»: <see cref="Absent"/> и <see cref="Error"/> требуют
/// РАЗНЫХ действий. Одноразовая миграция сессий удаляет ключ, только когда он действительно пуст;
/// если чтение не удалось (interop упал, WebView закрылся), ключ обязан остаться — иначе
/// транзиентный сбой навсегда стирает сессию, файла для которой ещё нет.
/// </para>
/// </summary>
public enum StorageRawItemStatus
{
    /// <summary>Ключ прочитан.</summary>
    Ok,

    /// <summary>Ключа нет (или он пуст) — переносить нечего.</summary>
    Absent,

    /// <summary>Прочитать не удалось; значение ключа неизвестно.</summary>
    Error
}

/// <summary>Результат <c>ILocalStorageService.TryGetRawItemAsync</c>.</summary>
public sealed record StorageRawItem(StorageRawItemStatus Status, string? Value)
{
    public static StorageRawItem Ok(string value) => new(StorageRawItemStatus.Ok, value);

    public static StorageRawItem Absent() => new(StorageRawItemStatus.Absent, null);

    public static StorageRawItem Error() => new(StorageRawItemStatus.Error, null);
}
