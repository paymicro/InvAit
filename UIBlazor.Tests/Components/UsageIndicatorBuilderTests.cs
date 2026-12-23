namespace UIBlazor.Tests.Components;

/// <summary>
/// Tests for <see cref="UsageIndicatorBuilder"/>: the thresholds, the dynamic naming of provider
/// limits and the priority between the two quota channels. Pure logic, no browser.
/// </summary>
public class UsageIndicatorBuilderTests
{
    private static IReadOnlyList<UsageIndicator> Build(
        int totalTokens = 0,
        int tokensToCompress = 0,
        int contextWindow = 100_000,
        ProviderUsageLimits? limits = null,
        PromptCacheHit? cache = null,
        int toolCalls = 0,
        int tokenBudget = 0,
        int iterationsUsed = 0,
        int iterationLimit = 0)
        => UsageIndicatorBuilder.Build(new UsageSnapshot(
            totalTokens,
            tokensToCompress,
            contextWindow,
            limits,
            cache,
            toolCalls,
            tokenBudget,
            iterationsUsed,
            iterationLimit));

    #region Thresholds

    [Theory]
    [InlineData(0, ProgressBarStyle.Primary)]
    [InlineData(60, ProgressBarStyle.Primary)]
    [InlineData(61, ProgressBarStyle.Warning)]
    [InlineData(85, ProgressBarStyle.Warning)]
    [InlineData(86, ProgressBarStyle.Danger)]
    [InlineData(100, ProgressBarStyle.Danger)]
    public void StyleFor_FollowsThresholds(int percent, ProgressBarStyle expected)
    {
        Assert.Equal(expected, UsageIndicatorBuilder.StyleFor(percent));
    }

    // The thresholds are strict (>): 60% is still neutral and 85% is still warning, so a value
    // sitting on the boundary does not change colour when it moves by one token. Pinned by the
    // 60 / 61 and 85 / 86 rows above.

    #endregion

    #region Context and compression

    [Fact]
    public void Build_OmitsCompressionItem_WhenThresholdIsZero()
    {
        var items = Build(totalTokens: 5_000, tokensToCompress: 0);

        Assert.Single(items);
        Assert.Contains(SharedResource.ContextWindow, items[0].Tooltip);
    }

    [Fact]
    public void Build_OmitsContextItem_WhenWindowIsZero()
    {
        var items = Build(totalTokens: 5_000, contextWindow: 0);

        Assert.Empty(items);
    }

    [Fact]
    public void Build_CapsPercentAt100()
    {
        var items = Build(totalTokens: 150_000, contextWindow: 100_000);

        Assert.Equal(100, items[0].Percent);
    }

    [Fact]
    public void Build_TooltipCarriesNameNumbersAndPercent()
    {
        var items = Build(totalTokens: 25_000, contextWindow: 100_000);

        Assert.Contains(SharedResource.ContextWindow, items[0].Tooltip);
        Assert.Contains(25_000.ToString("N0"), items[0].Tooltip);
        Assert.Contains(100_000.ToString("N0"), items[0].Tooltip);
        Assert.Contains("(25%)", items[0].Tooltip);
    }

    #endregion

    #region Cached tokens

    [Fact]
    public void Build_AddsCachedItem_WhenReported()
    {
        var items = Build(cache: new PromptCacheHit(89_088, 89_595));

        var cached = items.Single(i => i.Tooltip.Contains(SharedResource.UsageCachedTokens));
        Assert.Equal(99, cached.Percent);
        Assert.True(cached.ShowCircle);
    }

    /// <summary>
    /// A cache hit is GOOD news: the thresholds answer "how close to the limit", which is the
    /// wrong question here. A 99% hit must not paint the gauge Danger.
    /// </summary>
    [Theory]
    [InlineData(99)]
    [InlineData(70)]
    public void Build_DoesNotColourCachedItemByThresholds(int cachedTokens)
    {
        var items = Build(cache: new PromptCacheHit(cachedTokens, 100));

        var cached = items.Single(i => i.Tooltip.Contains(SharedResource.UsageCachedTokens));
        Assert.Equal(ProgressBarStyle.Primary, cached.Style);
    }

