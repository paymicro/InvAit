namespace UIBlazor.Services.AgentFramework;

/// <summary>
/// Sub-agents run as parallel branches (Task.WhenAll fan-out).
/// One delegate_task call carries a list of tasks; each task becomes a branch that runs the
/// SAME turn loop as the main agent (one LLM call per turn through
/// <see cref="IChatService.GetTurnCompletionsAsync"/>, tools executed between the turns), all
/// branches run concurrently and the call returns only after every branch has finished. Nested delegation (recursion)
/// works the same way: a branch's toolset includes delegate_task when depth &lt; MaxSubAgentDepth,
/// and the nested call builds its own fan-out inside the branch's tool execution.
/// Streaming/approvals per branch are routed into its own <see cref="SubAgentMessage"/>
/// and isolated <see cref="IToolCallHandler"/>, so the UI flow (SubAgentView, approval
/// toolbar, PendingToolCallId notifications) stays identical to the legacy executor.
/// </summary>
public sealed class AfSubAgentOrchestrator(
    IProfileManager profileManager,
    ISystemPromptBuilder systemPromptBuilder,
    IToolManager toolManager,
    IChatService chatService,
    ICommonSettingsProvider commonSettingsProvider,
    IRetryHandler retryHandler,
    ILogger<AfSubAgentOrchestrator> logger) : ISubAgentExecutor
{
    private const string EmptyResponse = "(Sub-agent returned an empty response.)";
    private const string MissingTasksError =
        "delegate_task requires a non-empty 'tasks' array (each item: task, systemPrompt, allowedTools).";

    /// <summary>
    /// How many times a branch is reminded that its answer is too short before the run is allowed to
    /// end on it. A cap is needed because <c>MaxIterationsPerSubAgent = 0</c> means UNLIMITED: without
    /// it a model that keeps answering "OK" would be reminded forever.
    /// </summary>
    private const int MaxStallNudges = 2;

    /// <summary>Only mode switching may never be delegated to sub-agents; delegate_task itself
    /// is excluded from GetEnabledTools output and replaced by the depth-aware tool below.</summary>
    private static readonly HashSet<ToolCategory> ExcludedCategories = [ToolCategory.ModeSwitch];

    /// <summary>
    /// Trailing-throttle window for per-token sub-agent UI events (~10/sec). Matches the
    /// SubAgentView render interval: throttling the source below the subscriber's window
    /// keeps the render pump idle between trailing fires.
    /// </summary>
    private const int SubAgentUiIntervalMs = 100;

    public event Action<SubAgentMessage>? SubAgentStateChanged;

    public Task<VsToolResult> ExecuteAsync(string argsJson, ToolCall toolCall, CancellationToken cancellationToken)
        => RunBatchAsync(argsJson, toolCall, depth: 0, ownerSubAgent: null, cancellationToken);

    /// <summary>
    /// Runs a delegation batch at the given nesting depth (0 = called by the main agent).
    /// Branches are executed concurrently and the call returns only after all complete.
    /// </summary>
    private async Task<VsToolResult> RunBatchAsync(
        string argsJson, ToolCall toolCall, int depth, SubAgentMessage? ownerSubAgent, CancellationToken cancellationToken)
    {
        var tasks = ParseTasks(argsJson);
        if (tasks.Count == 0)
            return VsToolResult.Failed(BuiltInToolEnum.DelegateTask, MissingTasksError);

        // Build the UI state first: SubAgentView appears as soon as the call is executing.
        var tickets = CreateTickets(tasks, toolCall, depth, ownerSubAgent);

        try
        {
            // RunBranchAsync reports every in-branch failure itself (as failure text or a
            // graceful timeout message) and rethrows only on chat-level cancellation. Anything
            // else escaping Task.WhenAll comes from the batch plumbing - the two catches below
            // tell the two apart.
            await Task.WhenAll(tickets.Select(t => RunBranchAsync(t, cancellationToken))).ConfigureAwait(false);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation("Delegation batch cancelled.");
            foreach (var ticket in tickets)
                if (!ticket.SubAgent.IsFinished)
                    Finish(ticket.SubAgent, SubAgentStatus.Cancelled, "Cancelled by user.", ticket.OwnerSubAgent);

            // A stopped batch still hands over what exists: the text produced before the stop is the
            // only work that survives the run, and the parent used to receive
            // "Operation was cancelled." and nothing else.
            var answered = tickets.Where(t => !string.IsNullOrWhiteSpace(t.ResultText)).ToArray();
            if (answered.Length == 0)
                return VsToolResult.Cancelled(BuiltInToolEnum.DelegateTask);

            return new VsToolResult
            {
                Name = BuiltInToolEnum.DelegateTask,
                Success = false,
                Result = ComposeAnsweredBlocks(answered, tickets.Length),
                ErrorMessage = "Operation was cancelled."
            };
        }
        catch (OperationCanceledException)
        {
            // Cancellation is never translated into a tool result (see the two run loops): an OCE
            // that is not the root token is a plumbing bug, and the caller must see it.
            throw;
        }
        catch (Exception ex)
        {
            // Every BRANCH reports its own failure (RunBranchAsync catches, and rethrows only root
            // cancellation), so landing here means the batch PLUMBING broke - typically a UI
            // subscriber throwing inside Finish. The branches that did finish still hold the only
            // work the parent can use, so the report is composed; a branch that never reached its
            // own catch is marked failed here, otherwise it would end up a green, empty block.
            logger.LogError(ex, "Delegation batch failed outside its branches; reporting what finished.");
            FinalizeUnfinished(tickets, ex);
        }
        finally
        {
            foreach (var ticket in tickets)
            {
                ticket.Handler.CancelPendingApprovals();
                ticket.SubAgent.ReleaseMemory(); // also disposes the branch CTS
            }
        }

        return ComposeResult(tickets);
    }

    /// <summary>
    /// Aggregates the finished batch: finalizes every branch state and composes the unified
    /// text for the model. A single task returns its answer verbatim; several tasks get a
    /// light per-task header so the model can map each answer to its task.
    /// <para>
    /// A batch is a PARTIAL success: some branches may fail while the others produce real work.
    /// <see cref="VsToolResult.Success"/> never crosses the wire (<c>BuildWire</c> sends the
    /// content only), so whatever the parent must know has to be in the text - including WHICH
    /// branches failed. The report used to be one sentence in <c>ErrorMessage</c>, and
    /// <c>ToolResult.Convert</c> preferred that sentence on failure, so a partly failed batch
    /// reached the parent as "One or more delegated task(s) failed." and every successful
    /// branch's answer died with it.
    /// </para>
    /// </summary>
    private VsToolResult ComposeResult(SubAgentTicket[] tickets)
    {
        var sb = new System.Text.StringBuilder();
        var success = true;
        List<int> failedTasks = [];

        foreach (var ticket in tickets)
        {
            // The branch already finalized its own status in RunBranchAsync's finally
            // (immediate UI feedback for early finishers); only fill in the rest.
            if (!ticket.SubAgent.IsFinished)
            {
                var status = ticket.Failed ? SubAgentStatus.Failed : SubAgentStatus.Completed;
                Finish(ticket.SubAgent, status, ticket.ErrorMessage, ticket.OwnerSubAgent);
            }
            success &= !ticket.Failed;
            if (ticket.Failed)
                failedTasks.Add(ticket.Index + 1);

            logger.LogInformation("Sub-agent branch {Index}/{Total} completed. Tokens: {Tokens}",
                ticket.Index + 1, tickets.Length, ticket.SubAgent.TotalTokens);

            if (tickets.Length == 1)
            {
                sb.Append(ticket.ResultText ?? string.Empty);
            }
            else
            {
                sb.AppendLine($"### Task {ticket.Index + 1}: {ticket.ShortTask}")
                  .AppendLine(ticket.ResultText ?? string.Empty)
                  .AppendLine();
            }
        }

        var resultText = sb.ToString();

        // The summary goes LAST on purpose: ToolResult.TruncateContent keeps the TAIL of an oversized
        // result and drops the beginning, so a head line is the first thing a big batch loses -
        // together with the early tasks' blocks. Each block already names its own failure, so the
        // summary is a convenience, and it is one that survives the cut.
        if (failedTasks.Count > 0 && tickets.Length > 1)
            resultText += Environment.NewLine + FailedTasksSummary(failedTasks, tickets.Length);

        return new VsToolResult
        {
            Name = BuiltInToolEnum.DelegateTask,
            Success = success,
            Result = resultText.Length > 0 ? resultText : EmptyResponse,
            ErrorMessage = success ? string.Empty : FailedTasksSummary(failedTasks, tickets.Length)
        };
    }

    /// <summary>
    /// Names the failed branches in the order they were requested. The reasons live in each task's
    /// own block, so this line only answers "which ones".
    /// </summary>
    private static string FailedTasksSummary(List<int> taskNumbers, int total)
        => $"{taskNumbers.Count} of {total} delegated task(s) failed (Task {string.Join(", ", taskNumbers)}).";

    /// <summary>
    /// Marks every branch that never reached its own catch as failed, so a plumbing exception cannot
    /// leave a COMPLETED branch with an empty block and a green batch.
    /// </summary>
    private void FinalizeUnfinished(SubAgentTicket[] tickets, Exception ex)
    {
        foreach (var ticket in tickets.Where(t => !t.SubAgent.IsFinished))
        {
            ticket.ErrorMessage ??= ex.Message;
            try
            {
                Finish(ticket.SubAgent, SubAgentStatus.Failed, ticket.ErrorMessage, ticket.OwnerSubAgent);
            }
            catch (Exception finalizeError)
            {
                // The subscriber that broke the batch may throw again here; the report still wins.
                logger.LogWarning(finalizeError, "Failed to finalize branch {Index} after a batch failure.",
                    ticket.Index);
            }
        }
    }

    /// <summary>
    /// Text of a batch that was stopped early: one block per branch that got as far as producing
    /// text, then the notice that the batch was cut short. A branch that produced nothing
    /// contributes nothing - the report is about the work that exists.
    /// </summary>
    private static string ComposeAnsweredBlocks(SubAgentTicket[] answered, int total)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var ticket in answered)
        {
            if (total == 1)
            {
                sb.AppendLine(ticket.ResultText);
            }
            else
            {
                sb.AppendLine($"### Task {ticket.Index + 1}: {ticket.ShortTask}")
                  .AppendLine(ticket.ResultText)
                  .AppendLine();
            }
        }

        return sb.Append("(Cancelled: the remaining branches did not finish.)").ToString();
    }

    private SubAgentTicket[] CreateTickets(
        List<SubAgentTaskDefinition> tasks, ToolCall toolCall, int depth, SubAgentMessage? ownerSubAgent)
    {
        var tickets = new SubAgentTicket[tasks.Count];

        for (var i = 0; i < tasks.Count; i++)
        {
            var task = tasks[i];
            logger.LogInformation("Sub-agent branch started (depth {Depth}, branch {Index}/{Total}). Task: {Task}",
                depth, i + 1, tasks.Count, task.Task);

            var handler = new ToolCallHandler(toolManager);
            var limits = profileManager.ActiveProfile;
            var subAgent = new SubAgentMessage
            {
                Task = task.Task,
                SystemPrompt = task.SystemPrompt,
                AllowedTools = task.AllowedTools,
                Status = SubAgentStatus.Running,
                IsExpanded = false, // TODO хорошо бы добавить в настройки - открывать ли сабагентов при запуске
                ToolCallHandler = handler,

                // The limits of THIS run, read once. A badge rendered from the live profile would
                // describe the current SETTING: editing it mid-flight (or afterwards) rewrote the
                // history of a run that never obeyed the new number.
                IterationLimit = limits.MaxIterationsPerSubAgent,
                TokenBudget = limits.MaxTokensPerSubAgent,
                TimeLimitSeconds = limits.MaxExecutionTimePerSubAgent,
                MinAnswerChars = limits.MinAnswerChars
            };

            toolCall.SubAgents ??= [];
            toolCall.SubAgents.Add(subAgent);

            tickets[i] = new SubAgentTicket(i, depth, task, subAgent, handler, ownerSubAgent);

            // Direct re-render request for the ToolCallBlock that OWNS this tool call. Parent
            // re-render cascades cannot be relied upon: the Blazor renderer skips unchanged-
            // parameter components, so an owner bump alone may never reach nested blocks.
            toolCall.NotifySubAgentsChanged();

            // For depth 0: AiChat re-renders, the top-level ToolCallBlock subscribes to
            // StateChanged and SubAgentView starts rendering the branches.
            // For nested batches: nobody listens to the orchestrator-level event, so bump the
            // OWNER sub-agent instead - its SubAgentView re-renders the branch history, which
            // (re)creates the nested ToolCallBlocks with live event subscriptions.
            NotifyStructuralChange(subAgent);
            ownerSubAgent?.NotifyStateChanged();
        }

        return tickets;
    }

    /// <summary>
    /// Result content of a tool call that never produced one (batch interrupted by
    /// cancellation, an exception or an unresolved approval).
    /// </summary>
    private const string InterruptedToolResultContent =
        "The tool call was not executed (run interrupted before the result was produced).";

    /// <summary>
    /// One branch run: the SAME turn protocol as the main agent (<c>AiChat.RunTurnsAsync</c>)
    /// with an isolated handler/session.
    /// <para>
    /// Each iteration performs exactly ONE LLM call through
    /// <see cref="IChatService.GetTurnCompletionsAsync"/> (no hidden tool loop behind it) and
    /// executes the tool calls of that turn in between. The request history is rebuilt from the
    /// branch session at the start of EVERY turn, so compression, edits, deletions, interjects
    /// and mode-dependent tool sets applied between turns reach the branch model without any
    /// extra sync plumbing.
    /// </para>
    /// <para>
    /// Deltas stream into the branch's <see cref="SubAgentMessage"/> (one VisualChatMessage per
    /// assistant turn, added eagerly before the first token). The resulting text lands on the
    /// ticket for <see cref="ComposeResult"/>.
    /// </para>
    /// </summary>
    private async Task RunBranchAsync(SubAgentTicket ticket, CancellationToken cancellationToken)
    {
        var subAgent = ticket.SubAgent;
        var handler = ticket.Handler;
        handler.ApprovalRequired += id => OnApprovalRequired(subAgent, id);
        handler.ApprovalResolved += id => OnApprovalResolved(subAgent, id);

        // Hard cap on total execution time per branch (legacy parity). Distinguished from
        // user cancellation: the root token fires only on real chat-level cancellation.
        // The RUN uses timeoutCts.Token: it fires both on the per-branch time limit and on
        // cancellation propagating down from the root.
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var timeLimitSeconds = subAgent.TimeLimitSeconds;
        if (timeLimitSeconds > 0)
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeLimitSeconds));
        subAgent.SetCancellationTokenSource(timeoutCts);

        var runToken = timeoutCts.Token;

        // ONE trailing throttle per RUN (not per turn): every delta of every turn raises
        // NotifyStateChanged, and each raise re-renders EVERY subscriber (SubAgentView + the
        // owning ToolCallBlock). At token rate that floods the WASM sync queue and freezes
        // clicks, so the SOURCE is coalesced into ~10 events/sec for all subscribers at once.
        // Structural changes (attach, finish, approval, retry) fire directly.
        using var uiThrottle = new Throttle(subAgent.NotifyStateChanged, SubAgentUiIntervalMs);

        // Hoisted so the CATCH blocks can report the run's own notes: a note is a diagnostic about
        // what went wrong ("Tool batch failed: ...", "No output after N attempt(s)."), and it was
        // silently dropped exactly on the two paths that end early.
        BranchRun? run = null;

        try
        {
            var session = new ConversationSession
            {
                Id = $"subagent_{DateTime.Now:s}_{Guid.NewGuid():N}",
                Mode = AppMode.Agent
            };
            subAgent.AttachSession(session); // message mutations propagate to the session

            // Branch instructions. The per-turn seam builds the wire from the SESSION only, so
            // the sub-agent prompt (the LLM-provided custom prompt + rules/skills/solution
            // context) travels as the leading System message of the branch history; it is not
            // rendered by SubAgentView (only user interjects and assistant turns are).
            var systemPrompt = await systemPromptBuilder
                .PrepareSubAgentSystemPromptAsync(ticket.Task.SystemPrompt, runToken)
                .ConfigureAwait(false);
            subAgent.AddMessage(new VisualChatMessage
            {
                Role = ChatMessageRole.System,
                Content = systemPrompt,
                IsExpanded = false
            });

            AddUserMessage(subAgent, ticket.Task.Task);

            // The branch's OWN tool list, passed EXPLICITLY to the seam: null would make it
            // resolve the enabled tools of the current MAIN mode.
            var allowedTools = BuildSubAgentTools(ticket.Task.AllowedTools, ticket.Depth, subAgent).ToList();

            NotifyStructuralChange(subAgent);

            // Iteration cap: 0 = unlimited (the 40-turn default of the retired AfAgentLoop is
            // NOT inherited — MaxIterationsPerSubAgent is authoritative for branches). Read from
            // the SNAPSHOT, never from the live profile: the badge and the enforcement must not
            // be able to disagree about which limit this run obeys.
            var branch = new BranchRun(
                ticket,
                session,
                allowedTools,
                uiThrottle,
                runToken,
                commonSettingsProvider.Current.MaxRetries,
                subAgent.IterationLimit > 0 ? subAgent.IterationLimit : int.MaxValue,
                subAgent.MinAnswerChars);

            run = branch; // published for the catch blocks: they report the notes of this run

            for (var iteration = 0; ; iteration++)
            {
                // Pause/cancel gate #1: BEFORE the LLM call. A user-paused branch stops making
                // progress immediately; cancellation (user / time limit) unwinds here too.
                await subAgent.WaitIfPausedAsync(runToken).ConfigureAwait(false);

                // Iteration cap and token budget are the two limits that can PREVENT work, so both
                // are checked at the loop head - the one place every path returns to, including the
                // interject `continue` that never sees a tool batch. The cap turn's calls were
                // already EXECUTED (their results belong in the history) before the loop came back
                // here, so nothing is dropped. iteration is 0-based and IterationsUsed is bumped
                // after a turn, so a stopped run never reports more turns than the limit allows.
                //
                // The cap is checked BEFORE the compression gate on purpose: a run that is about to
                // stop must not pay for a summarization call no turn will use, nor rewrite the
                // history of a branch the user is about to read as "stopped".
                if (iteration >= branch.IterationLimit)
                {
                    subAgent.StopReason = SubAgentStopReason.IterationLimit;
                    subAgent.TotalTokens = session.TotalTokens;
                    logger.LogWarning("Sub-agent branch {Index} stopped at the iteration limit ({Limit} turns).",
                        ticket.Index, branch.IterationLimit);
                    break;
                }

                // Compression gate: checked before EVERY turn, so a long tool-heavy branch
                // compacts its own session instead of growing until the provider rejects it.
                await CompressBranchIfNeededAsync(branch).ConfigureAwait(false);

                // Token budget (MaxTokensPerSubAgent) is a REAL stop condition, checked at the one
                // place where it can prevent work: the turn boundary. AFTER compression on
                // purpose - a branch that has just compacted its history is back under the budget
                // and must keep going, while checking before it would kill the runs that fix
                // themselves. A branch that crosses the budget on its LAST turn is not relabelled:
                // the budget did not stop it, and "stopped at" would be a lie.
                if (subAgent.TokenBudget > 0 && session.TotalTokens > subAgent.TokenBudget)
                {
                    subAgent.StopReason = SubAgentStopReason.TokenBudget;
                    // The sentence and the badge read the model, which is otherwise synced only at
                    // the END of a turn: a run stopped right after compression would report the
                    // pre-compression figure for a session that has already shrunk.
                    subAgent.TotalTokens = session.TotalTokens;
                    logger.LogWarning("Sub-agent branch {Index} stopped at its token budget ({Used} / {Budget}).",
                        ticket.Index, session.TotalTokens, subAgent.TokenBudget);
                    break;
                }

                // Interject baseline for THIS turn: message identity (Revision as a cheap
                // gate), never a numeric index - compression rewrites the history and shifts
                // every position, an index would re-read old turns or miss the new one.
                var revisionBeforeTurn = session.Revision;
                var userIdsBeforeTurn = UserMessageIds(session);

                // Per-turn state: a FRESH capture and FRESH callbacks per turn (a stale closure
                // would keep writing the previous turn's capture - message.Model got lost).
                var capture = new CompletionsResult();
                var turn = await RunBranchTurnAsync(branch, capture).ConfigureAwait(false);

                subAgent.TotalTokens = session.TotalTokens;
                // The counter moves with the work, not with the stop: a cap-stopped branch must
                // show the turn that hit the cap.
                subAgent.IterationsUsed = iteration + 1;
                subAgent.NotifyStateChanged();

                var calls = capture.AccumulatedToolCalls;
                if (calls is not { Count: > 0 })
                {
                    // A plain text turn ends the run - unless the user wrote into the branch
                    // while it streamed: that message must be answered by another turn.
                    if (!HasNewUserMessage(session, revisionBeforeTurn, userIdsBeforeTurn))
                    {
                        // ...or the answer is too short to be the deliverable the parent delegated
                        // for: a model that looped inside its reasoning ends on a turn with no text
                        // at all, and the parent used to receive "returned an empty response" for a
                        // run that had spent its whole budget thinking. The reminder is a hidden user
                        // message, so the next turn is an ordinary turn of the same loop - the
                        // iteration cap, the token budget, the pause gate and the compression gate
                        // all apply to it, and no retry budget is spent (a stall is not a failure).
                        if (TryNudgeStalledAnswer(branch, turn))
                            continue;

                        break;
                    }

                    continue;
                }

                if (!await ExecuteBranchToolBatchAsync(branch, turn, calls).ConfigureAwait(false))
                {
                    // No further LLM call either way. ROOT cancellation must unwind the whole
                    // batch, so the delegate_task result reports Cancelled (the branch finally
                    // would otherwise leave a "completed" ticket next to a cancelled status);
                    // a per-branch TIME LIMIT finishes gracefully with its own report.
                    cancellationToken.ThrowIfCancellationRequested();

                    // The batch swallows the OCE of the run token (it has to - the calls still need
                    // their results), so a time limit that fires HERE never reaches the outer catch
                    // below. Without this line the branch reported a plain completion and the whole
                    // cut-short run was invisible: no stop reason, no sentence for the parent, no
                    // stop block in the UI.
                    //
                    // Root cancellation is already gone (the rethrow above), and a per-branch Cancel
                    // from the UI is a CANCELLATION, not a limit - its own flag tells them apart, so
                    // the parent is never told "stopped at its time limit" for a button it pressed.
                    if (!subAgent.IsCancelledByUser && branch.Token.IsCancellationRequested)
                    {
                        subAgent.StopReason = SubAgentStopReason.TimeLimit;
                        subAgent.CompletedAt ??= DateTime.Now;
                    }

                    break;
                }
            }

            ticket.ResultText = LastAssistantContent(subAgent) + branch.NoteText + StopSuffix(subAgent);

            logger.LogInformation("Sub-agent branch {Index} finished. Tokens: {Tokens}",
                ticket.Index, session.TotalTokens);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Real chat-level/user-level cancellation: rethrow so the whole run unwinds.
            throw;
        }
        catch (OperationCanceledException)
        {
            // Per-branch time limit fired mid-run: a graceful completion with a report for the
            // parent agent (legacy parity). The reason is a StopReason, not a note glued in front
            // of the answer: whatever the branch answered comes FIRST, the sentence that explains
            // the cut is the trailer every limit shares (SubAgentStopReport).
            //
            // The stop is stamped BEFORE the sentence is composed, because the sentence reports
            // MEASURED seconds: it must sample the same clock the UI reads afterwards, otherwise a
            // second can pass between the two and the parent and the user disagree by one.
            if (!subAgent.IsCancelledByUser)
                subAgent.StopReason = SubAgentStopReason.TimeLimit;
            subAgent.CompletedAt ??= DateTime.Now;
            ticket.ResultText = (LastResponseSuffix(subAgent) + run?.NoteText + StopSuffix(subAgent)).Trim();
            logger.LogInformation("Sub-agent branch {Index} exceeded execution time limit mid-run.", ticket.Index);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Sub-agent branch {Index} failed.", ticket.Index);
            ticket.ErrorMessage = ex.Message;
            // Whatever the branch produced before it died is the ONLY thing the parent can still
            // use, so it travels with the reason (the time-limit path reports it the same way):
            // a branch that worked for twenty turns and then hit a 404 used to lose all of it.
            ticket.ResultText = $"(Sub-agent branch failed: {ex.Message})" +
                                 LastResponseSuffix(subAgent) + run?.NoteText;
        }
        finally
        {
            handler.CancelPendingApprovals();

            // A turn may be abandoned mid-stream (cancellation, exhausted retries): close it,
            // otherwise it stays a frozen bubble in SubAgentView forever. A turn abandoned before
            // its first payload is already gone - RunBranchTurnAsync removes it, because
            // ProcessStreamAsync closes the message in its own finally and this loop could no
            // longer tell an abandoned empty bubble from a finished one.
            foreach (var message in subAgent.GetMessages())
            {
                if (!message.IsStreaming)
                    continue;
                message.IsStreaming = false;
                message.IsShouldRender = true;
            }

            // Per-branch finalize: a branch that finishes early must switch to its terminal
            // status immediately, not stay "Running" until the whole batch completes.
            // ComposeResult only fills in what is still missing (e.g. a branch that never
            // entered this method). Root cancellation is a CANCELLED branch, not a completed
            // one - the branch's own finally runs before RunBatchAsync can classify it.
            if (!subAgent.IsFinished)
            {
                var status = cancellationToken.IsCancellationRequested || subAgent.IsCancelledByUser
                    ? SubAgentStatus.Cancelled
                    : ticket.Failed ? SubAgentStatus.Failed : SubAgentStatus.Completed;
                Finish(subAgent, status, ticket.ErrorMessage, ticket.OwnerSubAgent);
            }
        }
    }

    /// <summary>
    /// Streams exactly ONE branch turn into its own message and returns that message.
    /// <para>
    /// The turn message is added EAGERLY, like the main agent's bubble: it is the only feedback
    /// that the branch is working, and it hosts the wait-for-first-token badge. A provider can take
    /// twenty seconds before its first byte, and until then a lazily added bubble left the branch
    /// looking hung. The empty turn is still impossible to persist: a turn that ends without
    /// payload is REMOVED again (see <c>Discard</c>), so neither the wire nor the screen keeps it.
    /// </para>
    /// <para>
    /// Retries happen HERE, around one turn, and share the RUN-level counter: a branch may
    /// burn its whole retry budget across turns, but never N retries per turn. Before a retry
    /// the failed turn is dropped from the history BY ID, otherwise the partially streamed
    /// answer would ride into the next request. A turn that arrives EMPTY (no text, no
    /// reasoning, no tool calls) is a failed turn for the same purpose: it spends the same
    /// budget, because a silent model is not the answer the parent delegated for.
    /// </para>
    /// </summary>
    private async Task<VisualChatMessage> RunBranchTurnAsync(BranchRun run, CompletionsResult capture)
    {
        while (true)
        {
            var turn = VisualChatMessage.CreateStreaming();

            // Eager, not on-first-token: the bubble carries the wait badge, and a branch that shows
            // nothing until the provider's first byte looks hung for however long that takes.
            run.SubAgent.AddMessage(turn);
            run.SubAgent.NotifyStateChanged();

            // Drops the turn from the history: the session BY ID first (the mirror removal below
            // then becomes a no-op for the session), then the UI copy. Reusing the object would
            // duplicate its content; keeping it would poison the next request.
            void Discard() => DiscardTurn(run, turn);

            try
            {
                await chatService.ProcessStreamAsync(
                    turn,
                    chatService.GetTurnCompletionsAsync(run.Session, turn, run.Tools, capture, run.Token),
                    onToolCallsUpdate: toolCalls =>
                    {
                        // Same objects: the results render live on this turn message.
                        turn.ToolCalls = toolCalls;
                        run.Touch(turn);
                    },
                    onStateChange: () =>
                    {
                        turn.Model ??= capture.Model;
                        // Reasoning-only deltas arrive ONLY here: without Touch the branch
                        // Revision does not grow and SubAgentView skips the render, leaving the
                        // thinking block frozen while it streams.
                        run.Touch(turn);
                    },
                    capture,
                    run.Token).ConfigureAwait(false);

                // ProcessStreamAsync closes the message and stamps the per-turn timings.
                turn.Model ??= capture.Model;

                if (!HasPayload(turn))
                {
                    // Silent model: an ATTEMPT, not an answer. The turn leaves no trace in the
                    // history - only budget is spent.
                    Discard();

                    if (await TrySpendRetryAttemptAsync(run, failure: null).ConfigureAwait(false))
                        continue;

                    // The empty marker alone cannot say whether the model was silent once or ten
                    // times, so the attempt count goes to the parent as a note.
                    run.AddNote($"(No output after {run.RetriesUsed} attempt(s).)");
                    logger.LogWarning(
                        "Sub-agent branch {Index} returned an empty response and the retry budget is spent.",
                        run.Index);
                    return turn;
                }

                turn.IsShouldRender = true;
                run.SubAgent.NotifyStateChanged();
                return turn;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The failure must be visible: the bubble that carries it is already in the history.

                // Only a failure that can succeed on a repeat may spend the budget: a wrong API
                // key or a rejected request answers identically ten times, and a non-LlmApiException
                // is our own bug. Failing at once keeps the branch's tokens and time for the
                // parent agent's fallback instead of burning them on a certain failure.
                var retryable = ex is LlmApiException { IsRetryable: true };

                var retry = false;
                if (retryable)
                {
                    try
                    {
                        retry = await TrySpendRetryAttemptAsync(run, ex).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        // Cancelled while waiting out the backoff (the pause gate or the countdown):
                        // this catch block is OUTSIDE the OCE handler below, so the empty bubble has
                        // to be taken back here.
                        if (!HasPayload(turn))
                            Discard();
                        throw;
                    }
                }

                if (!retry)
                {
                    // Terminal: a failure that cannot succeed on a repeat (a wrong API key, a
                    // rejected request, a bug of ours) or the retry budget of the WHOLE run spent.
                    // The outer catch records the branch failure. The bubble was added eagerly, so
                    // an attempt that produced no payload has to be taken back - an empty assistant
                    // turn is unusable context and a frozen bubble on screen. Tool calls of the
                    // abandoned turn still need an answer, otherwise the wire history has
                    // assistant(tool_calls) without results.
                    if (!HasPayload(turn))
                        Discard();
                    EnsureToolResults(turn.ToolCalls);
                    throw;
                }

                Discard();
            }
            catch (OperationCanceledException)
            {
                // Cancelled before the first payload (the user's Cancel, the time limit, a root
                // cancel): the bubble was added eagerly, so it has to be taken back explicitly.
                // ProcessStreamAsync has already closed it in its own finally, which is why the
                // run-level cleanup cannot recognise it any more - and an empty assistant turn is
                // unusable context and a frozen bubble on screen. A turn that DID produce something
                // stays: the partial answer is worth keeping, and the cleanup closes it.
                if (!HasPayload(turn))
                    Discard();

                throw;
            }
        }
    }

    /// <summary>
    /// Drops a turn from the branch history: the session BY ID first (the mirror removal then
    /// becomes a no-op for the session), then the UI copy. Reusing the object would duplicate its
    /// content; keeping it would poison the next request.
    /// </summary>
    /// <param name="notify">
    /// False when the caller immediately adds a message of its own: two structural notifications on
    /// one step would make <c>SubAgentView</c> render twice for a single change.
    /// </param>
    private static void DiscardTurn(BranchRun run, VisualChatMessage turn, bool notify = true)
    {
        run.Session.RemoveMessage(turn.Id);
        run.SubAgent.RemoveMessage(turn);
        if (notify)
            run.SubAgent.NotifyStateChanged();
    }

    /// <summary>
    /// Handles a branch turn that ended the run with an answer too short to be a deliverable.
    /// <returns>True when the loop must run another turn; false when the branch ends here.</returns>
    private bool TryNudgeStalledAnswer(BranchRun run, VisualChatMessage turn)
    {
        var minChars = run.MinAnswerChars;
        if (minChars <= 0)
            return false;

        // Nothing at all: the empty-turn path already spent the retry budget and reported it.
        if (!HasPayload(turn))
            return false;

        var answer = turn.Content?.Trim() ?? string.Empty;
        if (answer.Length >= minChars)
            return false;

        if (run.StallNudgesUsed >= MaxStallNudges)
        {
            // The parent has to know the answer it is about to read is not the deliverable: the
            // reminder count alone cannot say whether the model stalled once or every time.
            run.AddNote($"(Answer stayed under {minChars} characters after {run.StallNudgesUsed} reminder(s).)");
            logger.LogWarning(
                "Sub-agent branch {Index} kept answering under {MinChars} characters; giving up after {Nudges} reminder(s).",
                run.Index, minChars, run.StallNudgesUsed);
            return false;
        }

        // A branch the user cancelled (or whose time limit fired) between the turn and this point
        // must not receive a reminder: the loop head would unwind on the token anyway, and the
        // message would stay in a branch that is already over.
        if (run.Token.IsCancellationRequested)
            return false;

        if (answer.Length == 0)
            DiscardTurn(run, turn, notify: false);

        run.StallNudgesUsed++;

        // The wording asks for the RESULT, not for padding: a bare "at least N characters" invites the model to fill the
        // quota with words instead of answering.
        var message = AddUserMessage(run.SubAgent,
            $"<sysem>You may be stuck in a loop of thought. Stop reasoning and give the final result of the task - at least {minChars} chars of concrete answer.</sysem>");
        message.IsInterject = false; // для UI невидимое сообщение

        logger.LogWarning(
            "Sub-agent branch {Index} answered {Chars} character(s) (minimum {MinChars}); reminder {Nudge}/{Max}.",
            run.Index, answer.Length, minChars, run.StallNudgesUsed, MaxStallNudges);
        return true;
    }

    /// <summary>
    /// Spends ONE attempt of the RUN-level budget and waits out the backoff with the badge armed.
    /// <para>
    /// A thrown failure and an empty answer draw from the SAME counter on purpose: the budget belongs
    /// to the run, so a branch can never get N retries per turn.
    /// </para>
    /// </summary>
    /// <param name="failure">The exception that ended the attempt, or null for an empty answer.</param>
    /// <returns>True to retry; false when the budget is gone (the caller decides how the branch ends).</returns>
    private async Task<bool> TrySpendRetryAttemptAsync(BranchRun run, Exception? failure)
    {
        // Pause gate #3: BEFORE the attempt is spent. The turn loop's own gate sits at the loop
        // head, which a RETRY never reaches - the retry re-enters the turn inside
        // RunBranchTurnAsync - so a branch the user paused while its turn streamed went on to
        // retry anyway: badge armed, backoff waited, next LLM call issued. "Pause" means "no
        // further LLM call until resumed", and that has to hold on the retry path too.
        await run.SubAgent.WaitIfPausedAsync(run.Token).ConfigureAwait(false);

        var attempt = ++run.RetriesUsed;

        // The last allowed attempt reports the outcome; retrying past it would exceed the budget by
        // one call.
        if (attempt >= run.MaxRetries)
            return false;

        if (failure is null)
            logger.LogWarning(
                "Sub-agent branch {Index} attempt {Attempt}/{MaxAttempts} produced no output, retrying.",
                run.Index, attempt, run.MaxRetries);
        else
            logger.LogWarning(failure,
                "Sub-agent branch {Index} attempt {Attempt}/{MaxAttempts} failed, retrying.",
                run.Index, attempt, run.MaxRetries);

        run.SubAgent.IsRetrying = true;
        run.SubAgent.RetryAttempt = attempt;
        run.SubAgent.MaxRetryAttempts = run.MaxRetries;
        run.SubAgent.NotifyStateChanged();

        try
        {
            // The status decides the schedule: a 429 waits minutes (RetryHandler), every other
            // failure keeps the short table. An empty answer has no status at all.
            var delay = retryHandler.GetRetryDelay(attempt, (failure as LlmApiException)?.StatusCode);
            await retryHandler.WaitForRetryAsync(delay, i =>
            {
                run.SubAgent.RetryCountdown = i;
                run.SubAgent.NotifyStateChanged();
            }, run.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw; // cancellation while waiting is NOT retried
        }
        finally
        {
            run.SubAgent.IsRetrying = false;
            run.SubAgent.RetryCountdown = 0;
            run.SubAgent.NotifyStateChanged();
        }

        // Pause gate #4: AFTER the backoff, BEFORE the next LLM call. A pause that arrives while
        // the branch waits out its backoff (a 429 window is minutes long) must hold the retry
        // back as well. The badge is already disarmed above, so a paused branch shows only
        // Paused instead of a countdown that has nothing left to count.
        await run.SubAgent.WaitIfPausedAsync(run.Token).ConfigureAwait(false);

        return true;
    }

    /// <summary>
    /// Compresses the branch session when it crossed <c>TokensToCompress</c>. The summary stream
    /// is swallowed here (only the badge is visible); <see cref="SubAgentMessage.IsCompressing"/>
    /// drives that badge. Interjects are NOT refused while it runs: the in-place collapse
    /// removes only the planned slice by reference, so a message appended after the snapshot
    /// survives and the next turn's rebuilt wire carries it.
    /// </summary>
    private async Task CompressBranchIfNeededAsync(BranchRun run)
    {
        var tokensToCompress = profileManager.ActiveProfile.TokensToCompress;
        if (tokensToCompress <= 0 || run.Session.TotalTokens <= tokensToCompress)
            return;

        var subAgent = run.SubAgent;
        subAgent.IsCompressing = true;
        subAgent.NotifyStateChanged();
        try
        {
            await foreach (var _ in chatService
                .CompressSessionAsync(run.Session, new CompletionsResult(), run.Token)
                .ConfigureAwait(false))
            {
            }
        }
        finally
        {
            subAgent.IsCompressing = false;
            subAgent.NotifyStateChanged();
        }
    }

    /// <summary>
    /// Executes the tool calls of ONE branch turn through the existing approval/execution path.
    /// <para>
    /// Approvals are prepared EXACTLY ONCE for the whole batch: the method cancels every pending
    /// gate and re-registers the ask_user waiters first, so a second call would drop decisions
    /// the user already made.
    /// </para>
    /// <para>
    /// A <c>switch_mode</c> call inside the batch changes the mode for the REST of the batch
    /// (the handler receives ONE mode per call), so the batch is split at the switch and the
    /// remainder runs under the NEW mode.
    /// </para>
    /// </summary>
    /// <returns>
    /// True when the batch completed; false when it was cancelled or interrupted (the caller
    /// must not start another LLM turn then).
    /// </returns>
    private async Task<bool> ExecuteBranchToolBatchAsync(BranchRun run, VisualChatMessage turn, List<ToolCall> calls)
    {
        var subAgent = run.SubAgent;

        // Same objects: the results render live on this turn message.
        turn.ToolCalls = calls;
        turn.IsShouldRender = true;

        run.Handler.PrepareToolsForApprovals(calls);
        subAgent.NotifyStateChanged();

        var completed = true;
        try
        {
            var start = 0;
            while (start < calls.Count)
            {
                run.Token.ThrowIfCancellationRequested();

                // Up to and INCLUDING the next switch_mode call (or the whole remainder).
                var switchIndex = calls.FindIndex(start, call => call.Function.Name == BasicEnum.SwitchMode);
                var end = switchIndex < 0 ? calls.Count : switchIndex + 1;

                // Pause/cancel gate #2: BEFORE the tool execution. A paused branch does not run
                // the tool even if its approval arrived while paused.
                for (var i = start; i < end; i++)
                    await subAgent.WaitIfPausedAsync(run.Token).ConfigureAwait(false);

                await run.Handler
                    .ProcessToolCallsAsync(calls.GetRange(start, end - start), run.Session.Mode, run.Token)
                    .ConfigureAwait(false);

                start = end;
            }
        }
        catch (OperationCanceledException) when (run.Token.IsCancellationRequested)
        {
            completed = false;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Sub-agent branch {Index} tool batch failed.", run.Index);
            run.AddNote($"(Tool batch failed: {ex.Message})");
            completed = false;
        }
        finally
        {
            // Whatever interrupted the batch, EVERY call needs a Result: an
            // assistant(tool_calls) turn without matching tool messages is a hard API 400 on
            // the next turn (and the branch continues with tool results in its history).
            //
            // "Ran" means the execution clock was STAMPED. A call the user rejected, a tool that is
            // not allowed in this mode and a call the batch never reached all end up with a Result
            // too (the last group only after the fill below), so counting Results would report work
            // that never happened. ask_user is the one exception: it answers from its waiter before
            // any body runs and never earns a stamp.
            var executed = calls.Count(call =>
                call.ExecutionStartedAtUtc is not null ||
                (call.Function.Name == BasicEnum.AskUser && call.Result is { Success: true }));
            EnsureToolResults(calls);
            subAgent.ToolCallsUsed += executed;
            turn.IsShouldRender = true;
            subAgent.TotalTokens = run.Session.TotalTokens;
            subAgent.NotifyStateChanged();
        }

        return completed && !run.Token.IsCancellationRequested;
    }

    /// <summary>
    /// True when the turn carries payload (text, reasoning or tool calls) - i.e. it is an ANSWER.
    /// Decides both whether the turn enters the branch history and whether it is retried.
    /// <para>
    /// Whitespace-only is nothing: `ConversationSession.IsEmptyAssistant` uses the same rule when it
    /// filters the wire, so accepting such a turn would only mean dropping it from the next request.
    /// </para>
    /// </summary>
    private static bool HasPayload(VisualChatMessage message)
        => !string.IsNullOrWhiteSpace(message.Content)
           || !string.IsNullOrWhiteSpace(message.ReasoningContent)
           || message.ToolCalls is { Count: > 0 };

    /// <summary>Ids of the user messages of the branch session (interject baseline).</summary>
    private static HashSet<string> UserMessageIds(ConversationSession session)
        => session.GetMessagesSnapshot()
            .Where(m => m.Role == ChatMessageRole.User)
            .Select(m => m.Id)
            .ToHashSet();

    /// <summary>
    /// True when the user wrote into the branch while the turn streamed. Detected by message
    /// identity (<see cref="ConversationSession.Revision"/> only as a cheap "something changed"
    /// gate), never by a numeric index: compression rewrites the history and shifts every
    /// position.
    /// </summary>
    private static bool HasNewUserMessage(ConversationSession session, long revisionBeforeTurn, HashSet<string> userIdsBeforeTurn)
    {
        if (session.Revision == revisionBeforeTurn)
            return false;

        return session.GetMessagesSnapshot()
            .Any(m => m.Role == ChatMessageRole.User && !userIdsBeforeTurn.Contains(m.Id));
    }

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
                    toolManager.GetTool(toolCall.Function.Name)?.DisplayName ?? toolCall.Function.Name)
            };
        }
    }

    private void Finish(SubAgentMessage subAgent, SubAgentStatus status, string? errorMessage = null, SubAgentMessage? ownerSubAgent = null)
    {
        subAgent.Status = status;
        // ??= because a limit path stamps the end BEFORE it composes the sentence that reports the
        // measured time: overwriting here would make the UI sample a later clock than the parent's
        // text, and "60 of 60 seconds" would sit next to a badge reading "1:01/1:00".
        subAgent.CompletedAt ??= DateTime.Now;
        subAgent.ErrorMessage = errorMessage;
        if (status != SubAgentStatus.Failed)
            subAgent.IsExpanded = false;

        subAgent.NotifyStateChanged();
        // Nested batches: refresh the owner's SubAgentView (badges live inside its history).
        ownerSubAgent?.NotifyStateChanged();
        NotifyStructuralChange(subAgent);
    }

    private void NotifyStructuralChange(SubAgentMessage subAgent)
        => Volatile.Read(ref SubAgentStateChanged)?.Invoke(subAgent);

    private void OnApprovalRequired(SubAgentMessage subAgent, string toolCallId)
    {
        subAgent.PendingToolCallId = toolCallId;
        subAgent.IsExpanded = true;
        // Blocked on user interaction (approval or ask_user): show the NeedAction badge
        // instead of Running while the branch waits.
        subAgent.Status = SubAgentStatus.NeedAction;
        subAgent.NotifyStateChanged();
        NotifyStructuralChange(subAgent);
    }

    private void OnApprovalResolved(SubAgentMessage subAgent, string toolCallId)
    {
        subAgent.PendingToolCallId = null;
        // Back to Running only when this branch has no more pending interactions;
        // another tool call may have raised NeedAction in the meantime.
        if (subAgent.Status == SubAgentStatus.NeedAction)
        {
            subAgent.Status = SubAgentStatus.Running;
            subAgent.NotifyStateChanged();
            NotifyStructuralChange(subAgent);
        }
    }

    private static VisualChatMessage AddUserMessage(SubAgentMessage subAgent, string content)
    {
        var message = VisualChatMessage.CreateUser(content);
        subAgent.AddMessage(message);
        subAgent.NotifyStateChanged();
        return message;
    }

    /// <summary>
    /// The branch's ANSWER: the content of its last assistant message that carried any.
    /// <para>
    /// The last message IS the result - a branch that finished on its own ends on the text turn that
    /// ended it, and a turn that produced nothing is never recorded in the history at all. The
    /// exception is a branch CUT SHORT: both stop paths (iteration cap, token budget) fire at a turn
    /// boundary, i.e. right after a tool-call turn, and a model that asked for tools without also
    /// narrating them ends the run on a contentless message. Taking that one threw away the answer
    /// the branch had already produced - and both stop paths are precisely the ones that add a note
    /// saying the work may be incomplete, so the parent got "returned an empty response" next to it.
    /// </para>
    /// </summary>
    private static string LastAssistantContent(SubAgentMessage subAgent)
        => LastAnswer(subAgent) ?? EmptyResponse;

    /// <summary>
    /// Content of the branch's last assistant message that carried any, or null when it never spoke.
    /// <para>
    /// The LAST message WITH content, not the last assistant message: a branch that answered and
    /// then issued a tool call ends on a contentless tool-call turn, and taking that one threw away
    /// the answer this helper exists to preserve. Both the report and the failure suffix read it, so
    /// there is one definition of "what the branch said".
    /// </para>
    /// </summary>
    private static string? LastAnswer(SubAgentMessage subAgent)
        => subAgent.GetMessages()
            .LastOrDefault(m => m.Role == ChatMessageRole.Assistant
                                && !m.IsCompressedSummary
                                && !string.IsNullOrWhiteSpace(m.Content))
            ?.Content;

    /// <summary>
    /// <see cref="LastAnswer"/> prefixed for a report. Empty when the branch never produced one: the
    /// empty marker reads like an answer, and pasting it next to a failure explains nothing.
    /// </summary>
    private static string LastResponseSuffix(SubAgentMessage subAgent)
        => LastAnswer(subAgent) is { } content ? $" Last response: {content}" : string.Empty;

    /// <summary>
    /// The limit sentence with the leading space that glues it onto an answer - empty when the
    /// branch ended on its own. Same text as the one the branch reports to its parent; the UI shows
    /// its own LOCALIZED wording from the SAME numbers.
    /// </summary>
    private static string StopSuffix(SubAgentMessage subAgent)
    {
        var text = SubAgentStopReport.ToParentText(subAgent);
        return text.Length == 0 ? string.Empty : " " + text;
    }

    /// <summary>
    /// Parses both argument shapes: the 'tasks' array (the current schema)
    /// and the legacy single-task shape (task / systemPrompt / allowedTools).
    /// </summary>
    private static List<SubAgentTaskDefinition> ParseTasks(string? argsJson)
    {
        if (string.IsNullOrWhiteSpace(argsJson))
            return [];

        try
        {
            var parsed = JsonSerializer.Deserialize<DelegateBatch>(argsJson, BatchJson) ?? new DelegateBatch();

            var tasks = parsed.Tasks is { Length: > 0 } ? parsed.Tasks
                : parsed.Task is not null ? [parsed.Task]
                : [];

            return tasks.Where(t => !string.IsNullOrWhiteSpace(t?.Task)).Select(t => t!).ToList();
        }
        catch (JsonException)
        {
            // Truncated arguments (stream cut mid-escape-sequence): repair what we can —
            // a partially recovered batch is better than failing the whole call.
            var repaired = JsonUtils.DeserializePartialAnonymousType(argsJson, new DelegateBatch());
            var tasks = repaired.Tasks is { Length: > 0 } ? repaired.Tasks
                : repaired.Task is not null ? [repaired.Task]
                : [];

            return tasks.Where(t => !string.IsNullOrWhiteSpace(t?.Task)).Select(t => t!).ToList();
        }
    }

    private static readonly JsonSerializerOptions BatchJson = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private sealed class DelegateBatch
    {
        public SubAgentTaskDefinition[]? Tasks { get; set; }

        // Legacy single-task shape
        public SubAgentTaskDefinition? Task { get; set; }
        public string? SystemPrompt { get; set; }
        public string[]? AllowedTools { get; set; }
    }

    /// <summary>
    /// Filters Agent-mode tools for a branch: category exclusions + optional whitelist.
    /// delegate_task INCLUDED while depth allows recursion (branch delegate tool runs this
    /// orchestrator again with depth + 1); ModeSwitch always excluded.
    /// </summary>
    private IEnumerable<Tool> BuildSubAgentTools(string[]? allowedTools, int depth, SubAgentMessage? ownerSubAgent)
    {
        var recursion = depth < profileManager.ActiveProfile.MaxSubAgentDepth;
        var whitelist = allowedTools is { Length: > 0 } ? allowedTools : null;

        foreach (var tool in toolManager.GetEnabledTools(AppMode.Agent))
        {
            if (tool.Category == ToolCategory.SubAgent || ExcludedCategories.Contains(tool.Category))
                continue;
            if (whitelist is not null && !whitelist.Contains(tool.Name, StringComparer.OrdinalIgnoreCase))
                continue;

            yield return tool;
        }

        if (recursion && (whitelist is null ||
                          whitelist.Contains(BuiltInToolEnum.DelegateTask, StringComparer.OrdinalIgnoreCase)))
        {
            yield return CreateBranchDelegateTool(depth, ownerSubAgent);
        }
    }

    /// <summary>
    /// A depth-aware delegate_task tool for a branch: executing it runs this orchestrator
    /// recursively with depth + 1, so delegated branches can spawn their own fan-outs.
    /// The branch's own SubAgentMessage is passed as the owner: nested batches bump it so
    /// the owner's SubAgentView re-renders and the nested sub-agent UI stays live.
    /// </summary>
    private Tool CreateBranchDelegateTool(int depth, SubAgentMessage? ownerSubAgent)
    {
        Tool self = new()
        {
            Name = BuiltInToolEnum.DelegateTask,
            DisplayName = SharedResource.ToolDelegateTask,
            NativeTool = BuiltInToolDefs.MapMethodToTool(nameof(BuiltInToolDefs.DelegateTask)),
            Category = ToolCategory.SubAgent,
            ExecuteAsync = (args, _) => Task.FromResult(new VsToolResult
            {
                Name = BuiltInToolEnum.DelegateTask,
                Success = false,
                ErrorMessage = SubAgentErrors.ToolCallContextRequired
            }),
            ExecuteWithContextAsync = (args, toolCall, ct) =>
            {
                toolCall.SubAgentDepth = depth + 1;
                return RunBatchAsync(args ?? "{}", toolCall, depth + 1, ownerSubAgent, ct);
            }
        };
        return self;
    }

    /// <summary>
    /// Run-scoped state of ONE branch run: the pinned session, the branch's own tool list, its
    /// tool handler and the RUN-level counters.
    /// <para>
    /// One instance is created per <see cref="RunBranchAsync"/> and shared by every turn. That
    /// is the point: the retry counter belongs to the RUN, so a branch may burn its whole retry
    /// budget across turns - it never gets N retries per turn (which would multiply the LLM
    /// calls and the tokens counted against <c>MaxTokensPerSubAgent</c>). The compression notes
    /// accumulated between the turns are reported to the parent agent once, with the answer.
    /// </para>
    /// </summary>
    private sealed class BranchRun(
        SubAgentTicket ticket,
        ConversationSession session,
        IReadOnlyList<Tool> tools,
        Throttle uiThrottle,
        CancellationToken token,
        int maxRetries,
        int iterationLimit,
        int minAnswerChars)
    {
        private readonly List<string> _notes = [];

        public SubAgentMessage SubAgent { get; } = ticket.SubAgent;

        public ToolCallHandler Handler { get; } = ticket.Handler;

        public ConversationSession Session { get; } = session;

        /// <summary>Explicit tool list of this branch (never null - see RunBranchAsync).</summary>
        public IReadOnlyList<Tool> Tools { get; } = tools;

        /// <summary>Run token: fires on the branch time limit AND on root cancellation.</summary>
        public CancellationToken Token { get; } = token;

        /// <summary>Total attempts allowed for the WHOLE run (not per turn).</summary>
        public int MaxRetries { get; } = maxRetries;

        /// <summary>Turn cap of the run (<see cref="int.MaxValue"/> when unlimited).</summary>
        public int IterationLimit { get; } = iterationLimit;

        /// <summary>Minimum answer length of the run, in characters. 0 = disabled.</summary>
        public int MinAnswerChars { get; } = minAnswerChars;

        public int Index { get; } = ticket.Index;

        /// <summary>Retry attempts consumed by the WHOLE run.</summary>
        public int RetriesUsed;

        /// <summary>Reminders sent for answers that were too short.</summary>
        public int StallNudgesUsed;

        /// <summary>Appends a note reported to the parent agent together with the answer.</summary>
        public void AddNote(string note) => _notes.Add(note);

        /// <summary>All notes as one text, prefixed so they never glue onto the answer.</summary>
        public string NoteText => _notes.Count == 0 ? string.Empty : " " + string.Join(" ", _notes);

        /// <summary>
        /// Per-delta UI touch: marks the streaming message for render and reports the change
        /// through the RUN-wide throttle (one subscriber notification per window for all
        /// messages of all turns).
        /// </summary>
        public void Touch(VisualChatMessage message)
        {
            message.IsShouldRender = true;
            uiThrottle.Notify();
        }
    }

    /// <summary>
    /// One delegated task bound to its UI message and tool handler.
    /// Branch result/flags are published here as <see cref="RunBranchAsync"/> runs.
    /// </summary>
    private sealed class SubAgentTicket(int index, int depth, SubAgentTaskDefinition task,
        SubAgentMessage subAgent, ToolCallHandler handler, SubAgentMessage? ownerSubAgent)
    {
        public int Index { get; } = index;

        /// <summary>Nesting depth of this branch (0 = delegated by the main agent).</summary>
        public int Depth { get; } = depth;

        public SubAgentTaskDefinition Task { get; } = task;

        public SubAgentMessage SubAgent { get; } = subAgent;

        public ToolCallHandler Handler { get; } = handler;

        /// <summary>
        /// SubAgentMessage of the branch that created this batch ('owner').
        /// Null for depth-0 batches (owned implicitly by the main chat). Bumping the owner
        /// re-renders its SubAgentView, which (re)subscribes the nested ToolCallBlocks.
        /// </summary>
        public SubAgentMessage? OwnerSubAgent { get; } = ownerSubAgent;

        /// <summary>Final branch answer text (timeout report / failure report included).</summary>
        public volatile string? ResultText;

        /// <summary>Failure message when the branch errored out.</summary>
        public volatile string? ErrorMessage;

        public bool Failed => ErrorMessage is not null;

        /// <summary>Task header for multi-task result blocks.</summary>
        public string ShortTask
        {
            get
            {
                var t = Task.Task?.Trim() ?? string.Empty;
                var nl = t.IndexOf('\n');
                var firstLine = nl > 0 ? t[..nl] : t;
                return firstLine.Length > 60 ? firstLine[..60] + "..." : firstLine;
            }
        }
    }
}
