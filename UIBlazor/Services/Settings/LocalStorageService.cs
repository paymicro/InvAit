using Microsoft.JSInterop;

namespace UIBlazor.Services.Settings;

public class LocalStorageService(IJSRuntime js, ILogger<LocalStorageService> logger) : ILocalStorageService
{
    public async Task SetItemAsync<T>(string key, T value)
    {
        var json = JsonSerializer.Serialize(value);
        try
        {
            await js.InvokeVoidAsync("localStorage.setItem", key, json);
        }
        catch (JSException ex) when (ex.Message.Contains("quota", StringComparison.OrdinalIgnoreCase))
        {
            logger.LogWarning("localStorage quota exceeded for key '{key}'. Evicting oldest sessions...", key);
            await SetWithEvictionAsync(key, json);
        }
    }

    /// <summary>
    /// Quota exceeded: evict the OLDEST other session ONE AT A TIME and retry after each eviction,
    /// stopping at the first success.
    /// <para>
    /// The old shape evicted EVERY other session before the first retry. That is destructive in
    /// the case it cannot fix: a payload that alone exceeds the quota (a session with pasted
    /// screenshots) fails again after the wipe, so the user lost all other sessions for nothing.
    /// </para>
    /// </summary>
    private async Task SetWithEvictionAsync(string key, string json)
    {
        List<string> candidates;
        try
        {
            var keys = await js.InvokeAsync<List<string>>("eval", "Object.keys(localStorage)");
            candidates = keys
                .Where(k => k.StartsWith("session_") && k != key)
                // Session ids embed their creation timestamp after the prefix, so an ordinal
                // ascending sort is oldest-first.
                .OrderBy(k => k, StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception ex)
        {
            logger.LogError("Error during localStorage cleanup: {message}", ex.Message);
            return;
        }

        foreach (var old in candidates)
        {
            try
            {
                await js.InvokeVoidAsync("localStorage.removeItem", old);
                logger.LogInformation("Removed old session '{key}' during quota cleanup", old);
            }
            catch (Exception ex)
            {
                logger.LogError("Error removing old session '{key}': {message}", old, ex.Message);
                return;
            }

            try
            {
                await js.InvokeVoidAsync("localStorage.setItem", key, json);
                return;
            }
            catch (JSException ex) when (ex.Message.Contains("quota", StringComparison.OrdinalIgnoreCase))
            {
                // Still no room — evict the next oldest and try again.
            }
            catch (JSException ex)
            {
                logger.LogError("Failed to save '{key}' after cleanup: {message}", key, ex.Message);
                return;
            }
        }

        logger.LogError("Failed to save '{key}': quota exceeded even after evicting every other session", key);
    }

    public async Task<T?> TryGetItemAsync<T>(string key)
    {
        try
        {
            var json = await js.InvokeAsync<string?>("localStorage.getItem", key);
            return json == null ? default : JsonSerializer.Deserialize<T>(json);
        }
        catch (Exception ex)
        {
            logger.LogError("Error getting item '{key}': {message}", key, ex.Message);
            return default;
        }
    }

    public async Task<StorageRawItem> TryGetRawItemAsync(string key)
    {
        try
        {
            var value = await js.InvokeAsync<string?>("localStorage.getItem", key);
            return string.IsNullOrEmpty(value) ? StorageRawItem.Absent() : StorageRawItem.Ok(value);
        }
        catch (Exception ex)
        {
            // Не Absent: «прочитать не удалось» — это НЕ «ключа нет». Миграция по этому ответу
            // ключ не удаляет, иначе один сбой interop стоил бы пользователю сессии.
            logger.LogError("Error getting item '{key}': {message}", key, ex.Message);
            return StorageRawItem.Error();
        }
    }

    public async Task RemoveItemAsync(string key)
        => await js.InvokeAsync<string?>("localStorage.removeItem", key);

    public async Task<List<string>> GetAllKeysAsync()
    {
        return await js.InvokeAsync<List<string>>("eval", "Object.keys(localStorage)");
    }
}