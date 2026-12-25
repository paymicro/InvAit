using System.Text.Json;
using Photino.NET;
using Shared.Contracts;
using ToolCore;

namespace PhotinoApp.Host;

/// <summary>
/// Мост «UI → хост → UI» поверх Photino: принимает <see cref="VsRequest"/> из
/// <c>window.external.sendMessage</c> и отвечает <see cref="VsResponse"/> через
/// <c>window.external.receiveMessage</c>.
/// <para>
/// Четыре правила, каждое — протокол, а не удобство:
/// </para>
/// <list type="number">
/// <item><b>Ответ уходит ВСЕГДА и ровно один раз.</b> UI ждёт ответа по
/// <c>CorrelationId</c> до таймаута; молчание превращает отказ в «Transport failure» через
/// несколько минут ожидания.</item>
/// <item><b>Ничего не исполняется на UI-потоке.</b> Обработчик сообщения вызывается на потоке окна,
/// а инструмент может работать минутами (bash, MCP), а разбор большой сессии — это мегабайты
/// JSON. Синхронная работа здесь заморозила бы окно.</item>
/// <item><b>Три действия — не запросы.</b> <c>ui_ready</c>, <c>log_error</c> и <c>skip_ssl</c>
/// не имеют ответа: первые два — уведомления, третье — настройка. Ответ на них UI не ждёт, а
/// лишний <c>VsResponse</c> с чужим <c>CorrelationId</c> попал бы в «unknown correlationId».</item>
/// <item><b>Чужой источник — не запрос.</b> Сообщение принимается только от собственного UI
/// (<see cref="UiOrigin"/>). Это зеркало проверки <c>e.Source</c> в хосте Visual Studio и здесь
/// важнее, чем там: у standalone отключены и web security, и проверка сертификатов, поэтому
/// происхождение страницы не ограничено ничем, кроме этой проверки.</item>
/// </list>
/// </summary>
public sealed class WebMessageBridge
{
    /// <summary>
    /// Origin, с которого загружается UI (см. <c>Program.cs</c>). Сообщения с любого другого
    /// адреса отбрасываются.
    /// </summary>
    public const string UiOrigin = "app://blazorui.local";

    private readonly PhotinoWindow _window;
    private readonly RequestDispatcher _dispatcher;
    private readonly ILogger _logger;

    public WebMessageBridge(PhotinoWindow window, RequestDispatcher dispatcher, ILogger logger)
    {
        _window = window;
        _dispatcher = dispatcher;
        _logger = logger;
    }

    /// <summary>
    /// Точка входа обработчика <c>RegisterWebMessageReceivedHandler</c>. Возвращает управление
    /// немедленно: разбор и исполнение уходят в <see cref="Task.Run(Func{Task})"/>, а ответ
    /// отправляется отдельно, когда он готов.
    /// <para>
    /// Исключение НЕ имеет права вылететь отсюда: обработчик вызывается из нативного колбэка
    /// WebView, и необработанное исключение уносит процесс — без записи в лог и без ответа UI.
    /// </para>
    /// </summary>
    public void OnMessage(string? message, Uri? source)
    {
        try
        {
            if (!IsTrustedSource(source))
            {
                _logger.Log($"Wrong source '{source}' — message dropped.", "ERROR");
                return;
            }

            if (string.IsNullOrEmpty(message))
                return;

            // Разбор — в Task.Run, а не здесь: у session_save payload это вся сессия со
            // скриншотами (мегабайты JSON), и разбор на потоке окна подвесил бы интерфейс.
            _ = Task.Run(() => HandleAsync(message));
        }
        catch (Exception ex)
        {
            // Последний рубеж. Сюда попадать не должно — HandleAsync ловит своё сам.
            _logger.Log($"WebMessage error: {ex}", "ERROR");
        }
    }

    /// <summary>
    /// Сообщение пришло от нашего UI.
    /// <para>
    /// <paramref name="source"/> = <c>null</c> означает «платформа не сообщила адрес», а НЕ
    /// «чужой источник»: отказ в этом случае заблокировал бы ВСЮ связь с UI, то есть приложение
    /// перестало бы работать целиком. Поэтому null пропускается с предупреждением в лог — тогда
    /// отсутствие адреса видно сразу, а не выглядит как «инструменты не работают».
    /// </para>
    /// </summary>
    private bool IsTrustedSource(Uri? source)
    {
        if (source is null)
        {
            _logger.Log("Message source is unknown — accepted without an origin check.", "WARN");
            return true;
        }

        return string.Equals(source.GetLeftPart(UriPartial.Authority), UiOrigin, StringComparison.OrdinalIgnoreCase);
    }

    private async Task HandleAsync(string message)
    {
        VsRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<VsRequest>(message, JsonSerializerOptions.Web);
        }
        catch (JsonException ex)
        {
            // Битый JSON — не запрос, отвечать не на что (CorrelationId неизвестен).
            _logger.Log($"Malformed VsRequest: {ex.Message}", "ERROR");
            return;
        }

