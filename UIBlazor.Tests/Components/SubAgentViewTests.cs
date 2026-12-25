namespace UIBlazor.Tests.Components;

using Microsoft.AspNetCore.Components.Web;

/// <summary>
/// Tests for <see cref="SubAgentView"/>
/// </summary>
public class SubAgentViewTests : BunitContext
{
    public SubAgentViewTests()
    {
        // bunit JSInterop в Strict-режиме (дефолт bUnit): ЛЮБОЙ вызов, для которого нет
        // SetupVoid, бросает JSRuntimeUnhandledInvocationException из OnAfterRenderAsync.
        // Поэтому здесь объявлена вся косметическая поверхность компонента, а не только та,
        // что проверяется ассертами: scrollSubAgentToBottom (новые сообщения) и
        // focusSubAgentInput (показ инпута интерсепта). Пропущенный setup — не «мягкий» фейл:
        // исключение всплывает из рендер-пайплайна и подхватывается wait-хелпером
        // асинхронно, поэтому тест падал только на CI (гонка «предикат успел» против
        // «unhandled exception успел»), а локально проходил.
        Services.AddRadzenComponents();
        JSInterop.SetupVoid("Radzen.preventArrows", _ => true);
        JSInterop.SetupVoid("scrollSubAgentToBottom", _ => true);
        JSInterop.SetupVoid("focusSubAgentInput", _ => true);

        // The header renders the usage strip, which reads the active profile (compression threshold
        // and context window) and — in chat mode — the main session. A branch never touches the
        // session, but the component injects it unconditionally, so both services must exist.
        var profileManager = new Mock<IProfileManager>();
        profileManager.Setup(x => x.ActiveProfile).Returns(new ConnectionProfile
        {
            TokensToCompress = 0,
            ContextWindow = 100_000
        });
        Services.AddSingleton(profileManager.Object);

        var chatService = new Mock<IChatService>();
        chatService.Setup(x => x.Session).Returns(new ConversationSession());
        Services.AddSingleton(chatService.Object);

        // Stub MarkdownBlock to avoid JS interop for markdown rendering
        ComponentFactories.AddStub<MarkdownBlock>(parameters => builder =>
        {
            var content = parameters.Get(p => p.Content);
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "class", "markdown-block-stub");
            builder.AddContent(2, content ?? string.Empty);
            builder.CloseElement();
        });

        // Details используется реальный (как в ToolCallBlockTests): SubAgentView рендерит
        // внешний спойлер через HeaderTemplate + класс subagent-details (unmatched attrs),
        // stub бы их потерял. Реальный Details рендерит ChildContent всегда (скрытие CSS).

