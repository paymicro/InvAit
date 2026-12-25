using Microsoft.CodeAnalysis.MSBuild;
using Shared.Contracts;
using ToolCore;

namespace PhotinoApp.Host;

/// <summary>
/// Маршрутизация <see cref="VsRequest"/> в обработчики — зеркало <c>InvAit.Agent.ToolExecutor</c>
/// и <c>VSCode/src/toolDispatcher.ts</c>.
/// <para>
/// Здесь живёт ТОЛЬКО разбор запроса и упаковка ответа. Правила (сопоставление правок, кодировки,
/// таймауты, хранилище сессий) остаются в <c>ToolCore</c>, где их покрывают тесты: у standalone-хоста
/// тестового проекта нет, и логика, положенная сюда, была бы непроверяемой — ровно та причина,
/// по которой <c>InvAit</c> держат «logic-free».
/// </para>
/// <para>
/// Контракт ответа — бинарный (<see cref="VsResponse.Success"/>): при успехе <c>Payload</c> —
/// содержимое, при отказе — причина. Отдельного канала ошибки нет, поэтому пустой <c>Payload</c>
/// при отказе запрещён: <c>VsBridge.Convert</c> подставит «Request failed» и причина потеряется.
/// </para>
/// </summary>
public sealed class RequestDispatcher
{
    private readonly ILogger _logger;

    /// <summary>
    /// Файловое хранилище сессий — ОБЩЕЕ с хостом Visual Studio и VS Code
    /// (<c>%LOCALAPPDATA%\InvAitChatWebView2\sessions</c>), поэтому сессия переносится между
    /// приложениями. Логики здесь нет: она в <see cref="SessionFileStore"/>.
    /// </summary>
    private static readonly SessionFileStore _sessionStore = new();

    public RequestDispatcher(ILogger logger) => _logger = logger;

    public async Task<VsResponse> ExecuteAsync(VsRequest request)
    {
        try
        {
            var response = request.Action switch
            {
                // Task.Run: сессия со скриншотами — мегабайты JSON, а обработчик сообщения
                // приходит на UI-поток окна. Синхронная запись заморозила бы интерфейс.
                BasicEnum.SessionSave => await Task.Run(() => SaveSessionFile(request.Payload)),
                BasicEnum.SessionLoad => await Task.Run(() => LoadSessionFile(request.Payload)),
                BasicEnum.SessionDelete => await Task.Run(() => DeleteSessionFile(request.Payload)),
                BasicEnum.SessionList => await Task.Run(ListSessionFiles),
                // TODO Roslyn -> MSBuildWorkspace.Create().OpenSolutionAsync(...)
                _ => Refuse($"Action '{request.Action}' is not supported by the standalone host yet."),
            };

            response.CorrelationId = request.CorrelationId;
            return response;
        }
        catch (Exception ex)
        {
            // Сюда попадать не должно: каждый обработчик ловит свои отказы сам. Но если
            // исключение всё же вылетело, ответить ОБЯЗАТЕЛЬНО — иначе UI ждёт полный таймаут
            // и получает «Transport failure» вместо причины.
            _logger.Log($"Action '{request.Action}' threw: {ex}", "ERROR");
            return new VsResponse
            {
                Success = false,
                CorrelationId = request.CorrelationId,
                Payload = ex.Message,
            };
        }
    }

    private static VsResponse Refuse(string reason)
        => new() { Success = false, Payload = reason };

    /// <summary>Payload: <c>{"id":"session_...","json":"..."}</c>.</summary>
    private static VsResponse SaveSessionFile(string? payload)
    {
        var args = JsonUtils.DeserializeParameters(payload ?? string.Empty);
        var id = args.GetString("id");
        var json = args.GetString("json");

        if (string.IsNullOrEmpty(id))
            return Refuse("Session id is required.");

        if (json is null)
            return Refuse("Session content is missing.");

        var result = _sessionStore.Save(id, json);
        return new VsResponse { Success = result.Success, Payload = result.Payload };
    }

    /// <summary>Payload: сам идентификатор сессии.</summary>
    private static VsResponse LoadSessionFile(string? payload)
    {
        var result = _sessionStore.Load(payload?.Trim() ?? string.Empty);
        return new VsResponse { Success = result.Success, Payload = result.Payload };
    }

    /// <summary>Payload: сам идентификатор сессии.</summary>
    private static VsResponse DeleteSessionFile(string? payload)
    {
        var result = _sessionStore.Delete(payload?.Trim() ?? string.Empty);
        return new VsResponse { Success = result.Success, Payload = result.Payload };
    }

    /// <summary>Ответ — JSON-массив идентификаторов (пустой массив, когда сессий нет).</summary>
    private static VsResponse ListSessionFiles()
        => new() { Success = true, Payload = JsonUtils.SerializeCompact(_sessionStore.ListIds()) };
}