    [Fact]
    public void Build_ClampsNegativeUsedToZero()
    {
        // A relay may report a negative used; the gauge must not receive a negative value.
        var items = Build(limits: new ProviderUsageLimits
        {
            Limits = [new UsageLimit { Type = "request", Limit = 200, Used = -50 }]
        });

        var limit = items.Single(i => i.Tooltip.StartsWith(SharedResource.UsageLimitRequest));
        Assert.Equal(0, limit.Percent);
    }

    [Fact]
    public void Build_GivesEveryIndicatorItsOwnKey()
    {
        // The component renders the strip with @key: two indicators sharing a key make Blazor
        // throw, and a key derived from the tooltip would change on every render.
        var items = Build(
            totalTokens: 5_000,
            tokensToCompress: 10_000,
            contextWindow: 100_000,
            limits: new ProviderUsageLimits
            {
                Limits =
                [
                    new UsageLimit { Type = "request", Limit = 200, Used = 15 },
                    new UsageLimit { Type = "request", Limit = 100, Used = 5 }
                ]
            },
            cache: new PromptCacheHit(10, 100),
            toolCalls: 3);

        Assert.Equal(items.Count, items.Select(i => i.Key).Distinct().Count());
        Assert.All(items, i => Assert.False(string.IsNullOrWhiteSpace(i.Key)));
    }

    /// <summary>
    /// The key must be stable across renders: it may not carry the numbers, or the diff would
    /// rebuild every gauge on every token.
    /// </summary>
    [Fact]
    public void Build_KeepsKeysStable_WhenNumbersChange()
    {
        var before = Build(totalTokens: 1_000, contextWindow: 100_000);
        var after = Build(totalTokens: 90_000, contextWindow: 100_000);

        Assert.Equal(before[0].Key, after[0].Key);
    }

    [Fact]
    public void Build_OmitsCachedItem_WhenCachedTokensIsZero()
    {
        // A provider that reports 0 cached tokens says "the cache did not help"; an indicator
        // reading 0% would be indistinguishable from "the provider does not report it at all".
        var items = Build(cache: new PromptCacheHit(0, 1_000));

        Assert.DoesNotContain(items, i => i.Tooltip.Contains(SharedResource.UsageCachedTokens));
    }

    [Fact]
    public void Build_OmitsCachedItem_WhenNoResponseReportedIt()
    {
        var items = Build();

        Assert.DoesNotContain(items, i => i.Tooltip.Contains(SharedResource.UsageCachedTokens));
    }

    [Fact]
    public void PromptCacheHit_PercentIsZero_WhenPromptIsZero()
    {
        Assert.Equal(0, new PromptCacheHit(10, 0).Percent);
    }

    [Theory]
    [InlineData(0, 100, 0)]
    [InlineData(50, 100, 50)]
    [InlineData(100, 100, 100)]
    [InlineData(500, 100, 100)]
    [InlineData(-10, 100, 0)]
    [InlineData(10, 0, 0)]
    [InlineData(10, -5, 0)]
    public void PercentOf_ClampsToZeroHundred(long used, long limit, int expected)
    {
        Assert.Equal(expected, UsageLimit.PercentOf(used, limit));
    }

    /// <summary>
    /// A limit above ~21 million tokens overflows <c>used * 100</c> in int — and that is exactly
    /// the size where the indicator matters.
    /// </summary>
    [Fact]
    public void PercentOf_DoesNotOverflowOnHugeLimits()
    {
        Assert.Equal(50, UsageLimit.PercentOf(15_000_000, 30_000_000));
    }

    #endregion

    #region Provider limits

    [Fact]
    public void Build_NamesLimitsDynamically_ByType()
    {
        var items = Build(limits: new ProviderUsageLimits
        {
            Limits =
            [
                new UsageLimit { Type = "completionToken", Limit = 150_000, Used = 124_190 },
                new UsageLimit { Type = "promptToken", Limit = 15_000_000, Used = 1_352_891 },
                new UsageLimit { Type = "request", Limit = 200, Used = 15 }
            ]
        });

        Assert.Contains(items, i => i.Tooltip.StartsWith(SharedResource.UsageLimitCompletionToken));
        Assert.Contains(items, i => i.Tooltip.StartsWith(SharedResource.UsageLimitPromptToken));
        Assert.Contains(items, i => i.Tooltip.StartsWith(SharedResource.UsageLimitRequest));
    }

