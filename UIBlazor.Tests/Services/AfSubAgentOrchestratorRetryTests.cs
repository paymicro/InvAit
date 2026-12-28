using Microsoft.Extensions.Logging.Abstractions;

namespace UIBlazor.Tests.Services;

/// <summary>
/// Retries inside a sub-agent branch: the LLM turn throws on the first attempts and succeeds
/// on the last one. The transport is scripted, but ChatService.ProcessStreamAsync is the REAL
/// one (see <see cref="ScriptedChatService"/>), so the failure surfaces from production code
/// exactly as it does in the app. The branch must complete successfully, the retry
/// handler must be consulted (GetRetryDelay/WaitForRetryAsync), and the final answer must
/// reach the delegate_task result. When the retry budget is exhausted, the last exception
/// escapes the retry loop and the branch fails (previous single-attempt behavior).
/// <para>
/// Only a RETRYABLE failure spends the budget (<see cref="LlmApiException.IsRetryable"/>): a
/// permanent one fails the branch on the first attempt, because a wrong API key or a model that
/// does not exist answers identically every time.
/// </para>
/// </summary>
public class AfSubAgentOrchestratorRetryTests
{
    private readonly Mock<IProfileManager> _profileManager = new();
    private readonly Mock<ISystemPromptBuilder> _promptBuilder = new();
    private readonly Mock<IToolManager> _toolManager = new();
    private readonly Mock<IContentFilter> _contentFilter = new();
    private readonly Mock<ICommonSettingsProvider> _commonSettings = new();
    private readonly Mock<IRetryHandler> _retryHandler = new();

