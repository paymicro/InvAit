using Radzen;
using ConversationSession = UIBlazor.Models.ConversationSession;

namespace UIBlazor.Components;

public partial class AiChat : RadzenComponent
{
    private async Task GetAiResponseAsync()
    {
        await CancelResponseAsync();

        // ONE token source per RUN (not per turn): every turn and every retry of the run shares
        // it. The old code re-entered GetAiResponseAsync after each tool turn, which cancelled
        // its own token and created a new one - inside a turn loop that breaks approval and
        // compression cancellation (the re-entry cancelled the approval gate of the next turn).
        _cts = new CancellationTokenSource();
        try
        {
            await GetAiResponseInternalAsync(_cts.Token);
        }
        finally
        {
            // Отложенная работа срабатывает здесь, а не в finally самого прогона: к этому
            // моменту терминальное состояние уже наступило (IsLoading == false, история
            // финальна), так что и сжатие, и ответ на отложенное сообщение видят законченную
            // сессию, а не гоняются с прогоном, в который их набрали. Сам дренаж — в finally,
            // чтобы упавший прогон не оставил флаг взведённым до следующего прогона.
            await DrainQueuedWorkAsync();
        }
    }

    /// <summary>
    /// One agent run: pins the session, opens the interject window, runs the turn loop and
    /// guarantees the terminal state (IsLoading, closed messages, persisted session).
    /// </summary>
    private async Task GetAiResponseInternalAsync(CancellationToken runToken)
    {
        IsLoading = true;

        // Paint the loading state NOW, not on the first token. IsLoading is a plain auto-property
        // (no re-render on set), so without this the Cancel button and the busy state stayed
        // invisible until the first delta arrived - a run that had not produced a byte yet looked
        // like a frozen input with no way out.
        await InvokeAsync(StateHasChanged);

        // The run is PINNED to the session it started in: every turn message, tool result and
        // error goes there even if the current session reference changes underneath (autosave
        // persists by instance, so nothing is lost).
        var runSession = ChatService.Session;
        // Baseline of the user messages THIS run was asked to answer: a bubble present here is
        // served by this run even when it ends without a visible answer (budget spent -> technical
        // note). Without the baseline the end-of-run check below would read that same bubble as
        // "unanswered" again and re-queue it forever.
        var userIdsAtRunStart = UserMessageIds(runSession);

        // A flag armed while this run was starting (the await before it: CancelResponseAsync) is
        // already covered by the baseline: this run reads the session for its first turn, so the
        // message IS answered here and a leftover flag would start a second run over the same
        // history once the drain loop re-checks.
        _messageQueued = false;

        try
        {
            // Interject window: while the loop streams, user messages are appended to the
            // session and picked up at the END of the current turn (the next turn rebuilds the
            // request from the session). Open for the whole loop, the mid-run compression gate
            // included - that gate runs INSIDE a run, so the message stays in it. A gate that
            // FAILS ends the run before the next turn; the interject is then answered by the
            // end-of-run check below, not by the loop.
            _acceptInterjects = true;
            await RunTurnsAsync(runSession, runToken);
        }
        finally
        {
            _acceptInterjects = false;

            // An interject the loop never got to answer: a cancelled turn, an empty answer that
            // spent the budget and a failed tool batch all leave the loop through a `return`
            // that never looks for a new user message, so the user's bubble stayed at the end
            // of the history with nobody to answer it. Not after a cancellation - the user asked
            // the stop. Three conditions, all needed: the WIRE tail (technical notes are not
            // context, so an error note after the bubble must not hide it) is a user message, it
            // arrived DURING this run - a message the run started with was served, and re-queueing
            // it would loop on a run that ends in a technical note - and the run's session is still
            // the current one: HandleSessionChanged cleared the queue when the conversation was
            // switched, and re-arming it here would answer someone else's history. A terminal
            // ERROR bubble left last is NOT a reason to re-queue: it is the answer of a turn that
            // was already built from this session, so the model has seen the message.
            if (!runToken.IsCancellationRequested && ReferenceEquals(runSession, ChatService.Session))
            {
                var unanswered = runSession.GetMessagesSnapshot()
                    .LastOrDefault(m => !m.IsTechnical);
                if (unanswered is { Role: ChatMessageRole.User } && !userIdsAtRunStart.Contains(unanswered.Id))
                    _messageQueued = true;
            }

            // A turn may be abandoned mid-stream (error without retry budget, cancellation,
            // interrupted tool batch): close every message. A message left IsStreaming=true is
            // filtered out of the wire history forever and renders as a frozen bubble.
            foreach (var openMessage in runSession.GetMessagesSnapshot())
            {
                if (!openMessage.IsStreaming)
                    continue;
                openMessage.IsStreaming = false;
                openMessage.IsShouldRender = true;
            }

            // Terminal state of the run (success, error or cancellation) is always persisted:
            // this is the safety net on top of the autosave invariant (nothing may be lost
            // because a caller forgot to save). ONE write per run, not per turn.
            await ChatService.SaveSessionAsync();
            IsLoading = false;
            await InvokeAsync(StateHasChanged);
        }
    }