    [Fact]
    public void Build_ShowsUnknownLimitTypeVerbatim()
    {
        // The provider names its own quotas; translating an unknown type would hide WHICH quota
        // is nearly exhausted.
        var items = Build(limits: new ProviderUsageLimits
        {
            Limits = [new UsageLimit { Type = "imageGeneration", Limit = 100, Used = 10 }]
        });

        Assert.Contains(items, i => i.Tooltip.StartsWith("imageGeneration"));
    }

    [Fact]
    public void Build_SkipsLimitWithoutDenominator()
    {
        var items = Build(limits: new ProviderUsageLimits
        {
            Limits = [new UsageLimit { Type = "request", Limit = 0, Used = 5 }]
        });

        Assert.DoesNotContain(items, i => i.Tooltip.Contains(SharedResource.UsageLimitRequest));
    }

    [Fact]
    public void Build_ColoursLimitByItsOwnPercent()
    {
        var items = Build(limits: new ProviderUsageLimits
        {
            Limits = [new UsageLimit { Type = "completionToken", Limit = 100, Used = 90 }]
        });

        var limit = items.Single(i => i.Tooltip.StartsWith(SharedResource.UsageLimitCompletionToken));
        Assert.Equal(ProgressBarStyle.Danger, limit.Style);
    }

    [Fact]
    public void Build_UsesRateLimitHeaders_WhenNoChunkLimitsArrived()
    {
        var items = Build(limits: new ProviderUsageLimits { RateLimitLimit = 200, RateLimitRemaining = 185 });

        var rateLimit = items.Single(i => i.Tooltip.StartsWith(SharedResource.UsageLimitRateLimit));
        Assert.Contains("15 / 200", rateLimit.Tooltip);
        Assert.Equal(7, rateLimit.Percent);
    }

    [Fact]
    public void Build_PrefersChunkLimits_OverRateLimitHeaders()
    {
        // Both describe the same quota; two gauges for one number would disagree the moment one
        // of them lags.
        var items = Build(limits: new ProviderUsageLimits
        {
            Limits = [new UsageLimit { Type = "request", Limit = 200, Used = 15 }],
            RateLimitLimit = 200,
            RateLimitRemaining = 185
        });

        Assert.DoesNotContain(items, i => i.Tooltip.StartsWith(SharedResource.UsageLimitRateLimit));
        Assert.Contains(items, i => i.Tooltip.StartsWith(SharedResource.UsageLimitRequest));
    }

    [Fact]
    public void Build_OmitsRateLimitHeaders_WhenLimitHeaderIsMissing()
    {
        // remaining alone gives no share: without the limit there is nothing to draw.
        var items = Build(limits: new ProviderUsageLimits { RateLimitRemaining = 185 });

        Assert.DoesNotContain(items, i => i.Tooltip.StartsWith(SharedResource.UsageLimitRateLimit));
    }

    /// <summary>
    /// A provider that sent <c>limits</c> with an unusable entry (limit 0) AND valid headers must
    /// still get an indicator: the header fallback is what the user sees instead of nothing.
    /// </summary>
    [Fact]
    public void Build_FallsBackToHeaders_WhenAllChunkLimitsAreUnusable()
    {
        var items = Build(limits: new ProviderUsageLimits
        {
            Limits = [new UsageLimit { Type = "request", Limit = 0, Used = 5 }],
            RateLimitLimit = 200,
            RateLimitRemaining = 185
        });

        Assert.Contains(items, i => i.Tooltip.StartsWith(SharedResource.UsageLimitRateLimit));
    }

    [Fact]
    public void Build_NamesRateLimitType()
    {
        var items = Build(limits: new ProviderUsageLimits
        {
            Limits = [new UsageLimit { Type = "rateLimit", Limit = 100, Used = 10 }]
        });

        Assert.Contains(items, i => i.Tooltip.StartsWith(SharedResource.UsageLimitRateLimit));
    }

