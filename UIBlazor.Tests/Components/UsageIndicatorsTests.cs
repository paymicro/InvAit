using System.Globalization;

namespace UIBlazor.Tests.Components;

/// <summary>
/// Tests for <see cref="UsageIndicators"/>: the strip is a LINE of icon + circular gauge, the
/// numbers live in the tooltip, and the gauge colour follows the thresholds of
/// <see cref="UsageIndicatorBuilder"/>.
/// </summary>
public class UsageIndicatorsTests : BunitContext
{
    private readonly Mock<IChatService> _mockChatService;
    private readonly Mock<IProfileManager> _mockProfileManager;
    private readonly ConversationSession _session;
    private readonly ConnectionProfile _profile;

    public UsageIndicatorsTests()
    {
        _mockChatService = new Mock<IChatService>();
        _mockProfileManager = new Mock<IProfileManager>();

        _session = new ConversationSession { TotalTokens = 0 };
        _profile = new ConnectionProfile
        {
            TokensToCompress = 0,
            ContextWindow = 100_000
        };

        _mockChatService.Setup(x => x.Session).Returns(_session);
        _mockProfileManager.Setup(x => x.ActiveProfile).Returns(_profile);

        Services.AddSingleton(_mockChatService.Object);
        Services.AddSingleton(_mockProfileManager.Object);
        Services.AddRadzenComponents();
    }

    #region Sub-agent mode Tests

    /// <summary>
    /// A branch reports its OWN numbers, not the main chat's: the strip is shared, the source is
    /// not.
    /// </summary>
    [Fact]
    public void SubAgentMode_ReadsTheBranchNumbers()
    {
        // Arrange - the main chat has a completely different position
        _session.TotalTokens = 90_000;
        var branch = new SubAgentMessage { TotalTokens = 5_000, IterationLimit = 50, IterationsUsed = 3 };

        // Act
        var cut = Render<UsageIndicators>(parameters => parameters.Add(p => p.SubAgent, branch));

        // Assert
        var context = cut.FindAll(".usage-item")
            .Single(i => i.GetAttribute("title")!.StartsWith(SharedResource.ContextWindow));
        Assert.Contains(5_000.ToString("N0"), context.GetAttribute("title"));
        Assert.DoesNotContain(90_000.ToString("N0"), cut.Markup);
    }

    /// <summary>
    /// The branch's quota and cache hit live on the session that mirrors its history — the
    /// transport writes them into the session it streams into, and a branch streams into its own.
    /// </summary>
    [Fact]
    public void SubAgentMode_ReadsQuotaAndCacheFromItsOwnSession()
    {
        // Arrange
        var branch = new SubAgentMessage { TotalTokens = 1_000 };
        var branchSession = new ConversationSession
        {
            PromptCache = new PromptCacheHit(800, 1_000),
            UsageLimits = new ProviderUsageLimits
            {
                Limits = [new UsageLimit { Type = "request", Limit = 200, Used = 15 }]
            }
        };
        branch.AttachSession(branchSession);

        // Act
        var cut = Render<UsageIndicators>(parameters => parameters.Add(p => p.SubAgent, branch));

        // Assert
        Assert.Contains(SharedResource.UsageCachedTokens, cut.Markup);
        Assert.Contains(SharedResource.UsageLimitRequest, cut.Markup);
    }

    /// <summary>
    /// A branch without a session yet (pending, not started) must render from the SubAgentMessage
    /// alone rather than throw.
    /// </summary>
    [Fact]
    public void SubAgentMode_WithoutSession_RendersWithoutQuota()
    {
        // Arrange
        var branch = new SubAgentMessage { TotalTokens = 1_000 };

        // Act
        var cut = Render<UsageIndicators>(parameters => parameters.Add(p => p.SubAgent, branch));

        // Assert
        Assert.Single(cut.FindAll(".usage-item"));
        Assert.DoesNotContain(SharedResource.UsageCachedTokens, cut.Markup);
    }