        // Stub ToolCallBlock to avoid needing IToolManager and IToolCallHandler
        ComponentFactories.AddStub<ToolCallBlock>(parameters => builder =>
        {
            var toolCall = parameters.Get(p => p.ToolCall);
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "class", "toolcall-block-stub");
            builder.AddAttribute(2, "data-tool", toolCall?.Function?.Name ?? "unknown");
            builder.CloseElement();
        });
    }

    private static SubAgentMessage CreateSubAgent(
        SubAgentStatus status = SubAgentStatus.Pending,
        string task = "Test task",
        int totalTokens = 0,
        bool isExpanded = false,
        string? errorMessage = null)
    {
        return new SubAgentMessage
        {
            Status = status,
            Task = task,
            TotalTokens = totalTokens,
            IsExpanded = isExpanded,
            ErrorMessage = errorMessage
        };
    }

    private static VisualChatMessage CreateAssistantMessage(
        string content = "Assistant response",
        string? reasoningContent = null,
        List<ToolCall>? toolCalls = null)
    {
        return new VisualChatMessage
        {
            Role = ChatMessageRole.Assistant,
            Content = content,
            ReasoningContent = reasoningContent ?? string.Empty,
            ToolCalls = toolCalls,
            Timestamp = new DateTime(2024, 1, 15, 10, 30, 0)
        };
    }

    #region Status Badge Tests

    [Fact]
    public void ShouldRenderRunningBadge_WhenStatusRunning()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.Running);

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert
        Assert.Contains(SharedResource.SubAgentRunning, cut.Markup);
        var block = cut.Find(".subagent-block");
        Assert.Contains("status-running", block.ClassList);
    }

    [Fact]
    public void ShouldRenderCompletedBadge_WhenStatusCompleted()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.Completed);

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert
        Assert.Contains(SharedResource.SubAgentCompleted, cut.Markup);
        var block = cut.Find(".subagent-block");
        Assert.Contains("status-completed", block.ClassList);
    }

    [Fact]
    public void ShouldRenderFailedBadge_WhenStatusFailed()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.Failed);

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert
        Assert.Contains(SharedResource.SubAgentFailed, cut.Markup);
        var block = cut.Find(".subagent-block");
        Assert.Contains("status-failed", block.ClassList);
    }

    [Fact]
    public void ShouldRenderCancelledBadge_WhenStatusCancelled()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.Cancelled);

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert
        Assert.Contains(SharedResource.SubAgentCancelled, cut.Markup);
        var block = cut.Find(".subagent-block");
        Assert.Contains("status-cancelled", block.ClassList);
    }

    [Fact]
    public void ShouldRenderNeedActionBadge_WhenStatusNeedAction()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.NeedAction);

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert
        Assert.Contains(SharedResource.SubAgentNeedAction, cut.Markup);
        var block = cut.Find(".subagent-block");
        Assert.Contains("status-need-action", block.ClassList);
    }

    [Fact]
    public void ShouldRenderPausedBadge_WhenStatusPaused()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.Paused);

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert
        Assert.Contains(SharedResource.SubAgentPaused, cut.Markup);
        var block = cut.Find(".subagent-block");
        Assert.Contains("status-paused", block.ClassList);
    }

    [Fact]
    public void ShouldRenderPendingStatusClass_WhenStatusPending()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.Pending);

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert - Pending has no badge but has status class
        var block = cut.Find(".subagent-block");
        Assert.Contains("status-pending", block.ClassList);
    }

    #endregion

    #region Task Display Tests

    [Fact]
    public void ShouldRenderTask_InHeader()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.Completed, task: "Refactor authentication module");

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert
        var taskSpan = cut.Find(".subagent-task");
        Assert.Contains("Refactor authentication module", taskSpan.TextContent);
    }

    [Fact]
    public void ShouldTruncateLongTask_WithEllipsis()
    {
        // Arrange - task longer than 80 characters
        var longTask = new string('A', 100);
        var subAgent = CreateSubAgent(SubAgentStatus.Completed, task: longTask);

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert
        var taskSpan = cut.Find(".subagent-task");
        var text = taskSpan.TextContent;
        Assert.Contains("...", text);
        // Truncated text should be 80 chars + "..."
        Assert.Equal(83, text.Length);
    }

    [Fact]
    public void ShouldNotTruncateShortTask()
    {
        // Arrange - task shorter than 80 characters
        var shortTask = "Short task description";
        var subAgent = CreateSubAgent(SubAgentStatus.Completed, task: shortTask);

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert
        var taskSpan = cut.Find(".subagent-task");
        Assert.Equal(shortTask, taskSpan.TextContent);
    }

    [Fact]
    public void ShouldRenderEmptyTask_WhenTaskIsNull()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.Completed, task: null!);

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert - should not crash, task span should be empty
        var taskSpan = cut.Find(".subagent-task");
        Assert.Equal(string.Empty, taskSpan.TextContent);
    }

    #endregion

    #region Token Display Tests

    [Fact]
    public void ShouldRenderTokens_WhenTotalTokensGreaterThanZero()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.Completed, totalTokens: 1500);

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert - the number lives in the strip's tooltip now, not in a badge
        var item = cut.FindAll(".usage-item")
            .Single(i => i.GetAttribute("title")!.StartsWith(SharedResource.ContextWindow));
        Assert.Contains(1500.ToString("N0"), item.GetAttribute("title"));
    }

    [Fact]
    public void ShouldNotRenderTokens_WhenTotalTokensIsZero()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.Completed, totalTokens: 0);

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert - the strip still shows the context position (0 of the window), but no badge
        // claims a token count of its own
        var item = cut.FindAll(".usage-item")
            .Single(i => i.GetAttribute("title")!.StartsWith(SharedResource.ContextWindow));
        Assert.Contains("(0%)", item.GetAttribute("title"));
    }

    #endregion

    #region Limit badges and the stop line

    /// <summary>
    /// A gauge exists only when the LIMIT exists: MaxIterationsPerSubAgent = 0 means unlimited, and
    /// "3/0" would read as a limit that is already blown.
    /// </summary>
    [Fact]
    public void ShouldNotRenderIterationBadge_WhenLimitDisabled()
    {
        var subAgent = CreateSubAgent(SubAgentStatus.Running);
        subAgent.IterationLimit = 0;
        subAgent.IterationsUsed = 3;

        var cut = Render<SubAgentView>(parameters => parameters.Add(p => p.SubAgent, subAgent));

        Assert.DoesNotContain(cut.FindAll(".usage-item"),
            i => i.GetAttribute("title")!.Contains(SharedResource.MaxIterationsPerSubAgent));
    }

    [Fact]
    public void ShouldRenderIterationBadge_AsCurrentOverMax()
    {
        var subAgent = CreateSubAgent(SubAgentStatus.Running);
        subAgent.IterationLimit = 50;
        subAgent.IterationsUsed = 3;

        var cut = Render<SubAgentView>(parameters => parameters.Add(p => p.SubAgent, subAgent));

        var item = Assert.Single(cut.FindAll(".usage-item"),
            i => i.GetAttribute("title")!.StartsWith(SharedResource.MaxIterationsPerSubAgent));
        Assert.Contains("3 / 50", item.GetAttribute("title"));
    }

    [Fact]
    public void ShouldRenderTokenBudget_OnlyWhenBudgetSet()
    {
        // The two states answer DIFFERENT questions and are labelled differently on purpose: without a
        // budget the number is the context position, with one it is spent-of-limit. The tooltip is what
        // carries that difference, so each state is asserted through its OWN title.
        var unbudgeted = CreateSubAgent(SubAgentStatus.Running, totalTokens: 1234);
        var plain = Render<SubAgentView>(parameters => parameters.Add(p => p.SubAgent, unbudgeted));
        Assert.Contains(1234.ToString("N0"), Assert.Single(plain.FindAll(".usage-item"),
            i => i.GetAttribute("title")!.StartsWith(SharedResource.ContextWindow)).GetAttribute("title"));

        var budgeted = CreateSubAgent(SubAgentStatus.Running, totalTokens: 1234);
        budgeted.TokenBudget = 10_000;
        var withBudget = Render<SubAgentView>(parameters => parameters.Add(p => p.SubAgent, budgeted));
        Assert.Contains($"{1234.ToString("N0")} / {10_000.ToString("N0")}", Assert.Single(withBudget.FindAll(".usage-item"),
            i => i.GetAttribute("title")!.StartsWith(SharedResource.MaxTokensPerSubAgent)).GetAttribute("title"));
    }

    /// <summary>
    /// The time badge is a separate component with its own ticker, so it must be found in the
    /// header even though SubAgentView itself only re-renders on branch events.
    /// </summary>
    [Fact]
    public void ShouldRenderTimeBadge_AsSpentOverLimit_InMss()
    {
        var subAgent = CreateSubAgent(SubAgentStatus.Running);
        subAgent.TimeLimitSeconds = 300;
        subAgent.StartedAt = DateTime.Now.AddSeconds(-45);

        var cut = Render<SubAgentView>(parameters => parameters.Add(p => p.SubAgent, subAgent));

        var badge = Assert.Single(cut.FindAll($"[title='{SharedResource.SubAgentExecutionTime}']"));
        // m:ss on BOTH sides, the same formatting a tool countdown uses (ClockText). The spent side
        // is measured from a wall-clock start, so a stalled test run must not turn this red.
        Assert.Matches(@"0:4\d/5:00", badge.TextContent);
    }

    [Fact]
    public void ShouldNotRenderTimeBadge_WhenTimeLimitDisabled()
    {
        var subAgent = CreateSubAgent(SubAgentStatus.Running);
        subAgent.TimeLimitSeconds = 0;

        var cut = Render<SubAgentView>(parameters => parameters.Add(p => p.SubAgent, subAgent));

        Assert.Empty(cut.FindAll($"[title='{SharedResource.SubAgentExecutionTime}']"));
    }

    /// <summary>
    /// The retry badge shows the countdown in m:ss (ClockText), the same clock the tool timeout
    /// badge uses. A minute-long rate-limit wait is the case that made the format matter: "60..."
    /// is a number, "1:00" is a duration.
    /// </summary>
    [Fact]
    public void ShouldRenderRetryBadge_InMss()
    {
        var subAgent = CreateSubAgent(SubAgentStatus.Running);
        subAgent.IsRetrying = true;
        subAgent.RetryCountdown = 60;
        subAgent.RetryAttempt = 1;
        subAgent.MaxRetryAttempts = 10;

        var cut = Render<SubAgentView>(parameters => parameters.Add(p => p.SubAgent, subAgent));

        var badge = Assert.Single(cut.FindAll(".rz-badge"), b => b.TextContent.Contains(SharedResource.RetryIn));
        Assert.Contains("1:00", badge.TextContent);
        Assert.Contains("1 / 10", badge.TextContent);
    }

    [Fact]
    public void ShouldRenderToolCallBadge_OnlyWhenSomethingRan()
    {
        var idle = CreateSubAgent(SubAgentStatus.Running);
        var idleCut = Render<SubAgentView>(parameters => parameters.Add(p => p.SubAgent, idle));
        Assert.DoesNotContain(idleCut.FindAll(".usage-item"),
            i => i.GetAttribute("title")!.StartsWith(SharedResource.ToolCalls));

        var busy = CreateSubAgent(SubAgentStatus.Running);
        busy.ToolCallsUsed = 12;
        var busyCut = Render<SubAgentView>(parameters => parameters.Add(p => p.SubAgent, busy));
        var item = Assert.Single(busyCut.FindAll(".usage-item"),
            i => i.GetAttribute("title")!.StartsWith(SharedResource.ToolCalls));
        Assert.Equal("12", item.TextContent.Trim());
    }

    /// <summary>
    /// The stop reason is VISIBLE, and it is not the failure box: a branch that hit its limit is
    /// completed, its answer stands.
    /// </summary>
    [Fact]
    public void ShouldRenderStopLine_WhenBranchStoppedAtLimit()
    {
        var subAgent = CreateSubAgent(SubAgentStatus.Completed);
        subAgent.StopReason = SubAgentStopReason.IterationLimit;
        subAgent.IterationLimit = 50;
        subAgent.IterationsUsed = 50;

        var cut = Render<SubAgentView>(parameters => parameters.Add(p => p.SubAgent, subAgent));

        var stop = cut.Find(".subagent-result-stop");
        Assert.Contains(SharedResource.SubAgentStoppedEarly, stop.TextContent);
        Assert.Contains("50", stop.TextContent);
        Assert.Throws<ElementNotFoundException>(() => cut.Find(".subagent-result-error"));
    }

    [Fact]
    public void ShouldNotRenderStopLine_WhenBranchEndedOnItsOwn()
    {
        var subAgent = CreateSubAgent(SubAgentStatus.Completed);

        var cut = Render<SubAgentView>(parameters => parameters.Add(p => p.SubAgent, subAgent));

        Assert.Throws<ElementNotFoundException>(() => cut.Find(".subagent-result-stop"));
    }

    /// <summary>
    /// A counter changes at a TURN BOUNDARY: no new message, no status change, no token through a
    /// message - only Revision. The header must follow, and it is the usage strip inside it that
    /// renders the counters now: it subscribes to the branch's own <c>StateChanged</c>.
    /// </summary>
    [Fact]
    public async Task CounterChange_Alone_RepaintsHeader()
    {
        var subAgent = CreateSubAgent(SubAgentStatus.Running);
        subAgent.IterationLimit = 50;

        var cut = Render<SubAgentView>(parameters => parameters.Add(p => p.SubAgent, subAgent));
        await SettleAsync(cut.Instance, subAgent);
        Assert.Contains("0 / 50", cut.Markup);

        // ONLY the counters move - no new message, no status change, no token through a message,
        // which is exactly the turn boundary the header reports.
        subAgent.IterationsUsed = 7;
        subAgent.ToolCallsUsed = 3;
        subAgent.NotifyStateChanged();

        await cut.WaitForAssertionAsync(() =>
        {
            Assert.Contains("7 / 50", cut.Markup);
            Assert.Equal("3",
                Assert.Single(cut.FindAll(".usage-item"),
                    i => i.GetAttribute("title")!.StartsWith(SharedResource.ToolCalls)).TextContent.Trim());
        });
    }

    /// <summary>
    /// The stop line is what <see cref="SubAgentView"/> itself still renders from the counters, so
    /// they must stay in its change check: a branch that stopped at its iteration limit shows the
    /// numbers of the run that stopped.
    /// </summary>
    [Fact]
    public async Task StopLine_ShowsTheCountersOfTheRunThatStopped()
    {
        var subAgent = CreateSubAgent(SubAgentStatus.Running);
        subAgent.IterationLimit = 50;

        var cut = Render<SubAgentView>(parameters => parameters.Add(p => p.SubAgent, subAgent));
        await SettleAsync(cut.Instance, subAgent);

        // The stop is stamped AFTER the last turn's counters, exactly like the orchestrator does.
        subAgent.IterationsUsed = 50;
        subAgent.StopReason = SubAgentStopReason.IterationLimit;
        subAgent.NotifyStateChanged();

        await cut.WaitForAssertionAsync(
            () => Assert.Contains("50", cut.Find(".subagent-result-stop").TextContent),
            TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// Runs a few notifications until the component reports "nothing changed".
    /// <para>
    /// Needed because the throttling base class records its snapshot only in <c>OnRendered</c>, and
    /// the FIRST render does not go through <c>ShouldRender</c> - a freshly rendered component still
    /// reports a change (its status snapshot is still the default) until one real re-render
    /// completes. Asserting the counters against such a component would prove nothing: the stale
    /// status alone would carry the render.
    /// </para>
    /// </summary>
    private static async Task SettleAsync(SubAgentView view, SubAgentMessage subAgent)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            if (!HasChanges(view))
                return;

            subAgent.NotifyStateChanged();
            await Task.Delay(120, TestContext.Current.CancellationToken);
        }

        Assert.Fail("the component never settled to \"no changes\"");
    }

    /// <summary>
    /// <c>HasChanges</c> is the component's change-detection contract and lives behind the
    /// throttling base class; there is no public surface that answers "would this render?"
    /// without rendering.
    /// </summary>
    private static bool HasChanges(SubAgentView view)
        => (bool)typeof(SubAgentView)
            .GetMethod("HasChanges", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(view, null)!;

    #endregion

    #region Toggle (Expand/Collapse) Tests

    [Fact]
    public void ShouldNotRenderBody_WhenNotExpanded()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.Completed, isExpanded: false);

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert - Details рендерит контент всегда (скрытие через CSS grid 0fr):
        // свернутость выражается отсутствием класса is-expanded на контейнере Details
        var details = cut.Find(".subagent-details");
        Assert.DoesNotContain("is-expanded", details.ClassList);
    }

    [Fact]
    public void ShouldRenderBody_WhenExpanded()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.Completed, isExpanded: true);

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert
        Assert.NotNull(cut.Find(".subagent-body"));
        var details = cut.Find(".subagent-details");
        Assert.Contains("is-expanded", details.ClassList);
    }

    [Fact]
    public async Task Toggle_ClickExpandsBody()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.Completed, isExpanded: false);

        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert initial state - Details collapsed
        var details = cut.Find(".subagent-details");
        Assert.DoesNotContain("is-expanded", details.ClassList);

        // Act - click header to expand (клик теперь на .header Details)
        var header = cut.Find(".subagent-details .header");
        await cut.InvokeAsync(() => header.Click());

        // Assert - body should now be visible, модель обновлена
        Assert.True(subAgent.IsExpanded);
        details = cut.Find(".subagent-details");
        Assert.Contains("is-expanded", details.ClassList);
    }

    [Fact]
    public async Task Toggle_ClickCollapsesBody()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.Completed, isExpanded: true);

        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert initial state - body visible
        Assert.NotNull(cut.Find(".subagent-body"));

        // Act - click header to collapse
        var header = cut.Find(".subagent-details .header");
        await cut.InvokeAsync(() => header.Click());

        // Assert - Details collapsed (контент в DOM, скрыт CSS), модель обновлена
        Assert.False(subAgent.IsExpanded);
        var details = cut.Find(".subagent-details");
        Assert.DoesNotContain("is-expanded", details.ClassList);
    }

    [Fact]
    public async Task Toggle_ClickNotifiesStateChanged()
    {
        // Arrange - клик по заголовку должен писать в модель (SubAgent.IsExpanded)
        // и поднимать Revision, чтобы HasChanges/родительские каскады видели изменение
        var subAgent = CreateSubAgent(SubAgentStatus.Completed, isExpanded: false);
        var revisionBefore = subAgent.Revision;

        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Act
        var header = cut.Find(".subagent-details .header");
        await cut.InvokeAsync(() => header.Click());

        // Assert
        Assert.True(subAgent.IsExpanded);
        Assert.True(subAgent.Revision > revisionBefore);
    }

    [Fact]
    public async Task ControlledExpand_ExternalParameterChange_AppliesToDetails()
    {
        // Arrange - оркестратор принудительно раскрывает блок при апруве
        // (OnApprovalRequired ставит IsExpanded=true) и сворачивает после Finish.
        // Источник истины — SubAgent.IsExpanded, Details следует за ним.
        var subAgent = CreateSubAgent(SubAgentStatus.Running, isExpanded: false);

        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        Assert.DoesNotContain("is-expanded", cut.Find(".subagent-details").ClassList);

        // Act - внешнее принудительное раскрытие (как при апруве):
        // оркестратор всегда поднимает NotifyStateChanged после смены IsExpanded
        subAgent.IsExpanded = true;
        subAgent.NotifyStateChanged();
        cut.Render(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert - Details синхронизировался с внешним состоянием.
        // Рендер структурных изменений проходит через троттлинг 100ms
        // (trailing render) — ждём его через WaitForAssertion.
        await cut.WaitForAssertionAsync(
            () => Assert.Contains("is-expanded", cut.Find(".subagent-details").ClassList),
            TimeSpan.FromSeconds(2));

        // Act - внешнее сворачивание (как после Finish)
        subAgent.IsExpanded = false;
        subAgent.NotifyStateChanged();
        cut.Render(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert
        await cut.WaitForAssertionAsync(
            () => Assert.DoesNotContain("is-expanded", cut.Find(".subagent-details").ClassList),
            TimeSpan.FromSeconds(2));
    }

    /// <summary>
    /// The add-message button must reveal its input on the click itself.
    /// <para>
    /// Regression: <see cref="SubAgentView.HasChanges"/> derived its verdict from the MODEL only
    /// (revision / message count / status / streaming). An idle branch changes nothing, so the
    /// render queued by the click was vetoed and the input appeared only when the branch produced
    /// its next token — reported as "the field appears one iteration later".
    /// </para>
    /// <para>
    /// The extra <c>Render</c> pass is load-bearing: the FIRST <c>ShouldRender</c> call short-circuits
    /// on the initial tracking state (<c>_lastSeenRevision == -1</c>), so an unwarmed component
    /// renders on any change and would hide the defect.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Interject_InputAppearsOnClick_WithoutAnyBranchActivity()
    {
        // Arrange — running branch, warmed-up component, no messages and no token in flight
        var subAgent = CreateSubAgent(SubAgentStatus.Running, isExpanded: true);
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));
        cut.Render(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        var revisionBefore = subAgent.Revision;
        var addBtn = cut.FindAll(".subagent-actions button").Last();

        // Act
        await cut.InvokeAsync(() => addBtn.Click());

        // Assert — the input is there without waiting for a token (the 100 ms trailing render is
        // the only deferral allowed) and the branch model was NOT told about a pure view toggle.
        await cut.WaitForAssertionAsync(
            () => Assert.NotEmpty(cut.FindAll(".subagent-interject-input")),
            TimeSpan.FromSeconds(1));
        Assert.Equal(revisionBefore, subAgent.Revision);

        // The other half of the feature: the revealed input takes focus. Asserted explicitly so a
        // dropped focus call cannot hide behind a registered-but-unused JSInterop setup.
        // The call is issued from OnAfterRenderAsync, i.e. AFTER the markup that shows the input is
        // already observable: asserting on it synchronously raced the render pipeline (the markup
        // assert above could pass while the JS invocation was still in flight), which is what made
        // this test flaky. Wait for the invocation, like the other JS-interop tests do.
        await cut.WaitForAssertionAsync(
            () => Assert.NotEmpty(JSInterop.Invocations["focusSubAgentInput"]),
            TimeSpan.FromSeconds(1));
        var focus = Assert.Single(JSInterop.Invocations["focusSubAgentInput"]);
        Assert.Equal(subAgent.Id, focus.Arguments[0]);
    }

    [Fact]
    public void Interject_InputHiddenByDefault_ShownByAddMessageButton()
    {
        // Arrange — инпут скрыт по умолчанию, панель действий видна при Running
        var subAgent = CreateSubAgent(SubAgentStatus.Running, isExpanded: true);

        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert — панель действий есть, инпута нет
        Assert.NotNull(cut.Find(".subagent-actions"));
        Assert.Empty(cut.FindAll(".subagent-interject-input"));

        // Act — клик по кнопке добавления сообщения
        var addBtn = cut.FindAll(".subagent-actions button").Last();
        cut.InvokeAsync(() => addBtn.Click());

        // Assert — инпут показан
        Assert.NotNull(cut.Find(".subagent-interject-input"));
    }

    [Fact]
    public void Interject_EmptyTextEnter_NoOp()
    {
        // Arrange — пустой текст гвардится в SendInterject (no-op), инпут остаётся
        var subAgent = CreateSubAgent(SubAgentStatus.Running, isExpanded: true);

        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        var addBtn = cut.FindAll(".subagent-actions button").Last();
        cut.InvokeAsync(() => addBtn.Click());

        // Act — Enter с пустым полем
        var input = cut.Find(".subagent-interject-input");
        cut.InvokeAsync(() => input.KeyDown("Enter"));

        // Assert — интерсект не добавлен, инпут не скрыт
        Assert.Equal(0, subAgent.GetMessageCount());
        Assert.NotNull(cut.Find(".subagent-interject-input"));
    }

    [Fact]
    public async Task Interject_EnterWithText_AddedToSessionAndInputHides()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.Running, isExpanded: true);

        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        var addBtn = cut.FindAll(".subagent-actions button").Last();
        cut.InvokeAsync(() => addBtn.Click());

        // Act — ввод текста и Enter
        var input = cut.Find(".subagent-interject-input");
        cut.InvokeAsync(() => input.Input("extra requirement"));
        cut.InvokeAsync(() => input.KeyDown("Enter"));

        // Assert — interject добавлен в сессию ветки, инпут скрыт обратно
        // (рендер структурных изменений проходит через троттлинг 100ms — ждём его)
        Assert.Equal(1, subAgent.GetMessageCount());
        Assert.True(subAgent.AnyMessage(m => m.IsInterject));
        await cut.WaitForAssertionAsync(
            () => Assert.Empty(cut.FindAll(".subagent-interject-input")),
            TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task Interject_IsATextarea_AndKeepsLineBreaks()
    {
        // Arrange — the interject field is the shared AutoGrowTextArea, so a multi-line
        // instruction reaches the branch as typed (the bubble renders it with pre-wrap).
        var subAgent = CreateSubAgent(SubAgentStatus.Running, isExpanded: true);

        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        await cut.InvokeAsync(() => cut.FindAll(".subagent-actions button").Last().Click());

        // Act
        await cut.WaitForAssertionAsync(
            () => Assert.NotEmpty(cut.FindAll(".subagent-interject-input")),
            TimeSpan.FromSeconds(2));
        var input = cut.Find(".subagent-interject-input");
        Assert.Equal("TEXTAREA", input.TagName);
        await cut.InvokeAsync(() => input.Input("first line\nsecond line"));
        await cut.InvokeAsync(() => input.KeyDown("Enter"));

        // Assert
        var interject = Assert.Single(subAgent.GetMessages(), m => m.IsInterject);
        Assert.Equal("first line\nsecond line", interject.Content);
    }

    [Fact]
    public async Task Interject_ShiftEnter_DoesNotSend_AndKeepsTheFieldOpen()
    {
        // Arrange — Shift+Enter is the ONLY way to type a newline: plain Enter submits.
        // (bUnit has no browser default action, so the inserted newline itself is not observable
        // here — what this pins is that Shift+Enter is NOT a submit.)
        var subAgent = CreateSubAgent(SubAgentStatus.Running, isExpanded: true);

        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        await cut.InvokeAsync(() => cut.FindAll(".subagent-actions button").Last().Click());

        // Act
        await cut.WaitForAssertionAsync(
            () => Assert.NotEmpty(cut.FindAll(".subagent-interject-input")),
            TimeSpan.FromSeconds(2));
        var input = cut.Find(".subagent-interject-input");
        await cut.InvokeAsync(() => input.Input("first line"));
        await cut.InvokeAsync(() => input.KeyDown(new KeyboardEventArgs { Key = "Enter", ShiftKey = true }));

        // Assert — nothing sent, the field stays open
        Assert.Equal(0, subAgent.GetMessageCount());
        Assert.NotEmpty(cut.FindAll(".subagent-interject-input"));
    }

    [Fact]
    public async Task Interject_Escape_HidesTheInput()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.Running, isExpanded: true);

        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        await cut.InvokeAsync(() => cut.FindAll(".subagent-actions button").Last().Click());

        // Act
        await cut.WaitForAssertionAsync(
            () => Assert.NotEmpty(cut.FindAll(".subagent-interject-input")),
            TimeSpan.FromSeconds(2));
        await cut.InvokeAsync(() => cut.Find(".subagent-interject-input").KeyDown("Escape"));

        // Assert — hidden back into the button row, nothing sent
        // (the view render is throttled 100ms — ждём его)
        await cut.WaitForAssertionAsync(
            () => Assert.Empty(cut.FindAll(".subagent-interject-input")),
            TimeSpan.FromSeconds(2));
        Assert.Equal(0, subAgent.GetMessageCount());
    }

    [Fact]
    public void Pause_ToggleButton_PausesAndResumes()
    {
        // Arrange — первая кнопка панели действий: пауза/продолжить
        var subAgent = CreateSubAgent(SubAgentStatus.Running, isExpanded: true);

        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        var pauseBtn = cut.Find(".subagent-actions button");
        Assert.False(subAgent.IsPaused);

        // Act / Assert — пауза: статус Paused
        cut.InvokeAsync(() => pauseBtn.Click());
        Assert.True(subAgent.IsPaused);
        Assert.Equal(SubAgentStatus.Paused, subAgent.Status);

        // Act / Assert — продолжить: статус восстановлен в Running
        cut.InvokeAsync(() => pauseBtn.Click());
        Assert.False(subAgent.IsPaused);
        Assert.Equal(SubAgentStatus.Running, subAgent.Status);
    }

    [Fact]
    public async Task Expand_InvokesScrollToBottom()
    {
        // Arrange - при разворачивании чат сабагента должен скроллиться к последнему
        // сообщению (как основной чат делает ScrollToBottomAsync)
        var subAgent = CreateSubAgent(SubAgentStatus.Running, isExpanded: false);

        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Act - клик по заголовку раскрывает блок
        var header = cut.Find(".subagent-details .header");
        await cut.InvokeAsync(() => header.Click());

        // Assert - JS-скролл вызван с id сабагента
        var invocation = JSInterop.VerifyInvoke("scrollSubAgentToBottom");
        Assert.Equal(subAgent.Id, (string)invocation.Arguments[0]!);
    }

    #endregion

    #region Expanded Content - Messages Tests

    [Fact]
    public void ShouldRenderAssistantMessages_WhenExpanded()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.Completed, isExpanded: true);
        subAgent.AddMessage(CreateAssistantMessage(content: "I will analyze the code"));
        subAgent.AddMessage(CreateAssistantMessage(content: "Found 3 issues to fix"));

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert
        var messages = cut.FindAll(".subagent-message-content");
        Assert.Equal(2, messages.Count);
        Assert.Contains("I will analyze the code", cut.Markup);
        Assert.Contains("Found 3 issues to fix", cut.Markup);
    }

    [Fact]
    public void ShouldNotRenderUserMessages_WhenExpanded()
    {
        // Arrange - user messages are skipped in the render loop
        var subAgent = CreateSubAgent(SubAgentStatus.Completed, isExpanded: true);
        subAgent.AddMessage(new VisualChatMessage
        {
            Role = ChatMessageRole.User,
            Content = "User task message"
        });
        subAgent.AddMessage(CreateAssistantMessage(content: "Assistant response"));

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert - only assistant message should be rendered
        var messages = cut.FindAll(".subagent-message-content");
        Assert.Single(messages);
        Assert.DoesNotContain("User task message", cut.Markup);
    }

    [Fact]
    public void ShouldRenderEmptyConversation_WhenNoMessagesAndExpanded()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.Completed, isExpanded: true);

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert - body should render with conversation container but no messages
        Assert.NotNull(cut.Find(".subagent-body"));
        Assert.NotNull(cut.Find(".subagent-conversation"));
        Assert.Empty(cut.FindAll(".subagent-message-content"));
    }

    [Fact]
    public void ShouldRenderReasoningContent_WhenExpandedAndPresent()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.Completed, isExpanded: true);
        subAgent.AddMessage(CreateAssistantMessage(
            content: "Here is my answer",
            reasoningContent: "Let me think about this problem"));

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert - the reasoning block is LAZY: the header is always there (the user must be able
        // to open it), while the body exists only once expanded. It used to be rendered eagerly
        // and hidden by CSS, which made a long think-block re-parse markdown on every token.
        Assert.NotEmpty(cut.FindAll(".reasoning-details"));
        Assert.DoesNotContain("Let me think about this problem", cut.Markup);

        // ...and expanding brings it back.
        cut.Find(".reasoning-details .header").Click();
        Assert.Contains("Let me think about this problem", cut.Markup);
    }

    [Fact]
    public void ShouldRenderFirstTokenWaitBadge_ForEmptyStreamingBranchTurn()
    {
        // The branch bubble is added EAGERLY (before the first token), so the wait badge has
        // somewhere to live: without it a branch whose provider is slow looks hung.
        var subAgent = CreateSubAgent(SubAgentStatus.Running, isExpanded: true);
        subAgent.AddMessage(VisualChatMessage.CreateStreaming());

        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        Assert.NotEmpty(cut.FindAll(".subagent-message-content .first-token-wait-badge"));
    }

    [Fact]
    public void ShouldNotRenderFirstTokenWaitBadge_OnceBranchTurnHasContent()
    {
        var subAgent = CreateSubAgent(SubAgentStatus.Running, isExpanded: true);
        subAgent.AddMessage(VisualChatMessage.CreateStreaming("sub-agent answer"));

        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        Assert.Empty(cut.FindAll(".first-token-wait-badge"));
    }

    #endregion

    #region Expanded Content - Tool Calls Tests

    [Fact]
    public void ShouldRenderToolCalls_WhenExpandedAndPresent()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.Completed, isExpanded: true);
        var toolCall = new ToolCall
        {
            Id = "tc-1",
            Function = new ToolCallFunction
            {
                Name = "read_files",
                Arguments = "{\"filePath\":\"test.cs\"}"
            }
        };
        subAgent.AddMessage(CreateAssistantMessage(
            content: "Reading file",
            toolCalls: [toolCall]));

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert - tool call block stub should be rendered
        var toolCallBlocks = cut.FindAll(".toolcall-block-stub");
        Assert.Single(toolCallBlocks);
        Assert.Equal("read_files", toolCallBlocks[0].GetAttribute("data-tool"));
    }

    [Fact]
    public void ShouldNotRenderToolCallsContainer_WhenNoToolCalls()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.Completed, isExpanded: true);
        subAgent.AddMessage(CreateAssistantMessage(content: "No tools needed"));

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert
        Assert.Throws<ElementNotFoundException>(() => cut.Find(".subagent-toolcalls"));
    }

    [Fact]
    public void ShouldRenderMultipleToolCalls_WhenPresent()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.Completed, isExpanded: true);
        var toolCall1 = new ToolCall
        {
            Id = "tc-1",
            Function = new ToolCallFunction { Name = "read_files", Arguments = "{}" }
        };
        var toolCall2 = new ToolCall
        {
            Id = "tc-2",
            Function = new ToolCallFunction { Name = "grep_search", Arguments = "{}" }
        };
        subAgent.AddMessage(CreateAssistantMessage(
            content: "Using tools",
            toolCalls: [toolCall1, toolCall2]));

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert
        var toolCallBlocks = cut.FindAll(".toolcall-block-stub");
        Assert.Equal(2, toolCallBlocks.Count);
    }

    #endregion

    #region Error Display Tests

    [Fact]
    public void ShouldRenderErrorMessage_WhenFailedAndExpanded()
    {
        // Arrange
        var subAgent = CreateSubAgent(
            SubAgentStatus.Failed,
            isExpanded: true,
            errorMessage: "Connection timeout to API");

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert
        Assert.NotNull(cut.Find(".subagent-result-error"));
        Assert.Contains("Connection timeout to API", cut.Markup);
    }

    [Fact]
    public void ShouldNotRenderErrorMessage_WhenFailedButNotExpanded()
    {
        // Arrange
        var subAgent = CreateSubAgent(
            SubAgentStatus.Failed,
            isExpanded: false,
            errorMessage: "Connection timeout to API");

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert - Details рендерит контент всегда (скрыт CSS): ошибка в DOM,
        // но блок свернут (нет is-expanded)
        Assert.Contains("Connection timeout to API", cut.Markup);
        Assert.DoesNotContain("is-expanded", cut.Find(".subagent-details").ClassList);
    }

    [Fact]
    public void ShouldNotRenderErrorMessage_WhenFailedButErrorMessageIsNull()
    {
        // Arrange
        var subAgent = CreateSubAgent(
            SubAgentStatus.Failed,
            isExpanded: true,
            errorMessage: null);

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert
        Assert.Throws<ElementNotFoundException>(() => cut.Find(".subagent-result-error"));
    }

    [Fact]
    public void ShouldNotRenderErrorMessage_WhenCompletedAndExpanded()
    {
        // Arrange
        var subAgent = CreateSubAgent(
            SubAgentStatus.Completed,
            isExpanded: true,
            errorMessage: "Some old error");

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert - error block only shows for Failed status
        Assert.Throws<ElementNotFoundException>(() => cut.Find(".subagent-result-error"));
    }

    #endregion

    #region Compressing Indicator Tests

    [Fact]
    public void ShouldRenderCompressingBadge_WhenIsCompressing()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.Running);
        subAgent.IsCompressing = true;

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert
        Assert.Contains(SharedResource.Compressing, cut.Markup);
    }

    [Fact]
    public void ShouldNotRenderCompressingBadge_WhenNotCompressing()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.Running);
        subAgent.IsCompressing = false;

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert
        Assert.DoesNotContain(SharedResource.Compressing, cut.Markup);
    }

    #endregion

    #region Data Attribute Tests

    [Fact]
    public void ShouldRenderDataSubAgentId_Attribute()
    {
        // Arrange
        var subAgent = CreateSubAgent(SubAgentStatus.Completed);

        // Act
        var cut = Render<SubAgentView>(parameters => parameters
            .Add(p => p.SubAgent, subAgent));

        // Assert
        var block = cut.Find(".subagent-block");
        Assert.Equal(subAgent.Id, block.GetAttribute("data-subagent-id"));
    }

    #endregion
}