    [Fact]
    public void Build_EveryLimitCarriesAnIcon()
    {
        var items = Build(limits: new ProviderUsageLimits
        {
            Limits =
            [
                new UsageLimit { Type = "completionToken", Limit = 100, Used = 1 },
                new UsageLimit { Type = "promptToken", Limit = 100, Used = 1 },
                new UsageLimit { Type = "request", Limit = 100, Used = 1 },
                new UsageLimit { Type = "somethingElse", Limit = 100, Used = 1 }
            ]
        });

        Assert.All(items, i => Assert.StartsWith("fa-solid fa-", i.Icon));
        // An unknown type falls back to the generic gauge icon rather than an empty class.
        Assert.Equal("fa-solid fa-gauge-high", items.Single(i => i.Tooltip.StartsWith("somethingElse")).Icon);
    }

    /// <summary>
    /// <c>allowed: false</c> means the provider already refuses this kind of request — the gauge
    /// must say so even when the used share is well below the danger threshold.
    /// </summary>
    [Fact]
    public void Build_MarksNotAllowedLimitAsDanger()
    {
        var items = Build(limits: new ProviderUsageLimits
        {
            Limits = [new UsageLimit { Type = "request", Limit = 200, Used = 15, Allowed = false }]
        });

        var limit = items.Single(i => i.Tooltip.StartsWith(SharedResource.UsageLimitRequest));
        Assert.Equal(ProgressBarStyle.Danger, limit.Style);
        Assert.Contains(SharedResource.UsageLimitNotAllowed, limit.Tooltip);
    }

    [Fact]
    public void Build_ClampsPercent_WhenUsedExceedsLimit()
    {
        var items = Build(limits: new ProviderUsageLimits
        {
            Limits = [new UsageLimit { Type = "request", Limit = 200, Used = 500 }]
        });

        Assert.Equal(100, items.Single(i => i.Tooltip.StartsWith(SharedResource.UsageLimitRequest)).Percent);
    }

    [Fact]
    public void Build_ClampsCachedPercent_WhenCachedExceedsPrompt()
    {
        var items = Build(cache: new PromptCacheHit(500, 200));

        Assert.Equal(100, items.Single(i => i.Tooltip.StartsWith(SharedResource.UsageCachedTokens)).Percent);
    }

    [Fact]
    public void Build_OmitsCachedItem_WhenPromptDenominatorIsZero()
    {
        // Without a prompt there is no share to draw: the tooltip would read "X / 0 (0%)".
        var items = Build(cache: new PromptCacheHit(100, 0));

        Assert.DoesNotContain(items, i => i.Tooltip.StartsWith(SharedResource.UsageCachedTokens));
    }

    #endregion

    #region Sub-agent limits

    /// <summary>
    /// A branch with a token budget reports the budget, NOT the profile's context window: the
    /// same numerator against a tighter denominator, and two gauges for one number would disagree
    /// the moment one of them lagged.
    /// </summary>
    [Fact]
    public void Build_ReplacesContextWindowWithTokenBudget()
    {
        var items = Build(totalTokens: 5_000, contextWindow: 100_000, tokenBudget: 10_000);

        Assert.DoesNotContain(items, i => i.Tooltip.StartsWith(SharedResource.ContextWindow));
        var budget = items.Single(i => i.Tooltip.StartsWith(SharedResource.MaxTokensPerSubAgent));
        Assert.Equal(50, budget.Percent);
    }

    [Fact]
    public void Build_FallsBackToContextWindow_WhenNoBudget()
    {
        var items = Build(totalTokens: 5_000, contextWindow: 100_000, tokenBudget: 0);

        Assert.Contains(items, i => i.Tooltip.StartsWith(SharedResource.ContextWindow));
        Assert.DoesNotContain(items, i => i.Tooltip.StartsWith(SharedResource.MaxTokensPerSubAgent));
    }

    [Fact]
    public void Build_AddsIterationGauge_WhenLimitIsSet()
    {
        var items = Build(iterationsUsed: 3, iterationLimit: 50);

        var iterations = items.Single(i => i.Tooltip.StartsWith(SharedResource.MaxIterationsPerSubAgent));
        Assert.Equal(6, iterations.Percent);
        Assert.True(iterations.ShowCircle);
    }

    /// <summary>
    /// 0 means unlimited, exactly like in <c>ConnectionProfile</c>: "3/0" would read as a limit
    /// that is already blown, and the main chat has no iteration cap at all.
    /// </summary>
    [Fact]
    public void Build_OmitsIterationGauge_WhenLimitIsZero()
    {
        var items = Build(iterationsUsed: 3, iterationLimit: 0);

        Assert.DoesNotContain(items, i => i.Tooltip.Contains(SharedResource.MaxIterationsPerSubAgent));
    }

