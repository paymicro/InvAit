using Radzen;
using ConversationSession = UIBlazor.Models.ConversationSession;

namespace UIBlazor.Components;

public partial class AiChat : RadzenComponent
{
    /// <summary>Result content of a tool call that never produced one.</summary>
    private const string InterruptedToolResultContent =
        "The tool call was not executed (run interrupted before the result was produced).";

    /// <summary>
    /// Guarantees a Result for EVERY call of a batch: a batch interrupted by cancellation, an
    /// exception or an unresolved approval must not leave a tool call without an answer.
    /// </summary>
    private void EnsureToolResults(IEnumerable<ToolCall>? calls)
    {
        if (calls is null)
            return;

        foreach (var toolCall in calls)
        {
            if (toolCall.Result is not null)
                continue;

            toolCall.ApprovalStatus = ToolApprovalStatus.Rejected;
            toolCall.Result = new ToolResult
            {
                Success = false,
                Content = InterruptedToolResultContent,
                Name = toolCall.Function.Name,
                DisplayName = ToolResult.GetDisplayName(false,
                    ToolManager.GetTool(toolCall.Function.Name)?.DisplayName ?? toolCall.Function.Name)
            };
        }
    }

    private void NotifyIfNeeded(CompletionsResult result)
    {
        if (result.FinishReason?.Equals("length", StringComparison.OrdinalIgnoreCase) == true)
        {
            NotificationService.NotifyError(UiErrorLogger, SharedResource.ErrorFinishByLength, null, "Completions", duration: 30_000);
        }

        if (!string.IsNullOrEmpty(result.Error))
        {
            NotificationService.NotifyError(UiErrorLogger, result.Error, null, "Completions", duration: 30_000);
        }
    }

    private void HandleCancellation(VisualChatMessage message)
    {
        if (string.IsNullOrEmpty(message.Content))
        {
            message.Content = "Cancelled by user...";
        }

        if (message.ToolCalls is { Count: > 0 })
        {
            foreach (var toolCall in message.ToolCalls)
            {
                toolCall.ApprovalStatus = ToolApprovalStatus.Rejected;
                toolCall.Result ??= new ToolResult
                {
                    Success = false,
                    // Never an EMPTY tool message: it is part of the wire history of the next
                    // turn and some providers reject empty tool content.
                    Content = InterruptedToolResultContent,
                    Name = toolCall.Function.Name,
                    DisplayName = "❌ Cancelled"
                };
            }
        }
    }