    public AfSubAgentOrchestratorRetryTests()
    {
        // No HTTP call is made: the stub chat service throws before enumerating deltas.
        _profileManager.SetupGet(p => p.ActiveProfile).Returns(new ConnectionProfile
        {
            Endpoint = "http://localhost:1",
            ApiKey = "key",
            Model = "test-model"
        });
        _promptBuilder
            .Setup(b => b.PrepareSubAgentSystemPromptAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("sub prompt");
        _toolManager.Setup(t => t.GetEnabledTools(AppMode.Agent)).Returns([]);

        _commonSettings.SetupGet(s => s.Current).Returns(new CommonOptions { MaxRetries = 3 });

        _retryHandler.Setup(r => r.GetRetryDelay(It.IsAny<int>(), It.IsAny<int?>())).Returns(0);
        _retryHandler
            .Setup(r => r.WaitForRetryAsync(It.IsAny<int>(), It.IsAny<Action<int>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
    }

    private AfSubAgentOrchestrator CreateOrchestrator(IChatService chatService)
        => new(
            _profileManager.Object,
            _promptBuilder.Object,
            _toolManager.Object,
            chatService,
            _commonSettings.Object,
            _retryHandler.Object,
            NullLogger<AfSubAgentOrchestrator>.Instance);

    private static ToolCall CreateToolCall()
        => new()
        {
            Id = "tc-1",
            Function = new ToolCallFunction { Name = BuiltInToolEnum.DelegateTask }
        };

    private const string Args = """{"tasks":[{"task":"do it","systemPrompt":"sp","allowedTools":[]}]}""";

    [Fact]
    public async Task ExecuteAsync_TransientFailures_RetriedAndBranchSucceeds()
    {
        // REAL ChatService, scripted transport: the production ProcessStreamAsync applies the
        // deltas and closes the message, so the assertion covers shipping code.
        using var chatService = ScriptedChatService.Create(Turns.FailFirst(failures: 2));
        var orchestrator = CreateOrchestrator(chatService.Service);
        var toolCall = CreateToolCall();

        var result = await orchestrator.ExecuteAsync(Args, toolCall, TestContext.Current.CancellationToken);

        // Two transient failures + one success = three calls.
        Assert.Equal(3, chatService.Calls);

        // The retry handler was consulted for each failed attempt.
        _retryHandler.Verify(r => r.GetRetryDelay(1, It.IsAny<int?>()), Times.Once);
        _retryHandler.Verify(r => r.GetRetryDelay(2, It.IsAny<int?>()), Times.Once);
        _retryHandler.Verify(
            r => r.WaitForRetryAsync(It.IsAny<int>(), It.IsAny<Action<int>>(), It.IsAny<CancellationToken>()),
            Times.Exactly(2));

        // The branch completed successfully and the answer reached the tool result.
        var branch = Assert.Single(toolCall.SubAgents!);
        Assert.Equal(SubAgentStatus.Completed, branch.Status);
        Assert.True(result.Success);
        Assert.Contains("sub-agent answer", result.Result);

        // Retry badges were armed during the failures and reset after the wait.
        Assert.False(branch.IsRetrying);
        Assert.Equal(0, branch.RetryCountdown);
        Assert.Equal(3, branch.MaxRetryAttempts);
    }

    [Fact]
    public async Task ExecuteAsync_RetriesExhausted_BranchFails()
    {
        using var chatService = ScriptedChatService.Create(Turns.FailFirst(failures: 10));
        var orchestrator = CreateOrchestrator(chatService.Service);
        var toolCall = CreateToolCall();

        var result = await orchestrator.ExecuteAsync(Args, toolCall, TestContext.Current.CancellationToken);

        // MaxRetries = 3: three attempts, then the last exception escapes the retry loop.
        Assert.Equal(3, chatService.Calls);
        _retryHandler.Verify(
            r => r.WaitForRetryAsync(It.IsAny<int>(), It.IsAny<Action<int>>(), It.IsAny<CancellationToken>()),
            Times.Exactly(2));

        var branch = Assert.Single(toolCall.SubAgents!);
        Assert.Equal(SubAgentStatus.Failed, branch.Status);
        Assert.NotEmpty(branch.ErrorMessage!);
        Assert.False(result.Success);
    }

    /// <summary>
    /// A permanent failure does not spend the retry budget. Before this, a branch with a wrong
    /// API key made three identical attempts with backoff between them: minutes of waiting for an
    /// answer that was knowable on the first attempt, billed against the parent agent's patience.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_PermanentFailure_NotRetried()
    {
        using var chatService = ScriptedChatService.Create(
            Turns.HttpStatus(401, "HttpCode: 401 | invalid api key"));
        var orchestrator = CreateOrchestrator(chatService.Service);
        var toolCall = CreateToolCall();

        var result = await orchestrator.ExecuteAsync(Args, toolCall, TestContext.Current.CancellationToken);

        // Exactly ONE attempt: the failure is knowable and repeating it changes nothing.
        Assert.Equal(1, chatService.Calls);
        _retryHandler.Verify(
            r => r.WaitForRetryAsync(It.IsAny<int>(), It.IsAny<Action<int>>(), It.IsAny<CancellationToken>()),
            Times.Never);

        var branch = Assert.Single(toolCall.SubAgents!);
        Assert.Equal(SubAgentStatus.Failed, branch.Status);
        Assert.Contains("401", branch.ErrorMessage);
        Assert.False(result.Success);

        // No retry badge was ever armed for a failure that was not going to be retried.
        Assert.False(branch.IsRetrying);
        Assert.Equal(0, branch.RetryAttempt);

        // The bubble is added eagerly (it hosts the wait-for-first-token badge), so an attempt that
        // produced nothing has to be taken back: an empty assistant turn is unusable context and a
        // frozen bubble on screen.
        Assert.DoesNotContain(branch.GetMessages(),
            m => m.Role == ChatMessageRole.Assistant
                 && string.IsNullOrWhiteSpace(m.Content)
                 && string.IsNullOrWhiteSpace(m.ReasoningContent)
                 && m.ToolCalls is not { Count: > 0 });
    }

    /// <summary>
    /// A branch turn that arrives EMPTY (no content, no reasoning, no tool calls) is retried on the
    /// same run-level budget as a transport failure. Before this the branch ended immediately and
    /// the parent received "(Sub-agent returned an empty response.)" - a silent model was
    /// indistinguishable from a working one that had nothing to say.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_EmptyTurns_RetriedAndBranchSucceeds()
    {
        using var chatService = ScriptedChatService.Create(Turns.EmptyFirst(empties: 2));
        var orchestrator = CreateOrchestrator(chatService.Service);
        var toolCall = CreateToolCall();

        var result = await orchestrator.ExecuteAsync(Args, toolCall, TestContext.Current.CancellationToken);

        // Two empty turns plus the answering turn: an empty turn is an ATTEMPT, not an outcome.
        Assert.Equal(3, chatService.Calls);

        // The same backoff protocol as a failed attempt: badge armed, handler consulted.
        _retryHandler.Verify(r => r.GetRetryDelay(1, It.IsAny<int?>()), Times.Once);
        _retryHandler.Verify(r => r.GetRetryDelay(2, It.IsAny<int?>()), Times.Once);
        _retryHandler.Verify(
            r => r.WaitForRetryAsync(It.IsAny<int>(), It.IsAny<Action<int>>(), It.IsAny<CancellationToken>()),
            Times.Exactly(2));

        var branch = Assert.Single(toolCall.SubAgents!);
        Assert.True(result.Success);
        Assert.Contains("sub-agent answer", result.Result);

        // The armed attempt numbers are the discriminating assertion: before the change no attempt
        // was ever armed, so both were 0.
        Assert.Equal(3, branch.MaxRetryAttempts);
        Assert.Equal(2, branch.RetryAttempt);

        // An empty turn leaves no trace, so no empty assistant turn has to be carried by the next
        // request.
        Assert.DoesNotContain(branch.GetMessages(),
            m => m.Role == ChatMessageRole.Assistant
                 && string.IsNullOrWhiteSpace(m.Content)
                 && string.IsNullOrWhiteSpace(m.ReasoningContent)
                 && m.ToolCalls is not { Count: > 0 });

        // The badge is disarmed after the wait.
        Assert.False(branch.IsRetrying);
        Assert.Equal(0, branch.RetryCountdown);
    }

    /// <summary>
    /// An endlessly silent model must not retry forever: the empty turn shares the RUN budget. The
    /// status and the marker text are not proof - a branch that never answered was already Completed
    /// with the same marker after ONE call. What this test pins is the budget.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_EmptyTurnsExhaustBudget_BranchReportsEmptyAnswer()
    {
        using var chatService = ScriptedChatService.Create(Turns.EmptyFirst(empties: 10));
        var orchestrator = CreateOrchestrator(chatService.Service);
        var toolCall = CreateToolCall();

        var result = await orchestrator.ExecuteAsync(Args, toolCall, TestContext.Current.CancellationToken);

        // MaxRetries = 3 means three CALLS: the last allowed attempt reports the outcome, a fourth
        // call would be one over budget.
        Assert.Equal(3, chatService.Calls);
        _retryHandler.Verify(r => r.GetRetryDelay(1, It.IsAny<int?>()), Times.Once);
        _retryHandler.Verify(r => r.GetRetryDelay(2, It.IsAny<int?>()), Times.Once);
        _retryHandler.Verify(r => r.GetRetryDelay(3, It.IsAny<int?>()), Times.Never);
        _retryHandler.Verify(
            r => r.WaitForRetryAsync(It.IsAny<int>(), It.IsAny<Action<int>>(), It.IsAny<CancellationToken>()),
            Times.Exactly(2));

        var branch = Assert.Single(toolCall.SubAgents!);
        Assert.Equal(3, branch.MaxRetryAttempts);
        Assert.Equal(2, branch.RetryAttempt);

        // Nothing errored, so the run is Completed and the parent gets the documented marker - plus
        // a note with the attempt count, which the marker alone cannot convey.
        Assert.Equal(SubAgentStatus.Completed, branch.Status);
        Assert.Contains("(Sub-agent returned an empty response.)", result.Result);
        Assert.Contains("(No output after 3 attempt(s).)", result.Result);
        Assert.False(branch.IsRetrying);
    }

    /// <summary>
    /// A reasoning-only turn IS payload: <c>HasPayload</c> counts <c>ReasoningContent</c>, so a
    /// reasoning model must not burn the retry budget on every successful turn. It is NOT an answer
    /// either - the branch has nothing to hand its parent - so the run is REMINDED and given another
    /// turn instead (see <c>MinAnswerChars</c>). The reminder is a turn, not an attempt: the retry
    /// handler is never consulted.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_ReasoningOnlyTurn_NotRetried()
    {
        using var chatService = ScriptedChatService.Create((index, capture) =>
            index == 0
                ? Turns.ReasoningOnly()(index, capture)
                : Turns.Text("sub-agent answer")(index, capture));
        var orchestrator = CreateOrchestrator(chatService.Service);
        var toolCall = CreateToolCall();

        var result = await orchestrator.ExecuteAsync(Args, toolCall, TestContext.Current.CancellationToken);

        // Two TURNS: the reasoning-only one and the answer the reminder bought. No retry was spent.
        Assert.Equal(2, chatService.Calls);
        _retryHandler.Verify(
            r => r.WaitForRetryAsync(It.IsAny<int>(), It.IsAny<Action<int>>(), It.IsAny<CancellationToken>()),
            Times.Never);

        var branch = Assert.Single(toolCall.SubAgents!);
        Assert.Equal(0, branch.RetryAttempt);
        Assert.Contains("sub-agent answer", result.Result);

        // The textless turn was DISCARDED: the wire carries only Content, so an assistant message
        // with nothing in it would reach the provider as an empty turn.
        Assert.DoesNotContain(branch.GetMessages(),
            m => m.Role == ChatMessageRole.Assistant && string.IsNullOrWhiteSpace(m.Content));
    }

    /// <summary>
    /// A failure that is NOT an <see cref="LlmApiException"/> is a bug in our own code (the transport
    /// wraps everything it produces). Retrying it hides the bug behind minutes of waiting.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_NonLlmException_NotRetried()
    {
        using var chatService = ScriptedChatService.Create(
            Turns.Throw(new NullReferenceException("Object reference not set")));
        var orchestrator = CreateOrchestrator(chatService.Service);
        var toolCall = CreateToolCall();

        var result = await orchestrator.ExecuteAsync(Args, toolCall, TestContext.Current.CancellationToken);

        Assert.Equal(1, chatService.Calls);
        _retryHandler.Verify(
            r => r.WaitForRetryAsync(It.IsAny<int>(), It.IsAny<Action<int>>(), It.IsAny<CancellationToken>()),
            Times.Never);

        var branch = Assert.Single(toolCall.SubAgents!);
        Assert.Equal(SubAgentStatus.Failed, branch.Status);
        Assert.False(result.Success);
    }

    /// <summary>
    /// The branch passes the HTTP status into the delay decision, so a 429 gets the minute
    /// schedule instead of the 2/5/10/20 s table. Without the status a rate-limited endpoint
    /// would be hit three times inside the window that is refusing.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_RateLimited429_PassesTheStatusToTheDelayDecision()
    {
        using var chatService = ScriptedChatService.Create(
            Turns.HttpStatus(429, "HttpCode: 429 | slow down"));
        var orchestrator = CreateOrchestrator(chatService.Service);
        var toolCall = CreateToolCall();

        await orchestrator.ExecuteAsync(Args, toolCall, TestContext.Current.CancellationToken);

        _retryHandler.Verify(r => r.GetRetryDelay(1, 429), Times.Once);
        _retryHandler.Verify(r => r.GetRetryDelay(2, 429), Times.Once);
    }

    // ------------------------------------------------------------------------------------
    // Pause must hold the RETRY back
    // ------------------------------------------------------------------------------------

    /// <summary>
    /// A pause that arrives while the branch waits out its backoff holds the retry back. The turn
    /// loop's own gate sits at the loop HEAD, which a retry never reaches - the retry re-enters the
    /// turn inside <c>RunBranchTurnAsync</c> - so a paused branch used to arm the badge, wait the
    /// backoff (minutes, on a 429) and issue the next LLM call anyway.
    /// </summary>
    [Fact(Timeout = 30000)]
    public async Task ExecuteAsync_PausedDuringBackoff_HoldsTheRetryUntilResumed()
    {
        var toolCall = CreateToolCall();
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _retryHandler
            .Setup(r => r.WaitForRetryAsync(It.IsAny<int>(), It.IsAny<Action<int>>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                // Pause WHILE the backoff of attempt 1 is being waited out.
                toolCall.SubAgents![0].Pause();
                paused.TrySetResult();
                return Task.CompletedTask;
            });

        using var chatService = ScriptedChatService.Create(Turns.FailFirst(failures: 1));
        var orchestrator = CreateOrchestrator(chatService.Service);

        var run = orchestrator.ExecuteAsync(Args, toolCall, TestContext.Current.CancellationToken);

        await paused.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var subAgent = toolCall.SubAgents![0];
        Assert.True(subAgent.IsPaused);

        // While paused: the retry is held back - no second LLM call.
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal(1, chatService.Calls);

        subAgent.Resume();
        var result = await run;

        Assert.Equal(2, chatService.Calls);
        Assert.Equal(SubAgentStatus.Completed, subAgent.Status);
        Assert.True(result.Success);
        Assert.Contains("sub-agent answer", result.Result);
    }

    /// <summary>
    /// A pause that arrives while the FAILING turn streams holds the retry back too: the retry is
    /// spent before the attempt is made, so the gate has to sit in front of the attempt, not only
    /// in front of the next turn.
    /// </summary>
    [Fact(Timeout = 30000)]
    public async Task ExecuteAsync_PausedWhileTurnFails_DoesNotRetryUntilResumed()
    {
        var toolCall = CreateToolCall();
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var chatService = ScriptedChatService.Create((index, capture) =>
            index == 0
                ? FailAfter(() =>
                {
                    toolCall.SubAgents![0].Pause();
                    paused.TrySetResult();
                })
                : Turns.Text("sub-agent answer")(index, capture));

        var orchestrator = CreateOrchestrator(chatService.Service);
        var run = orchestrator.ExecuteAsync(Args, toolCall, TestContext.Current.CancellationToken);

        await paused.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var subAgent = toolCall.SubAgents![0];
        Assert.True(subAgent.IsPaused);

        // The failing attempt is over, but the retry it earned must not fire while paused.
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal(1, chatService.Calls);

        subAgent.Resume();
        var result = await run;

        Assert.Equal(2, chatService.Calls);
        Assert.Equal(SubAgentStatus.Completed, subAgent.Status);
        Assert.True(result.Success);
        Assert.Contains("sub-agent answer", result.Result);
    }

    // ------------------------------------------------------------------------------------
    // A turn cut off by the output token limit (finish_reason: "length")
    // ------------------------------------------------------------------------------------

    /// <summary>
    /// A turn cut off by the output token limit is an ATTEMPT, not an answer: its text is a PREFIX
    /// of what the model meant to say. Before this the branch accepted it - the loop saw no tool
    /// calls, broke out, and the parent received half a sentence as the deliverable, with the retry
    /// budget untouched.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_TruncatedTurn_RetriedAndBranchSucceeds()
    {
        using var chatService = ScriptedChatService.Create(Turns.TruncatedFirst(truncations: 1));
        var orchestrator = CreateOrchestrator(chatService.Service);
        var toolCall = CreateToolCall();

        var result = await orchestrator.ExecuteAsync(Args, toolCall, TestContext.Current.CancellationToken);

        // The truncated turn plus the answering one: the cut spent one attempt of the budget.
        Assert.Equal(2, chatService.Calls);
        _retryHandler.Verify(r => r.GetRetryDelay(1, It.IsAny<int?>()), Times.Once);
        _retryHandler.Verify(
            r => r.WaitForRetryAsync(It.IsAny<int>(), It.IsAny<Action<int>>(), It.IsAny<CancellationToken>()),
            Times.Once);

        var branch = Assert.Single(toolCall.SubAgents!);
        Assert.Equal(SubAgentStatus.Completed, branch.Status);
        Assert.True(result.Success);
        Assert.Contains("sub-agent answer", result.Result);

        // The prefix must not ride into the next request: the model would read a cut sentence as
        // its own last utterance and continue from it.
        Assert.DoesNotContain("half an ans", result.Result);
        Assert.DoesNotContain(branch.GetMessages(),
            m => m.Role == ChatMessageRole.Assistant && (m.Content ?? string.Empty).Contains("half an ans"));

        // The badge is disarmed after the wait.
        Assert.False(branch.IsRetrying);
        Assert.Equal(0, branch.RetryCountdown);
    }

    /// <summary>
    /// An endlessly truncated model must not retry forever: the cut shares the RUN budget. The
    /// deciding attempt KEEPS its text - it is the only work the branch produced - and a note tells
    /// the parent the sentence stops mid-word, which the text itself cannot say.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_TruncatedEveryTurn_BudgetSpent_BranchReportsPartialAnswerWithNote()
    {
        using var chatService = ScriptedChatService.Create(Turns.Truncated());
        var orchestrator = CreateOrchestrator(chatService.Service);
        var toolCall = CreateToolCall();

        var result = await orchestrator.ExecuteAsync(Args, toolCall, TestContext.Current.CancellationToken);

        // MaxRetries = 3 means three CALLS: the last allowed attempt reports the outcome.
        Assert.Equal(3, chatService.Calls);
        _retryHandler.Verify(r => r.GetRetryDelay(1, It.IsAny<int?>()), Times.Once);
        _retryHandler.Verify(r => r.GetRetryDelay(2, It.IsAny<int?>()), Times.Once);
        _retryHandler.Verify(r => r.GetRetryDelay(3, It.IsAny<int?>()), Times.Never);

        var branch = Assert.Single(toolCall.SubAgents!);
        Assert.Equal(SubAgentStatus.Completed, branch.Status);
        Assert.Contains("half an ans", result.Result);
        Assert.Contains("(Answer cut off by the output token limit after 3 attempt(s).)", result.Result);
        Assert.False(branch.IsRetrying);
    }

    /// <summary>
    /// A truncated turn can carry tool calls whose arguments were cut mid-JSON. Executing them would
    /// run a half-written call, and leaving <c>assistant(tool_calls)</c> without matching results in
    /// the wire is a hard API 400 - so the calls go with the attempt.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_TruncatedTurnWithToolCalls_CallsAreDroppedNotExecuted()
    {
        using var chatService = ScriptedChatService.Create(Turns.TruncatedWithToolCalls(new ToolCall
        {
            Id = "tc-truncated",
            Function = new ToolCallFunction { Name = BuiltInToolEnum.ReadFiles, Arguments = "{\"filePath\":\"a" }
        }));
        var orchestrator = CreateOrchestrator(chatService.Service);
        var toolCall = CreateToolCall();

        var result = await orchestrator.ExecuteAsync(Args, toolCall, TestContext.Current.CancellationToken);

        // Every attempt was truncated, so the budget is spent and the branch ends on the cut turn.
        Assert.Equal(3, chatService.Calls);

        var branch = Assert.Single(toolCall.SubAgents!);
        Assert.Equal(SubAgentStatus.Completed, branch.Status);
        Assert.Equal(0, branch.ToolCallsUsed);

        // No half-written call survives on the message the branch reports.
        Assert.DoesNotContain(branch.GetMessages(), m => m.ToolCalls is { Count: > 0 });

        // Nothing was cut off: the model produced no answer at all, so the EMPTY wording is the one
        // that describes the run - "cut off" would claim a sentence that never existed.
        Assert.Contains("(No output after 3 attempt(s).)", result.Result);
        Assert.DoesNotContain("cut off", result.Result);
    }

    /// <summary>
    /// Cancelled while waiting out the backoff of a truncated attempt: the prefix must be taken back
    /// explicitly. The OCE handler only discards a turn WITHOUT payload, and a truncated turn has
    /// one - so without the catch around the attempt the branch reported a cut sentence as its last
    /// response, which is the original bug resurfacing on the cancel path.
    /// </summary>
    [Fact(Timeout = 30000)]
    public async Task ExecuteAsync_CancelledDuringTruncatedBackoff_PrefixIsTakenBack()
    {
        var toolCall = CreateToolCall();

        // The real handler throws OCE when the branch token fires during the countdown.
        _retryHandler
            .Setup(r => r.WaitForRetryAsync(It.IsAny<int>(), It.IsAny<Action<int>>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                toolCall.SubAgents![0].Cancel();
                throw new OperationCanceledException();
            });

        using var chatService = ScriptedChatService.Create(Turns.Truncated());
        var orchestrator = CreateOrchestrator(chatService.Service);

        var result = await orchestrator.ExecuteAsync(Args, toolCall, TestContext.Current.CancellationToken);

        var branch = Assert.Single(toolCall.SubAgents!);
        Assert.Equal(SubAgentStatus.Cancelled, branch.Status);

        // The prefix is not an answer: it must not survive as the branch's last response.
        Assert.DoesNotContain("half an ans", result.Result);
        Assert.DoesNotContain(branch.GetMessages(),
            m => m.Role == ChatMessageRole.Assistant && (m.Content ?? string.Empty).Contains("half an ans"));
    }

    /// <summary>
    /// The run ENDS on the deciding truncated turn. The retry budget is spent, so the loop must not
    /// buy another turn for that answer: a stall reminder (a truncated answer is often shorter than
    /// <c>MinAnswerChars</c> - a reasoning model that burned the completion budget on thinking emits
    /// a few characters of text) would issue a call past the budget with the prefix still in the
    /// history.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_TruncatedShortAnswer_BudgetSpent_DoesNotBuyAnotherTurn()
    {
        // "ok" is 2 characters: far below the default MinAnswerChars of 10, so the stall rule would
        // have reminded the branch and continued.
        using var chatService = ScriptedChatService.Create(Turns.Truncated("ok"));
        var orchestrator = CreateOrchestrator(chatService.Service);
        var toolCall = CreateToolCall();

        var result = await orchestrator.ExecuteAsync(Args, toolCall, TestContext.Current.CancellationToken);

        // MaxRetries = 3 means three CALLS - no fourth turn for the reminder.
        Assert.Equal(3, chatService.Calls);

        var branch = Assert.Single(toolCall.SubAgents!);
        Assert.Equal(SubAgentStatus.Completed, branch.Status);
        Assert.Contains("ok", result.Result);
        Assert.Contains("(Answer cut off by the output token limit after 3 attempt(s).)", result.Result);

        // No reminder was appended: the run ended on the deciding turn.
        Assert.DoesNotContain(branch.GetMessages(),
            m => m.Role == ChatMessageRole.User && (m.Content ?? string.Empty).Contains("stuck in a loop"));
    }

    /// <summary>
    /// A turn that runs <paramref name="before"/> and then fails the way the real transport fails
    /// (an <see cref="LlmApiException"/>, the only retryable shape). An async iterator, so the
    /// failure surfaces from the stream and not before the message is opened.
    /// </summary>
    private static async IAsyncEnumerable<ChatDelta> FailAfter(Action before)
    {
        await Task.Yield();
        before();
        throw new LlmApiException("transient failure");
#pragma warning disable CS0162 // Unreachable: keeps this method an async iterator (throw on MoveNext).
        yield break;
#pragma warning restore CS0162
    }
}