    [Fact]
    public void Build_ColoursIterationGaugeByItsOwnPercent()
    {
        var items = Build(iterationsUsed: 45, iterationLimit: 50);

        Assert.Equal(ProgressBarStyle.Danger,
            items.Single(i => i.Tooltip.StartsWith(SharedResource.MaxIterationsPerSubAgent)).Style);
    }

    #endregion

    #region Tool calls

    [Fact]
    public void Build_AddsToolCallCounter_WithoutGauge()
    {
        var items = Build(toolCalls: 12);

        var counter = items.Single(i => i.Tooltip.StartsWith(SharedResource.ToolCalls));
        Assert.False(counter.ShowCircle);
        Assert.Contains("12", counter.Tooltip);
    }

    [Fact]
    public void Build_OmitsToolCallCounter_WhenNoCalls()
    {
        var items = Build(toolCalls: 0);

        Assert.DoesNotContain(items, i => i.Tooltip.StartsWith(SharedResource.ToolCalls));
    }

    #endregion

    #region Merge

    /// <summary>
    /// A report that carries ONLY headers must clear the previous <c>limits</c> list: the UI
    /// prefers the list, so keeping a stale one would hide the fresh header numbers behind a
    /// value from an earlier chunk.
    /// </summary>
    [Fact]
    public void Merge_ClearsStaleLimits_WhenNewerCarriesOnlyHeaders()
    {
        var previous = new ProviderUsageLimits
        {
            Limits = [new UsageLimit { Type = "request", Limit = 200, Used = 15 }]
        };

        var merged = ProviderUsageLimits.Merge(previous, new ProviderUsageLimits { RateLimitLimit = 200, RateLimitRemaining = 185 });

        Assert.Empty(merged!.Limits);
        Assert.Equal(200, merged.RateLimitLimit);
        Assert.Equal(185, merged.RateLimitRemaining);
    }

    /// <summary>
    /// The headers arrive ONCE, in the first update of a response, and the final chunk carries
    /// <c>limits</c> with no headers: the pair reported a moment ago must survive the merge, or
    /// the fallback channel would be lost inside the very response that reported it.
    /// </summary>
    [Fact]
    public void Merge_KeepsHeaders_WhenNewerCarriesOnlyLimits()
    {
        var previous = new ProviderUsageLimits { RateLimitLimit = 200, RateLimitRemaining = 185 };
        var newer = new ProviderUsageLimits
        {
            Limits = [new UsageLimit { Type = "request", Limit = 200, Used = 15 }]
        };

        var merged = ProviderUsageLimits.Merge(previous, newer);

        Assert.Single(merged!.Limits);
        Assert.Equal(200, merged.RateLimitLimit);
        Assert.Equal(185, merged.RateLimitRemaining);
    }

    [Fact]
    public void Merge_ReplacesLimits_WhenNewerCarriesThem()
    {
        var previous = new ProviderUsageLimits
        {
            Limits = [new UsageLimit { Type = "request", Limit = 200, Used = 15 }]
        };
        var newer = new ProviderUsageLimits
        {
            Limits = [new UsageLimit { Type = "request", Limit = 200, Used = 16 }]
        };

        var merged = ProviderUsageLimits.Merge(previous, newer);

        Assert.Equal(16, merged!.Limits[0].Used);
    }

    [Fact]
    public void Merge_ReturnsCurrent_WhenNewerIsEmpty()
    {
        var previous = new ProviderUsageLimits { RateLimitLimit = 200, RateLimitRemaining = 185 };

        Assert.Same(previous, ProviderUsageLimits.Merge(previous, new ProviderUsageLimits()));
    }

    [Fact]
    public void Merge_AcceptsNewer_WhenCurrentIsNull()
    {
        var newer = new ProviderUsageLimits { RateLimitLimit = 200 };

        Assert.Same(newer, ProviderUsageLimits.Merge(null, newer));
    }

    [Fact]
    public void Merge_ReturnsNull_WhenBothAreEmpty()
    {
        Assert.Null(ProviderUsageLimits.Merge(null, new ProviderUsageLimits()));
    }

    #endregion
}