    /// <summary>
    /// The agent turn loop: ONE LLM call per iteration, tools executed between the calls, the
    /// request history rebuilt from the session at the start of EVERY turn (see
    /// <see cref="IChatService.GetTurnCompletionsAsync"/>). Compression, message edits,
    /// deletions, interjects and mode switches applied between turns therefore reach the model
    /// without any extra sync plumbing.
    /// </summary>
    private async Task RunTurnsAsync(ConversationSession runSession, CancellationToken runToken)
    {
        // Run-level state (FinishReason / Error / iteration cap), reported ONCE per run.
        var lastCapture = new CompletionsResult();

        try
        {
            for (var iteration = 0; ; iteration++)
            {
                if (runToken.IsCancellationRequested)
                    return;

                // Compression gate: checked before EVERY turn (the first check covers the
                // start-of-run threshold too). The summary stream is swallowed here; the user
                // sees the badge + the notification raised by the service events.
                if (ChatService.NeedsCompression(runSession))
                {
                    var compressed = await CompressAsync(runSession, 0, runToken);
                    if (!compressed || runToken.IsCancellationRequested)
                        return;
                }

                // Interject baseline for THIS turn: message identity (Revision as a cheap gate),
                // never a numeric index - compression rewrites the history and shifts every
                // position, an index would re-read old turns or miss the new one.
                var revisionBeforeTurn = runSession.Revision;
                var userIdsBeforeTurn = UserMessageIds(runSession);

                // Per-turn state: a FRESH capture and FRESH callbacks per turn (a stale closure
                // would keep writing the previous turn's capture - message.Model got lost).
                var capture = new CompletionsResult();
                lastCapture = capture;

                var message = await RunSingleTurnAsync(runSession, capture, runToken);
                if (message is null)
                    return; // cancelled, or an answer that stayed empty until the budget ran out

                // The user cancelled between the turn and the batch: nothing may execute now
                // (PrepareToolsForApprovals would re-register waiters of an aborted run).
                if (runToken.IsCancellationRequested)
                    return;

                var calls = capture.AccumulatedToolCalls;
                if (calls is not { Count: > 0 })
                {
                    // A plain text turn ends the run - unless the user interjected while it
                    // streamed: the new user message must be answered by another turn.
                    if (!HasNewUserMessage(runSession, revisionBeforeTurn, userIdsBeforeTurn))
                        return;
                    continue;
                }

                if (!await ExecuteToolBatchAsync(message, calls, runSession, runToken))
                    return; // cancelled / interrupted mid-batch: no further LLM call
            }
        }
        finally
        {
            NotifyIfNeeded(lastCapture);
        }
    }