        if (request is null)
            return;

        try
        {
            if (HandleNotification(request))
                return;

            _logger.Log($"WebMessage {request.Action} received.");
            var response = await _dispatcher.ExecuteAsync(request);
            _logger.Log($"WebMessage {request.Action} response result: {response.Success}.");

            Send(response);
        }
        catch (Exception ex)
        {
            // Ответить ОБЯЗАТЕЛЬНО: иначе UI ждёт полный таймаут и получает «Transport failure»
            // вместо причины. ExecuteAsync ловит своё сам, так что это — страховка от того,
            // что до ответа не дошло (например, сбой сериализации).
            _logger.Log($"WebMessage {request.Action} failed: {ex}", "ERROR");
            Send(new VsResponse
            {
                Success = false,
                CorrelationId = request.CorrelationId,
                Payload = ex.Message,
            });
        }
    }

    /// <summary>
    /// Обрабатывает действия, у которых нет ответа. Возвращает <c>true</c>, если запрос
    /// поглощён и отвечать на него не нужно.
    /// </summary>
    private bool HandleNotification(VsRequest request)
    {
        switch (request.Action)
        {
            case BasicEnum.UIReady:
                _logger.Log("UI is ready.");
                return true;

            case BasicEnum.LogError:
                LogFromUi(request.Payload);
                return true;

            case BasicEnum.SkipSSL:
                // TODO: отложено осознанно. Photino применяет эту настройку только при создании
                // окна (SetIgnoreCertificateErrorsEnabled), то есть переключение требует
                // перезапуска приложения. Сейчас флаг включён безусловно в Program.cs.
                // См. todo.md → «Standalone: SkipSSL».
                _logger.Log($"skip_ssl requested ({request.Payload}) — ignored: requires an app restart.", "WARN");
                return true;

            default:
                return false;
        }
    }

    /// <summary>
    /// <c>log_error</c> — fire-and-forget запись из UI в лог хоста
    /// (<c>VsBridge.PostLogAsync</c>, <c>UiErrorLogger</c>). Формат совпадает с хостом VS:
    /// <c>[Source] Message</c> плюс исключение отдельной строкой.
    /// </summary>
    private void LogFromUi(string? payload)
    {
        if (string.IsNullOrEmpty(payload))
            return;

        try
        {
            var entry = JsonSerializer.Deserialize<LogEntry>(payload, JsonSerializerOptions.Web);
            if (entry is null)
                return;

            var level = entry.Level == LogEntry.ErrorLevel ? "ERROR"
                : entry.Level == LogEntry.WarnLevel ? "WARN"
                : "INFO";

            var message = $"[{entry.Source}] {entry.Message}";
            if (!string.IsNullOrEmpty(entry.Exception))
                message += "\n" + entry.Exception;

            _logger.Log(message, level);
        }
        catch (JsonException)
        {
            // Битый payload от UI — молча игнорируем: ответа на log_error не ждут.
        }
    }

    /// <summary>
    /// Отправляет ответ в UI. Вызывается с фонового потока, поэтому отправка идёт через
    /// <see cref="PhotinoWindow.Invoke"/> — окно и его WebView принадлежат UI-потоку.
    /// </summary>
    private void Send(VsResponse response)
    {
        // Сериализация — ДО try/Invoke и внутри своего try: сбой сериализации иначе вылетел бы
        // из фоновой задачи в никуда, и UI ждал бы таймаут вместо причины.
        string json;
        try
        {
            json = JsonSerializer.Serialize(
                new VsResponseEnvelope { Type = nameof(VsResponse), Payload = response },
                JsonSerializerOptions.Web);
        }
        catch (Exception ex)
        {
            _logger.Log($"Serializing the response for '{response.CorrelationId}' failed: {ex}", "ERROR");
            return;
        }

        try
        {
            _window.Invoke(() =>
            {
                try
                {
                    _window.SendWebMessage(json);
                }
                catch (Exception ex)
                {
                    // Окно закрыли, пока инструмент работал: ответа ждать уже некому.
                    // Это НЕ ошибка инструмента, поэтому не эскалируем.
                    _logger.Log($"SendWebMessage failed: {ex.Message}", "WARN");
                }
            });
        }
        catch (Exception ex)
        {
            _logger.Log($"Dispatching the response to the UI thread failed: {ex.Message}", "ERROR");
        }
    }

    /// <summary>
    /// Конверт сообщения хоста → UI. Поле <c>type</c> — дискриминатор, который читает
    /// <c>handleIncomingMessage</c> в <c>app.js</c>; <c>payload</c> — сам <see cref="VsResponse"/>.
    /// </summary>
    private sealed class VsResponseEnvelope
    {
        public string Type { get; set; } = string.Empty;

        public VsResponse? Payload { get; set; }
    }
}
