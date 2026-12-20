using UIBlazor.VS;

namespace UIBlazor.Services;

/// <summary>
/// <see cref="ISessionStore"/> поверх моста к хосту: четыре действия <c>session_*</c>
/// (<see cref="BasicEnum.SessionSave"/> и т.д.), которые хост выполняет над файлами сессий.
/// <para>
/// Почему через мост, а не через MCP или инструмент для модели: сессии — это инфраструктура UI,
/// а не возможность агента. Модель не должна уметь читать и переписывать историю чата, а
/// MCP-сервер потребовал бы настройки в <c>mcp.json</c> у каждого пользователя.
/// </para>
/// </summary>
public class SessionStore(IVsBridge vsBridge, ILogger<SessionStore> logger) : ISessionStore
{
    public async Task<bool> SaveAsync(string id, string json)
    {
        var payload = JsonUtils.SerializeCompact(new SessionSavePayload { Id = id, Json = json });
        var result = await vsBridge.ExecuteToolAsync(BasicEnum.SessionSave, payload);

        if (!result.Success)
        {
            logger.LogError("Failed to save session {id}: {message}", id, result.ErrorMessage);
            return false;
        }

        return true;
    }

    public async Task<SessionLoadResult> LoadAsync(string id)
    {
        var result = await vsBridge.ExecuteToolAsync(BasicEnum.SessionLoad, id);

        if (!result.Success)
        {
            // «Не найдена» и «не прочиталась» — разные ответы хоста, и различать их обязательно:
            // по первому вызывающий удаляет сессию, по второму — нет.
            if (IsNotFound(result.ErrorMessage))
                return SessionLoadResult.NotFound();

            logger.LogWarning("Failed to load session {id}: {message}", id, result.ErrorMessage);
            return SessionLoadResult.Error();
        }

        return string.IsNullOrEmpty(result.Result)
            ? SessionLoadResult.Error()
            : SessionLoadResult.Ok(result.Result);
    }

    /// <summary>
    /// Отказ хоста означает «сессии нет». Оба хоста говорят это одним текстом
    /// (<c>Session 'x' not found.</c> — <c>SessionFileStore.Load</c> и <c>sessionStore.ts</c>).
    /// </summary>
    private static bool IsNotFound(string errorMessage)
        => errorMessage.Contains("not found", StringComparison.OrdinalIgnoreCase);

    public async Task DeleteAsync(string id)
    {
        var result = await vsBridge.ExecuteToolAsync(BasicEnum.SessionDelete, id);

        if (!result.Success)
            logger.LogError("Failed to delete session {id}: {message}", id, result.ErrorMessage);
    }

    public async Task<List<string>?> ListIdsAsync()
    {
        var result = await vsBridge.ExecuteToolAsync(BasicEnum.SessionList, null);

        // Отказ — это НЕ «сессий нет»: null говорит вызывающему «список неизвестен».
        // Миграция по этому ответу не пишет файлы (иначе перезаписала бы свежий файл
        // старыми байтами из localStorage), а список сессий просто останется пустым.
        if (!result.Success)
        {
            logger.LogError("Failed to list sessions: {message}", result.ErrorMessage);
            return null;
        }

        if (string.IsNullOrWhiteSpace(result.Result))
            return [];

        try
        {
            return JsonSerializer.Deserialize<List<string>>(result.Result) ?? [];
        }
        catch (JsonException ex)
        {
            logger.LogError("Failed to parse session list: {message}", ex.Message);
            return null;
        }
    }

    /// <summary>Payload действия <c>session_save</c>: идентификатор и готовый JSON сессии.</summary>
    private sealed class SessionSavePayload
    {
        public string Id { get; set; } = string.Empty;

        public string Json { get; set; } = string.Empty;
    }
}