    /// <summary>
    /// Streams exactly ONE LLM turn into its own message and returns it, or <c>null</c> when the run
    /// must stop: cancelled (before the first token or during the countdown), or an answer that stayed
    /// empty until the budget ran out. A terminal TRANSPORT error returns its bubble - there the error
    /// text IS the answer.
    /// <para>
    /// The bubble is added EAGERLY: it is the only feedback that the run started, and it hosts the
    /// Cancel button and the retry countdown. It cannot pollute the history - while streaming it is
    /// excluded as the <c>live</c> message of its own request, and a turn without payload is removed
    /// before the retry.
    /// </para>
    /// <para>
    /// Retries wrap THIS turn only (<see cref="HandleErrorAsync"/>, <see cref="HandleEmptyTurnAsync"/>,
    /// one shared budget): re-entering the request cannot start a second run or cancel our own token.
    /// </para>
    /// </summary>
    private async Task<VisualChatMessage?> RunSingleTurnAsync(
        ConversationSession runSession, CompletionsResult capture, CancellationToken runToken)
    {
        for (var retryCount = 0; ;)
        {
            var turnMessage = VisualChatMessage.CreateStreaming();

            // The bubble exists from the first millisecond. Eager, not on-first-token: the run
            // looks hung otherwise - no placeholder, no streaming indicator and no Cancel button
            // until the provider's first byte (which can take seconds). The empty turn is still
            // impossible to persist: no payload means it is removed again at the end of this method.
            runSession.AddMessage(turnMessage);
            await InvokeAsync(StateHasChanged);

            // A payload repaints THIS message only. Going through the parent re-rendered the
            // whole transcript on every token (SetParameters + ShouldRender over every message in
            // the session); with a long history that dominated the frame budget. The bubble
            // subscribes to the message itself, so the cost per token is one component.
            // Parent-level renders stay at structural moments (message added/removed, run end).
            void Refresh() => turnMessage.NotifyChanged();

            try
            {
                await ChatService.ProcessStreamAsync(
                    turnMessage,
                    ChatService.GetTurnCompletionsAsync(runSession, turnMessage, null, capture, runToken),
                    onToolCallsUpdate: toolCalls =>
                    {
                        turnMessage.ToolCalls = toolCalls;
                        turnMessage.IsShouldRender = true;
                        Refresh();
                    },
                    onStateChange: () =>
                    {
                        turnMessage.Model ??= capture.Model;
                        Refresh();
                    },
                    capture,
                    runToken);

                // The badge (Tokens/ReasoningTokens/Timings) is stamped by ProcessStreamAsync
                // against THIS turn's capture: timings are per-turn, never per-run.
                turnMessage.Model ??= capture.Model;

                if (!HasPayload(turnMessage))
                {
                    // Silent model: the attempt is a FAILED attempt, not an answer, so it spends the
                    // same budget a thrown failure spends.
                    if (!await HandleEmptyTurnAsync(turnMessage, ++retryCount, runSession, runToken))
                    {
                        if (runToken.IsCancellationRequested)
                        {
                            runSession.RemoveMessage(turnMessage.Id);
                            await InvokeAsync(StateHasChanged);
                            return null;
                        }

                        // Budget spent. The outcome must be visible, but NOT as an assistant turn: a
                        // bubble would travel into the next request and the model would read our
                        // diagnostic as its own last words. So it is a technical note - same channel
                        // the retried attempts used.
                        runSession.RemoveMessage(turnMessage.Id);
                        runSession.AddMessage(VisualChatMessage.CreateTechnical(
                            string.Format(SharedResource.EmptyResponseAfterRetries,
                                CommonSettingsProvider.Current.MaxRetries)));
                        await ChatService.SaveSessionAsync();
                        await InvokeAsync(StateHasChanged);
                        return null;
                    }

                    // HandleEmptyTurnAsync removed the failed attempt: retry with a FRESH message.
                    continue;
                }

                turnMessage.IsShouldRender = true;
                await InvokeAsync(StateHasChanged);
                return turnMessage;
            }
            catch (OperationCanceledException) when (runToken.IsCancellationRequested)
            {
                // Payload is read BEFORE HandleCancellation: the handler writes
                // "Cancelled by user..." into an empty message, so asking afterwards always says
                // "non-empty" and a bubble that carries nothing survives the cancel.
                if (!HasPayload(turnMessage))
                {
                    // Cancelled before the first token: nothing arrived, so nothing stays. The user
                    // knows they cancelled - a bubble reporting it is noise, and an assistant turn
                    // with no text is unusable context for the next request.
                    runSession.RemoveMessage(turnMessage.Id);
                    await InvokeAsync(StateHasChanged);
                    return null;
                }

                // A partial answer or an open tool batch must stay: the tool calls need results in
                // the wire history, and the text the model already produced is worth keeping.
                HandleCancellation(turnMessage);
                return turnMessage;
            }
            catch (Exception ex)
            {
                // The failure must be visible: the bubble is already in the session and carries
                // the error text after HandleErrorAsync.
                if (!await HandleErrorAsync(turnMessage, ex, ++retryCount, runSession, runToken))
                {
                    // Terminal, and possibly with nothing to show: the bubble was added eagerly, so
                    // an attempt that produced no payload (cancelled during the countdown, budget
                    // spent on a permanent failure) has to be taken back - an empty assistant turn
                    // is unusable context and a frozen bubble on screen. When the budget ran out
                    // HandleErrorAsync wrote the error text, so the bubble stays.
                    if (!HasPayload(turnMessage))
                    {
                        runSession.RemoveMessage(turnMessage.Id);
                        await InvokeAsync(StateHasChanged);
                    }

                    return null;
                }

                // HandleErrorAsync removed the partial turn from the session: retry the SAME
                // turn with a FRESH message (reusing the object would duplicate its content).
            }
        }
    }

