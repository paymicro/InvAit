using Microsoft.JSInterop;
using Radzen;

namespace UIBlazor.Utils;

/// <summary>
/// Централизованный логгер ошибок UI. Каждый вызов fire-and-forget публикует <see cref="LogEntry"/>:
/// 1) в Console (браузерная JS-консоль — devtools), через async API;
/// 2) хосту (VS Output / VS Code OutputChannel) через <see cref="BasicEnum.LogError"/> —
///    без VsResponse и без _pendingRequests (как UIReady/SkipSSL).
/// Синхронная оболочка <see cref="Log"/> не крешит вызывающий код: все сбойные ветки глотаются.
/// </summary>
public class UiErrorLogger
{
    private readonly IJSRuntime _jsRuntime;

    public UiErrorLogger(IJSRuntime jsRuntime)
    {
        _jsRuntime = jsRuntime;
    }

    /// <summary>
    /// Raised for EVERY entry, synchronously, before the fire-and-forget publish. The chat
    /// transcript subscribes here to duplicate an ERROR into a technical note: the notification
    /// that reported it disappears after a few seconds, the note stays.
    /// <para>
    /// Synchronous on purpose - the note must exist by the time the caller returns. A subscriber
    /// that throws is swallowed like every other failure of this class.
    /// </para>
    /// </summary>
    public event Action<LogEntry>? EntryLogged;

    public void Log(string source, string message, Exception? ex = null, string level = LogEntry.ErrorLevel)
    {
        var entry = new LogEntry
        {
            Level = level,
            Source = source,
            Message = message,
            Exception = ex is null ? null : $"{ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}",
        };

        try
        {
            EntryLogged?.Invoke(entry);
        }
        catch (Exception subscriberFailure)
        {
            _ = ConsoleUtils.WriteLineAsync(
                $"[UiErrorLogger] EntryLogged subscriber failed: {subscriberFailure.Message}", CancellationToken.None);
        }

        // Fire-and-forget: вызывающий код (компоненты) не ждёт и не видит сбоев логирования.
        _ = PublishAsync(entry);
    }

    public void LogError(string source, string message, Exception? ex = null) => Log(source, message, ex, LogEntry.ErrorLevel);
    public void LogWarning(string source, string message, Exception? ex = null) => Log(source, message, ex, LogEntry.WarnLevel);

    private async Task PublishAsync(LogEntry entry)
    {
        // Браузерная консоль — всегда.
        await ConsoleUtils.WriteLineAsync(Format(entry), CancellationToken.None);

        // Хост-лог.
        try
        {
            await _jsRuntime.InvokeVoidAsync("postVsMessage", new VsRequest
            {
                Action = BasicEnum.LogError,
                Payload = JsonUtils.SerializeCompact(entry),
            });
        }
        catch (Exception ex)
        {
            // Мост может быть ещё не инициализирован или JS недоступен — не крешим UI.
            await ConsoleUtils.WriteLineAsync($"[UiErrorLogger] Failed to post log entry to host: {ex.Message}", CancellationToken.None);
        }
    }

    private static string Format(LogEntry entry)
        => $"[{entry.Level}] [{entry.Source}] {entry.Message}{(entry.Exception is null ? string.Empty : "\n" + entry.Exception)}";

    /// <summary>
    /// Longest text a technical note keeps. Provider error bodies are sometimes a whole HTML page;
    /// the note is a one-line trace, not a dump (the full text stays in the log).
    /// </summary>
    public const int NoteTextMaxLength = 200;

    /// <summary>One-line note text: line breaks folded, trimmed, truncated to <see cref="NoteTextMaxLength"/>.</summary>
    public static string ToNoteText(string text)
    {
        var line = text.ReplaceLineEndings(" ").Trim();
        return line.Length <= NoteTextMaxLength ? line : line[..NoteTextMaxLength] + "…";
    }

    /// <summary>Note text of a log entry: <c>source: message</c>, one line, truncated.</summary>
    public static string ToNoteText(LogEntry entry)
        => ToNoteText(string.IsNullOrWhiteSpace(entry.Source) ? entry.Message : $"{entry.Source}: {entry.Message}");
}

/// <summary>
/// Хелпер над Radzen <see cref="NotificationService"/>: логирует через <see cref="UiErrorLogger"/>
/// ДО показа notification — покрывает требование «логировать все ошибки, которые отображаются
/// NotificationService» в одной точке.
/// </summary>
public static class UiErrorLoggerNotifications
{
    /// <summary>Логирует и показывает error-notification (Summary + Detail).</summary>
    public static void NotifyError(this NotificationService notifications, UiErrorLogger logger,
        string summary, string? detail = null, string source = "Notification", Exception? ex = null,
        int duration = 10_000, bool showProgress = true)
    {
        logger.LogError(source, string.IsNullOrEmpty(detail) ? summary : $"{summary}: {detail}", ex);
        notifications.Notify(new NotificationMessage
        {
            Severity = NotificationSeverity.Error,
            Summary = summary,
            Detail = detail ?? string.Empty,
            Duration = duration,
            ShowProgress = showProgress,
        });
    }

    /// <summary>Логирует (WARN) и показывает warning-notification.</summary>
    public static void NotifyWarning(this NotificationService notifications, UiErrorLogger logger,
        string summary, string? detail = null, string source = "Notification", Exception? ex = null,
        int duration = 10_000, bool showProgress = true)
    {
        logger.LogWarning(source, string.IsNullOrEmpty(detail) ? summary : $"{summary}: {detail}", ex);
        notifications.Notify(new NotificationMessage
        {
            Severity = NotificationSeverity.Warning,
            Summary = summary,
            Detail = detail ?? string.Empty,
            Duration = duration,
            ShowProgress = showProgress,
        });
    }
}
