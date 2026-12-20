namespace UIBlazor.Services.Settings;

public interface ILocalStorageService
{
    Task SetItemAsync<T>(string key, T value);

    Task<T?> TryGetItemAsync<T>(string key);

    /// <summary>
    /// Значение ключа КАК ОНО ЕСТЬ, без десериализации. Нужно одноразовой миграции сессий из
    /// localStorage в файлы: она переносит байты, а не модель, поэтому не может потерять поле,
    /// которого не знает текущая сборка.
    /// <para>
    /// Возвращает ТРИ состояния, а не «строку или null»: «ключа нет» и «прочитать не удалось»
    /// требуют разных действий — миграция удаляет ключ только в первом случае.
    /// </para>
    /// </summary>
    Task<StorageRawItem> TryGetRawItemAsync(string key);

    Task RemoveItemAsync(string key);

    Task<List<string>> GetAllKeysAsync();
}