    /// <summary>
    /// Executes the tool calls of ONE turn through the existing approval/execution path.
    /// <para>
    /// Approvals are prepared EXACTLY ONCE for the whole batch: the method cancels every pending
    /// gate and re-registers the ask_user waiters first, so a second call would drop decisions
    /// the user already made. ProcessToolCallsAsync then runs the batch.
    /// </para>
    /// <para>
    /// A <c>switch_mode</c> call inside the batch changes the mode for the REST of the batch
    /// (the handler receives ONE mode per call), so the batch is split at the switch and the
    /// remainder runs under the NEW mode: a call the new mode forbids is rejected by the
    /// handler with a stub result instead of being executed.
    /// </para>
    /// </summary>
    /// <returns>True when the batch completed; false when the run was cancelled or failed.</returns>
    private async Task<bool> ExecuteToolBatchAsync(VisualChatMessage message, List<ToolCall> calls,
        ConversationSession runSession, CancellationToken runToken)
    {
        // Same objects: the results render live on this turn message.
        message.ToolCalls = calls;
        message.IsShouldRender = true;

        ToolCallHandler.PrepareToolsForApprovals(calls);
        await InvokeAsync(StateHasChanged);

        try
        {
            var start = 0;
            while (start < calls.Count)
            {
                runToken.ThrowIfCancellationRequested();

                // Up to and INCLUDING the next switch_mode call (or the whole remainder):
                // the mode change must be visible to the handler of the following slice.
                var switchIndex = calls.FindIndex(start, call => call.Function.Name == BasicEnum.SwitchMode);
                var end = switchIndex < 0 ? calls.Count : switchIndex + 1;

                await ToolCallHandler.ProcessToolCallsAsync(calls.GetRange(start, end - start), runSession.Mode, runToken);
                start = end;
            }
        }
        catch (OperationCanceledException) when (runToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Tool batch execution failed");
            NotificationService.NotifyError(UiErrorLogger, "Tool execution failed", ex.Message, "Tools", ex);
            return false;
        }
        finally
        {
            // Whatever interrupted the batch, EVERY call needs a Result - an
            // assistant(tool_calls) turn without matching tool messages is a hard API 400 on
            // the next turn.
            EnsureToolResults(calls);
            message.IsShouldRender = true;
            await InvokeAsync(StateHasChanged);
        }

        return !runToken.IsCancellationRequested;
    }

    /// <summary>
    /// True when the turn carries payload (text, reasoning or tool calls) - i.e. it is an ANSWER.
    /// <para>
    /// Whitespace-only is nothing: `ConversationSession.IsEmptyAssistant` drops such a turn from the
    /// wire anyway, so accepting it here would leave an invisible bubble the model never sees.
    /// </para>
    /// </summary>
    private static bool HasPayload(VisualChatMessage message)
        => !string.IsNullOrWhiteSpace(message.Content)
           || !string.IsNullOrWhiteSpace(message.ReasoningContent)
           || message.ToolCalls is { Count: > 0 };

    /// <summary>Ids of the user messages of the session (interject baseline).</summary>
    private static HashSet<string> UserMessageIds(ConversationSession session)
        => session.GetMessagesSnapshot()
            .Where(m => m.Role == ChatMessageRole.User)
            .Select(m => m.Id)
            .ToHashSet();

    /// <summary>
    /// True when the user appended a message while the turn streamed. Detected by message
    /// identity (Revision only as a cheap "something changed" gate), never by a numeric index:
    /// compression rewrites the history and shifts every position.
    /// </summary>
    private static bool HasNewUserMessage(ConversationSession session, long revisionBeforeTurn, HashSet<string> userIdsBeforeTurn)
    {
        if (session.Revision == revisionBeforeTurn)
            return false;

        return session.GetMessagesSnapshot()
            .Any(m => m.Role == ChatMessageRole.User && !userIdsBeforeTurn.Contains(m.Id));
    }
}