    /// <summary>
    /// A branch has an iteration cap and a token budget; the main chat has neither. The strip
    /// must not invent a gauge for a limit that does not exist.
    /// </summary>
    [Fact]
    public void SubAgentMode_ShowsIterationsAndBudget_NotContextWindow()
    {
        // Arrange
        var branch = new SubAgentMessage
        {
            TotalTokens = 5_000,
            TokenBudget = 10_000,
            IterationLimit = 50,
            IterationsUsed = 3
        };

        // Act
        var cut = Render<UsageIndicators>(parameters => parameters.Add(p => p.SubAgent, branch));

        // Assert
        Assert.Contains(SharedResource.MaxTokensPerSubAgent, cut.Markup);
        Assert.Contains(SharedResource.MaxIterationsPerSubAgent, cut.Markup);
        Assert.DoesNotContain(SharedResource.ContextWindow, cut.Markup);
    }

    /// <summary>
    /// The branch's own state stream drives the strip: a turn boundary bumps the counters without
    /// touching the main session, and the strip must follow.
    /// </summary>
    [Fact]
    public async Task SubAgentMode_RepaintsOnBranchStateChanged()
    {
        // Arrange
        var branch = new SubAgentMessage { TotalTokens = 1_000, IterationLimit = 50 };
        var cut = Render<UsageIndicators>(parameters => parameters.Add(p => p.SubAgent, branch));

        // Act
        branch.IterationsUsed = 7;
        await cut.InvokeAsync(branch.NotifyStateChanged);

        // Assert
        await cut.WaitForAssertionAsync(
            () => Assert.Contains("7 / 50", cut.Markup),
            TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// A branch must NOT listen to the main session: the main agent keeps streaming while
    /// branches run, and a subscription kept there would fire on every token of a strip that
    /// cannot change.
    /// </summary>
    [Fact]
    public async Task SubAgentMode_IgnoresMainSessionEvents()
    {
        // Arrange
        var branch = new SubAgentMessage { TotalTokens = 1_000 };
        var cut = Render<UsageIndicators>(parameters => parameters.Add(p => p.SubAgent, branch));
        var rendersBefore = cut.RenderCount;

        // Act - the main session moves, the branch does not
        _session.TotalTokens = 90_000;
        await cut.InvokeAsync(() => _mockChatService.Raise(
            x => x.SessionChanged += null,
            new System.ComponentModel.PropertyChangedEventArgs(nameof(ConversationSession.TotalTokens))));

        // Assert
        Assert.Equal(rendersBefore, cut.RenderCount);
        Assert.DoesNotContain(90_000.ToString("N0"), cut.Markup);
    }

    /// <summary>
    /// Two branches may report identical numbers: the strip must still repaint when it is pointed
    /// at a different owner, or it would keep showing the previous branch's data.
    /// </summary>
    [Fact]
    public void SwitchingSubAgent_RepaintsEvenWithIdenticalNumbers()
    {
        // Arrange - the two branches report EXACTLY the same numbers, so the snapshot alone
        // cannot tell them apart
        var first = new SubAgentMessage { TotalTokens = 1_000, IterationLimit = 50, IterationsUsed = 1 };
        var second = new SubAgentMessage { TotalTokens = 1_000, IterationLimit = 50, IterationsUsed = 1 };
        var cut = Render<UsageIndicators>(parameters => parameters.Add(p => p.SubAgent, first));
        var rendersBefore = cut.RenderCount;

        // Act - only the OWNER changed
        cut.Render(parameters => parameters.Add(p => p.SubAgent, second));

        // Assert
        Assert.True(cut.RenderCount > rendersBefore,
            "Pointing the strip at another branch must repaint it even when the numbers match");
    }

    /// <summary>
    /// Switching the owner back and forth must move the subscription with it: in branch mode the
    /// main session must not drive the strip, and after returning to the chat it must again.
    /// </summary>
    [Fact]
    public async Task SwitchingOwner_MovesTheSessionSubscription()
    {
        // Arrange - start in chat mode
        var branch = new SubAgentMessage { TotalTokens = 1_000 };
        var cut = Render<UsageIndicators>();

        // Act - point it at a branch
        cut.Render(parameters => parameters.Add(p => p.SubAgent, branch));
        var rendersInBranchMode = cut.RenderCount;

        _session.TotalTokens = 90_000;
        await cut.InvokeAsync(() => _mockChatService.Raise(
            x => x.SessionChanged += null,
            new System.ComponentModel.PropertyChangedEventArgs(nameof(ConversationSession.TotalTokens))));

        // Assert - the main session is ignored while the strip reports on a branch
        Assert.Equal(rendersInBranchMode, cut.RenderCount);

        // Act - back to the chat
        cut.Render(parameters => parameters.Add(p => p.SubAgent, (SubAgentMessage?)null));
        var rendersInChatMode = cut.RenderCount;

        _session.TotalTokens = 95_000;
        await cut.InvokeAsync(() => _mockChatService.Raise(
            x => x.SessionChanged += null,
            new System.ComponentModel.PropertyChangedEventArgs(nameof(ConversationSession.TotalTokens))));

        // Assert - the subscription is back. The render may arrive through the trailing throttle,
        // so it is awaited rather than asserted on the spot.
        await cut.WaitForAssertionAsync(
            () => Assert.True(cut.RenderCount > rendersInChatMode,
                "Returning to the chat must re-subscribe to the main session"),
            TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// Dispose must drop ALL three subscriptions: a branch that keeps notifying a dead strip would
    /// queue a StateHasChanged on a disposed component.
    /// </summary>
    [Fact]
    public void Dispose_UnsubscribesFromBranchStateChanged()
    {
        // Arrange
        var branch = new SubAgentMessage { TotalTokens = 1_000 };
        var cut = Render<UsageIndicators>(parameters => parameters.Add(p => p.SubAgent, branch));

        // Act & Assert - notifying after dispose must not throw
        cut.Dispose();
        var exception = Record.Exception(branch.NotifyStateChanged);
        Assert.Null(exception);
    }

    #endregion

    #region Rendering Tests

    [Fact]
    public void ShouldRenderContainer_AndContextWindowItem()
    {
        // Act
        var cut = Render<UsageIndicators>();

        // Assert
        Assert.NotNull(cut.Find(".usage-indicators"));
        var items = cut.FindAll(".usage-item");
        Assert.Single(items);
        Assert.Contains(SharedResource.ContextWindow, items[0].GetAttribute("title"));
    }

    [Fact]
    public void ShouldNotRenderCompressionItem_WhenTokensToCompressIsZero()
    {
        // Arrange
        _profile.TokensToCompress = 0;

        // Act
        var cut = Render<UsageIndicators>();

        // Assert
        Assert.DoesNotContain(SharedResource.CompressionTokenThreshold, cut.Markup);
        Assert.Single(cut.FindAll(".usage-item"));
    }

    [Fact]
    public void ShouldRenderCompressionItem_WhenTokensToCompressIsPositive()
    {
        // Arrange
        _profile.TokensToCompress = 10_000;

        // Act
        var cut = Render<UsageIndicators>();

        // Assert
        Assert.Contains(SharedResource.CompressionTokenThreshold, cut.Markup);
        Assert.Equal(2, cut.FindAll(".usage-item").Count);
    }

    [Fact]
    public void ShouldRenderTokenCounts_InTooltip()
    {
        // Arrange
        _session.TotalTokens = 25_000;
        _profile.ContextWindow = 100_000;

        // Act
        var cut = Render<UsageIndicators>();

        // Assert - the numbers moved from a label into the tooltip
        var item = cut.FindAll(".usage-item").Last();
        var title = item.GetAttribute("title");
        Assert.Contains(25_000.ToString("N0"), title);
        Assert.Contains(100_000.ToString("N0"), title);
        Assert.Contains("25%", title);
    }

    [Fact]
    public void ShouldShowZeroTokens_WhenSessionHasNoUsage()
    {
        // Arrange
        _session.TotalTokens = 0;

        // Act
        var cut = Render<UsageIndicators>();

        // Assert
        var title = cut.FindAll(".usage-item").Last().GetAttribute("title");
        Assert.Contains($"0 / {100_000.ToString("N0")}", title);
        Assert.Contains("(0%)", title);
    }

    [Fact]
    public void ShouldRenderIcon_ForEachItem()
    {
        // Arrange
        _profile.TokensToCompress = 10_000;

        // Act
        var cut = Render<UsageIndicators>();

        // Assert - every item carries its icon; the gauge alone would be unreadable
        Assert.Equal(2, cut.FindAll(".usage-item i").Count);
    }

    #endregion

    #region Circular Gauge Tests

    [Fact]
    public void Gauge_ReflectsRatio()
    {
        // Arrange
        _session.TotalTokens = 50_000;
        _profile.ContextWindow = 100_000;

        // Act
        var cut = Render<UsageIndicators>();

        // Assert
        var gauge = cut.FindComponent<RadzenProgressBarCircular>();
        Assert.Equal(50, gauge.Instance.Value);
    }

    [Fact]
    public void Gauge_IsCappedAt100Percent()
    {
        // Arrange
        _session.TotalTokens = 150_000;
        _profile.ContextWindow = 100_000;

        // Act
        var cut = Render<UsageIndicators>();

        // Assert
        var gauge = cut.FindComponent<RadzenProgressBarCircular>();
        Assert.Equal(100, gauge.Instance.Value);
    }

    [Fact]
    public void CompressionGauge_ReflectsRatio()
    {
        // Arrange
        _profile.TokensToCompress = 20_000;
        _session.TotalTokens = 5_000;
        _profile.ContextWindow = 100_000;

        // Act
        var cut = Render<UsageIndicators>();

        // Assert - first item is compression
        var gauges = cut.FindComponents<RadzenProgressBarCircular>();
        Assert.Equal(2, gauges.Count);
        Assert.Equal(25, gauges[0].Instance.Value);
        Assert.Equal(5, gauges[1].Instance.Value);
    }

    [Fact]
    public void Gauge_IsWarningColoured_Above60Percent()
    {
        // Arrange
        _session.TotalTokens = 70_000;
        _profile.ContextWindow = 100_000;

        // Act
        var cut = Render<UsageIndicators>();

        // Assert
        Assert.Equal(ProgressBarStyle.Warning, cut.FindComponent<RadzenProgressBarCircular>().Instance.ProgressBarStyle);
    }

    [Fact]
    public void Gauge_IsDangerColoured_Above85Percent()
    {
        // Arrange
        _session.TotalTokens = 90_000;
        _profile.ContextWindow = 100_000;

        // Act
        var cut = Render<UsageIndicators>();

        // Assert
        Assert.Equal(ProgressBarStyle.Danger, cut.FindComponent<RadzenProgressBarCircular>().Instance.ProgressBarStyle);
    }

    [Fact]
    public void Gauge_IsPrimary_AtOrBelow60Percent()
    {
        // Arrange
        _session.TotalTokens = 60_000;
        _profile.ContextWindow = 100_000;

        // Act
        var cut = Render<UsageIndicators>();

        // Assert - the threshold is strict, so the boundary stays neutral
        Assert.Equal(ProgressBarStyle.Primary, cut.FindComponent<RadzenProgressBarCircular>().Instance.ProgressBarStyle);
    }

    #endregion

    #region Provider Data Tests

    [Fact]
    public void ShouldRenderCachedTokens_WhenTheSessionAccumulatedSome()
    {
        // Arrange
        _session.PromptCache = new PromptCacheHit(89_088, 89_595);

        // Act
        var cut = Render<UsageIndicators>();

        // Assert
        var cached = cut.FindAll(".usage-item")
            .Single(i => i.GetAttribute("title")!.Contains(SharedResource.UsageCachedTokens));
        Assert.Contains("99%", cached.GetAttribute("title"));
    }

    [Fact]
    public void ShouldNotRenderCachedTokens_WhenNoResponseReportedThem()
    {
        // Act
        var cut = Render<UsageIndicators>();

        // Assert
        Assert.DoesNotContain(SharedResource.UsageCachedTokens, cut.Markup);
    }

    [Fact]
    public void ShouldRenderProviderLimits_WithDynamicNames()
    {
        // Arrange
        _session.UsageLimits = new ProviderUsageLimits
        {
            Limits =
            [
                new UsageLimit { Type = "completionToken", Limit = 150_000, Used = 124_190 },
                new UsageLimit { Type = "request", Limit = 200, Used = 15 }
            ]
        };

        // Act
        var cut = Render<UsageIndicators>();

        // Assert
        Assert.Contains(SharedResource.UsageLimitCompletionToken, cut.Markup);
        Assert.Contains(SharedResource.UsageLimitRequest, cut.Markup);
        // context window + 2 limits
        Assert.Equal(3, cut.FindAll(".usage-item").Count);
    }

    [Fact]
    public void ShouldRenderRateLimitHeaders_WhenNoChunkLimitsArrived()
    {
        // Arrange
        _session.UsageLimits = new ProviderUsageLimits { RateLimitLimit = 200, RateLimitRemaining = 185 };

        // Act
        var cut = Render<UsageIndicators>();

        // Assert
        var rateLimit = cut.FindAll(".usage-item")
            .Single(i => i.GetAttribute("title")!.Contains(SharedResource.UsageLimitRateLimit));
        Assert.Contains("15 / 200", rateLimit.GetAttribute("title"));
    }

    [Fact]
    public void ShouldRenderToolCalls_WithoutGauge()
    {
        // Arrange
        var message = VisualChatMessage.CreateUser("hi");
        message.ToolCalls =
        [
            new ToolCall { Id = "1", Function = new ToolCallFunction { Name = "read_files" } },
            new ToolCall { Id = "2", Function = new ToolCallFunction { Name = "grep" } }
        ];
        _session.AddMessage(message);

        // Act
        var cut = Render<UsageIndicators>();

        // Assert - the counter has no denominator, so no gauge is drawn for it
        var item = cut.FindAll(".usage-item").Single(i => i.GetAttribute("title")!.StartsWith(SharedResource.ToolCalls));
        Assert.Equal(2.ToString(CultureInfo.CurrentCulture), item.TextContent.Trim());
        Assert.Empty(item.QuerySelectorAll(".rz-progressbar-circular"));
    }

    #endregion

    #region Render gate Tests

    /// <summary>
    /// The header re-renders on EVERY streamed delta (<c>TotalTokens</c> raises
    /// <c>PropertyChanged</c> per token), so a delta that changes nothing the strip shows must
    /// not rebuild it: the strip allocates a list, formats N tooltips and makes Radzen recompute
    /// N SVGs.
    /// </summary>
    [Fact]
    public async Task UnchangedState_DoesNotRebuildTheStrip()
    {
        // Arrange
        _session.TotalTokens = 10_000;
        var cut = Render<UsageIndicators>();
        var rendersBefore = cut.RenderCount;

        // Act - a session event that carries no change of the displayed numbers
        await cut.InvokeAsync(() => _mockChatService.Raise(
            x => x.SessionChanged += null,
            new System.ComponentModel.PropertyChangedEventArgs(nameof(ConversationSession.Mode))));

        // Assert - the strip was not rebuilt: no render happened at all
        Assert.Equal(rendersBefore, cut.RenderCount);
    }

    /// <summary>
    /// The tool-call counter is cached by <c>Revision</c>, which is a PER-INSTANCE counter: a
    /// session loaded from a file starts at 0 again. Without the session reference in the key,
    /// switching from a session with no tool calls to a loaded one with two would answer 0.
    /// </summary>
    [Fact]
    public async Task SwitchingSession_RecountsToolCalls()
    {
        // Arrange - the first session has no tool calls at all
        var cut = Render<UsageIndicators>();
        Assert.DoesNotContain(SharedResource.ToolCalls, cut.Markup);

        // Act - a DIFFERENT session instance, whose Revision also starts at 0
        var loaded = new ConversationSession { TotalTokens = 0 };
        var message = VisualChatMessage.CreateUser("hi");
        message.ToolCalls =
        [
            new ToolCall { Id = "1", Function = new ToolCallFunction { Name = "read_files" } },
            new ToolCall { Id = "2", Function = new ToolCallFunction { Name = "grep" } }
        ];
        loaded.AddMessage(message);
        _mockChatService.Setup(x => x.Session).Returns(loaded);

        await cut.InvokeAsync(() => _mockChatService.Raise(
            x => x.SessionChanged += null,
            new System.ComponentModel.PropertyChangedEventArgs(nameof(ConversationSession))));

        // Assert
        var item = cut.FindAll(".usage-item")
            .Single(i => i.GetAttribute("title")!.StartsWith(SharedResource.ToolCalls));
        Assert.Equal(2.ToString(CultureInfo.CurrentCulture), item.TextContent.Trim());
    }

    /// <summary>
    /// Nothing to show means nothing to occupy: an empty strip still carries <c>flex: 1</c> and
    /// a margin, which would push the header actions aside for no reason.
    /// </summary>
    [Fact]
    public void ShouldRenderNothing_WhenThereIsNothingToShow()
    {
        // Arrange - no context window, no compression threshold, no provider data
        _profile.ContextWindow = 0;
        _profile.TokensToCompress = 0;

        // Act
        var cut = Render<UsageIndicators>();

        // Assert
        Assert.Empty(cut.FindAll(".usage-indicators"));
    }

    /// <summary>
    /// <c>CaptureUnmatchedValues</c> stores the attribute name as written in the markup, so
    /// <c>Class=</c> and <c>class=</c> are different keys — and the caller's class must survive
    /// either way (it is what hides the strip on a narrow window).
    /// </summary>
    [Fact]
    public void PassesCallerClassThrough_RegardlessOfCasing()
    {
        var cut = Render<UsageIndicators>(parameters => parameters
            .AddUnmatched("Class", "hide-350"));

        Assert.Contains("hide-350", cut.Find(".usage-indicators").ClassList);
    }

    #endregion

    /// <summary>
    /// The path the gate was built for: a change that lands INSIDE the throttle window must still
    /// reach the screen through the trailing render. This is why the strip is rebuilt in
    /// <c>OnRendered</c> and not in <c>HasChanges</c> — a rebuild there would be lost on the
    /// deferred path, where the base class returns true without asking <c>HasChanges</c> again.
    /// </summary>
    [Fact]
    public async Task ChangeInsideThrottleWindow_IsDeliveredByTrailingRender()
    {
        // Arrange - the first render burns the "first render" slot, the second one the window
        _session.TotalTokens = 1_000;
        var cut = Render<UsageIndicators>();

        await cut.InvokeAsync(() => _mockChatService.Raise(
            x => x.SessionChanged += null,
            new System.ComponentModel.PropertyChangedEventArgs(nameof(ConversationSession.TotalTokens))));
        Assert.Contains(1_000.ToString("N0"), cut.Markup);

        // Act - a burst of deltas, each inside the 500 ms window
        for (var tokens = 2_000; tokens <= 6_000; tokens += 1_000)
        {
            _session.TotalTokens = tokens;
            await cut.InvokeAsync(() => _mockChatService.Raise(
                x => x.SessionChanged += null,
                new System.ComponentModel.PropertyChangedEventArgs(nameof(ConversationSession.TotalTokens))));
        }

        // Assert - the LAST value arrives once the window passes
        await cut.WaitForAssertionAsync(
            () => Assert.Contains(6_000.ToString("N0"), cut.Markup),
            TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// A provider quota arriving is a change of what the strip shows, even though no message and
    /// no token counter moved.
    /// </summary>
    [Fact]
    public async Task UsageLimitsChange_TriggersRender()
    {
        // Arrange
        var cut = Render<UsageIndicators>();
        Assert.DoesNotContain(SharedResource.UsageLimitRequest, cut.Markup);

        // Act
        _session.UsageLimits = new ProviderUsageLimits
        {
            Limits = [new UsageLimit { Type = "request", Limit = 200, Used = 15 }]
        };
        await cut.InvokeAsync(() => _mockChatService.Raise(
            x => x.SessionChanged += null,
            new System.ComponentModel.PropertyChangedEventArgs(nameof(ConversationSession.UsageLimits))));

        // Assert
        Assert.Contains(SharedResource.UsageLimitRequest, cut.Markup);
    }

    /// <summary>
    /// A provider that STOPPED reporting limits must not leave the previous response's gauges on
    /// screen: the quota is a per-response fact, so the mapper clears it and the strip must drop
    /// the indicators.
    /// </summary>
    [Fact]
    public async Task UsageLimitsCleared_RemovesTheIndicators()
    {
        // Arrange - a session that already shows a quota
        _session.UsageLimits = new ProviderUsageLimits
        {
            Limits = [new UsageLimit { Type = "request", Limit = 200, Used = 15 }]
        };
        var cut = Render<UsageIndicators>();
        Assert.Contains(SharedResource.UsageLimitRequest, cut.Markup);

        // Act - the next response reported no quota at all
        _session.UsageLimits = null;
        await cut.InvokeAsync(() => _mockChatService.Raise(
            x => x.SessionChanged += null,
            new System.ComponentModel.PropertyChangedEventArgs(nameof(ConversationSession.UsageLimits))));

        // Assert
        Assert.DoesNotContain(SharedResource.UsageLimitRequest, cut.Markup);
        Assert.Single(cut.FindAll(".usage-item"));
    }

    #region Event Subscription Tests

    [Fact]
    public async Task SessionChangedEvent_TriggersRerender()
    {
        // Arrange
        var cut = Render<UsageIndicators>();
        _session.TotalTokens = 10_000;

        // Act - raise session changed (TotalTokens uses SetIfChanged which raises PropertyChanged on session,
        // but the component subscribes to IChatService.SessionChanged)
        await cut.InvokeAsync(() => _mockChatService.Raise(
            x => x.SessionChanged += null,
            new System.ComponentModel.PropertyChangedEventArgs(nameof(ConversationSession.TotalTokens))));

        // Assert - markup reflects updated tokens without errors
        Assert.Contains(10_000.ToString("N0"), cut.Markup);
    }

    [Fact]
    public async Task ProfilePropertyChangedEvent_TriggersRerender()
    {
        // Arrange
        var cut = Render<UsageIndicators>();
        _profile.ContextWindow = 200_000;

        // Act
        await cut.InvokeAsync(() => _mockProfileManager.Raise(
            x => x.PropertyChanged += null,
            new System.ComponentModel.PropertyChangedEventArgs(nameof(ConnectionProfile.ContextWindow))));

        // Assert
        Assert.Contains(200_000.ToString("N0"), cut.Markup);
    }

    [Fact]
    public void Dispose_DoesNotThrow_AndUnsubscribes()
    {
        // Arrange
        var cut = Render<UsageIndicators>();

        // Act & Assert - raising events after dispose should not throw
        cut.Dispose();
        var exception = Record.Exception(() => _mockChatService.Raise(
            x => x.SessionChanged += null,
            new System.ComponentModel.PropertyChangedEventArgs(nameof(ConversationSession.TotalTokens))));
        Assert.Null(exception);
    }

    #endregion
}