    /// <summary>
    /// Owns the UI retry protocol of ONE turn: the notification, the retry badge with its
    /// countdown, and the removal of the partial turn so the next attempt starts from a clean
    /// history.
    /// </summary>
    /// <returns>
    /// True when the caller should re-enter the SAME turn; false when the failure is terminal
    /// (retry budget exhausted, or the user cancelled during the countdown).
    /// </returns>
    private async Task<bool> HandleErrorAsync(VisualChatMessage message, Exception ex,
        int retryCount, ConversationSession session, CancellationToken cancellationToken)
    {
        var maxRetries = CommonSettingsProvider.Current.MaxRetries;
        Logger.LogError(ex, "Getting response error");

        // A failure that cannot succeed on a repeat must not spend the budget. Without this the
        // user waited ~19 minutes (10 attempts, 2/5/10/20s backoff) to be told about a wrong API
        // key or a model that does not exist - answers that were knowable immediately.
        // A non-LlmApiException is our own bug, not a transport hiccup: fail loudly at once.
        var retryable = ex is LlmApiException { IsRetryable: true };

        // The counter is only meaningful when the budget is actually being spent: a permanent
        // failure would otherwise announce "[1/10]" while no second attempt will ever happen.
        NotificationService.NotifyError(
            UiErrorLogger,
            retryable ? $"[{retryCount}/{maxRetries}] Response error" : "Response error",
            ex.Message, "HTTP transport", ex, duration: 25_000);

        if (!retryable && retryCount < maxRetries)
        {
            Logger.LogWarning(ex, "Permanent failure, not retried (would fail identically).");
        }

        if (!retryable || retryCount >= maxRetries)
        {
            // Финал: перезаписываем контент текстом ошибки. При ретраебельной ошибке контент
            // НЕ трогаем — сообщение будет удалено перед retry, перезапись здесь была бы мёртвой
            // работой (и затирала бы частичный ответ модели).
            // The attempt counter is only meaningful when the budget was actually spent; a
            // permanent failure reports the reason alone ("[1/10]" would claim nine attempts).
            message.Content = retryable
                ? $"Error: {ex.Message} [{retryCount}/{maxRetries}]"
                : $"Error: {ex.Message}";
            // Tool calls of the abandoned turn still need an answer for the wire history.
            EnsureToolResults(message.ToolCalls);
            // The error text is part of the history: persist it now, not only on the next run.
            await ChatService.SaveSessionAsync();
            return false;
        }

        // A 429 is a rate limit, not a hiccup: the status switches the schedule to a
        // minute-per-attempt backoff (RetryHandler). Everything else keeps the 2/5/10/20 s table.
        var delay = RetryHandler.GetRetryDelay(retryCount, (ex as LlmApiException)?.StatusCode);

        message.MaxRetryAttempts = maxRetries;
        message.RetryAttempt = retryCount;

        try
        {
            await RetryHandler.WaitForRetryAsync(delay, i =>
            {
                message.RetryCountdown = i;
                InvokeAsync(StateHasChanged);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            message.RetryCountdown = 0;
        }

        // Only the failed turn is dropped: completed turns keep their content and tool results,
        // so the retried turn sees a consistent history instead of a wiped chain.
        session.RemoveMessage(message.Id);

        // ...but the failed attempt leaves a trace. The partial turn is gone, so without this the
        // transcript would show retries only in the log — and only the LAST failure would ever be
        // visible, as the error text of the terminal turn. The note is added AFTER the removal so
        // it lands where the failed turn was, and it is added AFTER the countdown so a run the
        // user cancels mid-wait leaves no "retrying" line behind.
        //
        // The line carries only the attempt numbers and the reason: the word "Retry" is the
        // rendered TITLE of the note (SharedResource.RetryNoteTitle), so the title exists once in
        // the UI and the persisted content stays comparable across attempts.
        AppendNote(session, TechnicalNoteKind.Retry,
            $"{string.Format(SharedResource.RetryNoteFormat, retryCount, maxRetries, ClockText.Format(delay * 1000.0, roundUp: true))} — {DescribeError(ex)}",
            anchor: null);

        return true;
    }

    /// <summary>
    /// Spends one retry attempt on a turn that delivered NOTHING (no content, no reasoning, no tool
    /// calls) - a shape providers produce with an all-null delta, which the mapper drops so the stream
    /// just ends. Such a turn is an ATTEMPT, not an answer.
    /// <para>
    /// The countdown runs on the empty bubble (it IS the retry indicator); only then is the failed
    /// attempt swapped for a technical note, so a cancelled wait leaves nothing behind.
    /// </para>
    /// </summary>
    /// <param name="retryCount">Attempt number, shared with <see cref="HandleErrorAsync"/>.</param>
    /// <returns>
    /// True to retry. False when the budget is gone OR the wait was cancelled - the caller tells those
    /// apart by <c>runToken</c>.
    /// </returns>
    private async Task<bool> HandleEmptyTurnAsync(VisualChatMessage message, int retryCount,
        ConversationSession session, CancellationToken cancellationToken)
    {
        var maxRetries = CommonSettingsProvider.Current.MaxRetries;

        Logger.LogWarning("Empty LLM response (attempt {Attempt}/{MaxRetries}).", retryCount, maxRetries);

        if (retryCount >= maxRetries)
            return false;

        var delay = RetryHandler.GetRetryDelay(retryCount);

        message.MaxRetryAttempts = maxRetries;
        message.RetryAttempt = retryCount;

        try
        {
            await RetryHandler.WaitForRetryAsync(delay, i =>
            {
                message.RetryCountdown = i;
                InvokeAsync(StateHasChanged);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            message.RetryCountdown = 0;
        }

        session.RemoveMessage(message.Id);

        // Trace of the failed attempt: without it a run that stalled through its backoff would
        // explain nothing (the note is never context - see IsTechnical).
        AppendNote(session, TechnicalNoteKind.Retry,
            $"{string.Format(SharedResource.RetryNoteFormat, retryCount, maxRetries, ClockText.Format(delay * 1000.0, roundUp: true))} — " +
            SharedResource.RetryNoteEmptyResponse,
            anchor: null);

        return true;
    }

    /// <summary>
    /// One-line description of a failure for a technical note: the first line, truncated.
    /// </summary>
    private static string DescribeError(Exception ex)
    {
        var text = UiErrorLogger.ToNoteText(ex.Message);
        return text.Length == 0 ? ex.GetType().Name : text;
    }

    /// <summary>
    /// Duplicates an ERROR-level log entry into the transcript as a technical note. The notification
    /// that reported it is gone after a few seconds; the note stays, so the user can still see what
    /// happened after the fact.
    /// <para>
    /// WARN is not duplicated: a warning is a hint, and the transcript would fill with them.
    /// </para>
    /// </summary>
    private void OnErrorLogged(LogEntry entry)
    {
        if (entry.Level != LogEntry.ErrorLevel)
            return;

        var text = UiErrorLogger.ToNoteText(entry);
        if (text.Length == 0)
            return;

        try
        {
            var session = ChatService.Session;

            // An empty session shows the recent-sessions picker: a lone divider row would replace it.
            if (session.GetMessageCount() == 0)
                return;

            // Only a RUN has a turn being written: outside a run the transcript is complete and a
            // note belongs at its end, not in front of a turn it has nothing to do with.
            var anchor = IsLoading ? TrailingTurnBubble(session) : null;
            if (AppendNote(session, TechnicalNoteKind.Error, text, anchor))
                _ = InvokeAsync(StateHasChanged);
        }
        catch (Exception ex)
        {
            // A note ABOUT an error must not become a source of errors.
            _ = ConsoleUtils.WriteLineAsync($"[AiChat] Failed to add an error note: {ex.Message}", CancellationToken.None);
        }
    }

    /// <summary>
    /// Adds one line to the transcript's technical trace: it joins the ERROR note it lands next to
    /// (the failure it describes is already reported there), otherwise it opens a new note of the
    /// given kind.
    /// <para>
    /// A line that is already in that note is dropped: a retry storm repeats the same failure ten
    /// times and must not grow the row. A DIFFERENT line is APPENDED instead of replacing anything:
    /// two failures with different reasons are two facts, and collapsing them would lose one.
    /// </para>
    /// <para>
    /// Retry notes never join each other: every attempt is its own row, which is what makes a run
    /// that spent six attempts readable at a glance.
    /// </para>
    /// </summary>
    /// <param name="anchor">
    /// Message the new note goes BEFORE, or <c>null</c> to append at the end. The bubble of the turn
    /// that is being written is the anchor: the note explains it from above and the bubble keeps the
    /// last word. A COMPLETED turn is never an anchor - after the failed bubble was removed it is
    /// the last message, and a note in front of it would read as a comment on the wrong turn.
    /// </param>
    /// <returns>True when the trace changed (the caller then repaints).</returns>
    private static bool AppendNote(ConversationSession session, TechnicalNoteKind kind, string text,
        VisualChatMessage? anchor)
    {
        var messages = session.GetMessagesSnapshot();
        var previous = anchor is null
            ? (messages.Count > 0 ? messages[^1] : null)
            : (messages.Count > 1 ? messages[^2] : null);

        if (previous is { IsTechnical: true, NoteKind: TechnicalNoteKind.Error } note)
        {
            if (note.Content.Split('\n').Any(line => string.Equals(line, text, StringComparison.Ordinal)))
                return false;

            session.UpdateMessage(note.Id, $"{note.Content}\n{text}");
            return true;
        }

        var created = VisualChatMessage.CreateTechnical(text, kind);
        if (anchor is not null && session.InsertBefore(anchor.Id, created))
            return true;

        session.AddMessage(created);
        return true;
    }

    /// <summary>
    /// The bubble of the turn that is still being written: the last message, when it is an
    /// assistant bubble and not a note. <c>null</c> when the transcript ends with anything else.
    /// </summary>
    private static VisualChatMessage? TrailingTurnBubble(ConversationSession session)
    {
        var messages = session.GetMessagesSnapshot();
        return messages.Count > 0 && messages[^1] is { IsTechnical: false, Role: ChatMessageRole.Assistant } bubble
            ? bubble
            : null;
    }
}
