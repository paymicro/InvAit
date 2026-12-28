using Radzen;
using ConversationSession = UIBlazor.Models.ConversationSession;

namespace UIBlazor.Components;

public partial class AiChat : RadzenComponent
{
    /// <summary>
    /// Ручное сжатие: /compress, кнопка на плашке, хинт в поле ввода. Во время прогона не
    /// отменяет его и не теряется, а встаёт в очередь — дренаж в
    /// <see cref="DrainQueuedWorkAsync"/>.
    /// </summary>
    private async Task CompressCommandAsync()
    {
        // Сжатие уже идёт (ручное или невидимый mid-run gate): второе переписало бы историю
        // из двух снапшотов. Бейдж в шапке есть, но без уведомления команда снова выглядит
        // как молчание.
        if (_isCompressing)
        {
            NotificationService.Notify(NotificationSeverity.Info,
                SharedResource.CommandCompressAlreadyRunning, duration: 4_000);
            return;
        }

        if (IsLoading || _draining)
        {
            // Прогон в полёте: сжатие сейчас отменило бы ответ, который пользователь смотрит,
            // и гонялось бы с историей. Ставим в очередь и отвечаем на нажатие каждый раз:
            // прогон из нескольких туров, и молчание на втором нажатии — та же потерянная
            // команда, только тише.
            _compressQueued = true;
            NotificationService.Notify(NotificationSeverity.Info,
                SharedResource.CommandCompressQueued, SharedResource.CommandCompressQueuedDetail, 6_000);
            return;
        }

        await RunCompressAsync();
    }

    /// <summary>
    /// The compression itself, without the busy test: <see cref="CompressCommandAsync"/> queues a
    /// command typed while the chat is busy, while the drain (the one that IS the busy state) must
    /// run the step it took out of the queue.
    /// </summary>
    private async Task RunCompressAsync()
    {
        // Запущенное вручную сжатие закрывает отложенный запрос: очередь — напоминание,
        // а не долг.
        _compressQueued = false;

        await CancelResponseAsync();
        _cts = new CancellationTokenSource();
        IsLoading = true;
        await InvokeAsync(StateHasChanged);
        try
        {
            await CompressAsync(ChatService.Session, 0, _cts.Token);
        }
        finally
        {
            IsLoading = false;
            await InvokeAsync(StateHasChanged);
            await DrainQueuedWorkAsync();
        }
    }

    /// <summary>
    /// Сжатие сессии. Полностью прозрачный для пользователя процесс.
    /// Выглядит как еще один промежуточный запрос и реорганизация сообщений.
    /// </summary>
    /// <remarks>
    /// The session is passed in explicitly: a run compresses the session it is PINNED to, not
    /// whatever <see cref="IChatService.Session"/> currently points at. The summary stream is
    /// swallowed here - the user only sees the compression badge + notification.
    /// </remarks>
    /// <param name="retryCount">Количество повторов</param>
    /// <returns>Сжалась ли сессия. False если завершилось ошибкой или отменой</returns>
    private async Task<bool> CompressAsync(ConversationSession session, int retryCount, CancellationToken cancellationToken)
    {
        _isCompressing = true;
        var assistantMessage = VisualChatMessage.CreateStreaming("## ♻ \n\n");
        session.AddMessage(assistantMessage);
        await InvokeAsync(StateHasChanged);

        var completions = new CompletionsResult();

        try
        {
            await ChatService.ProcessStreamAsync(
                 assistantMessage,
                 ChatService.CompressSessionAsync(session, completions, cancellationToken),
                 onToolCallsUpdate: toolCalls =>
                 {
                     assistantMessage.ToolCalls = toolCalls;
                     assistantMessage.IsShouldRender = true;
                 },
                 onStateChange: () =>
                 {
                     assistantMessage.Model ??= completions.Model;
                     InvokeAsync(StateHasChanged);
                 },
                 completions,
                 cancellationToken);

            // Каждое сообщение готовится лениво при первой материализации (MessageListView ->
            // MessagePresentation.Prepare). Полный проход здесь был ещё одним блокирующим циклом
            // на WASM-потоке.

            // Компрессия вставляет саммари на место сжатой середины истории; служебный
            // пузырь «♻», в который стримилось саммари, больше не нужен — иначе в конце чата
            // остался бы второй (невидимый) экземпляр сводки. При ошибке/отмене пузырь
            // остаётся: в нём текст ошибки.
            //
            // НЕ прокручиваем к сводке: она теперь в СЕРЕДИНЕ истории, а пользователь смотрит
            // в конец чата (там идёт работа). Насильный скролл вверх по длинной истории сбивает
            // с толку; раскрытие — по клику на уведомление (OnCompressionNotificationClick).
            session.RemoveMessage(assistantMessage.Id);
            await ChatService.SaveSessionAsync();
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            HandleCancellation(assistantMessage);
            return false;
        }
        catch (Exception ex)
        {
            // Retry the COMPRESSION (not the run): HandleErrorAsync removed the partial bubble.
            if (!await HandleErrorAsync(assistantMessage, ex, ++retryCount, session, cancellationToken))
                return false;

            return await CompressAsync(session, retryCount, cancellationToken);
        }
        finally
        {
            _isCompressing = false;
            assistantMessage.IsStreaming = false;
            await InvokeAsync(StateHasChanged);
        }
    }

    /// <summary>
    /// Manual compression from the archive plaque. Reuses the existing /compress path: the plaque is
    /// where the context cost is visible, so the action that reduces it belongs next to the number.
    /// </summary>
    private async Task CompressFromPlaqueAsync()
    {
        await HandleCommandAsync(BuiltInCommand.Compress);
    }

    /// <summary>
    /// Any compression (manual /compress, mid-run gate) makes the chat look frozen: the summary
    /// stream is consumed by the service, so nothing arrives in the UI. Show the busy badge.
    /// Sub-agent branches are filtered out — their own view has an indicator.
    /// </summary>
    private void OnCompressionStarted(ConversationSession session)
    {
        if (!ReferenceEquals(session, ChatService.Session))
            return;

        _isCompressing = true;
        _ = InvokeAsync(StateHasChanged);
    }

    /// <summary>
    /// The history was rewritten and the summary sits in the MIDDLE of the chat, while the user
    /// keeps looking at the bottom (a mid-run compression happens while the run is still
    /// streaming). No forced scroll — that would yank the view away from the live output.
    /// The notification tells what happened and reveals the summary on click.
    /// </summary>
    private void OnCompressionCompleted(CompressionReport report)
    {
        if (!ReferenceEquals(report.Session, ChatService.Session))
            return;

        _isCompressing = false;
        _ = InvokeAsync(() =>
        {
            NotificationService.Notify(
                NotificationSeverity.Info,
                SharedResource.ContextCompressed,
                string.Format(SharedResource.ContextCompressedDetail, report.CollapsedCount),
                8_000,
                OnCompressionNotificationClick,
                closeOnClick: false,
                payload: report.Summary.Id);
            StateHasChanged();
        });
    }

    /// <summary>
    /// Click-to-reveal: scrolls to the summary ONLY when the user asks for it.
    /// </summary>
    private void OnCompressionNotificationClick(NotificationMessage message)
    {
        if (message.Payload is string summaryId)
            _ = ScrollToMessageAsync(summaryId);
    }
}
