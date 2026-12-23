namespace UIBlazor.Services.Models;

/// <summary>
/// Prompt-cache hit ACCUMULATED over the session: the sum of
/// <c>prompt_tokens_details.cached_tokens</c> against the sum of the prompts they were measured on.
/// <para>
/// An accumulator, not a snapshot of the last response. A single response's number is a few tens of
/// thousands of tokens and changes on every turn, so the indicator used to jump (and blink out when
/// a turn reported no <c>cached_tokens</c> at all). The session total answers the question the user
/// actually asks — "how much of what I paid for was served from cache" — and only grows.
/// </para>
/// <para>
/// A response that reports usage WITHOUT <c>cached_tokens</c> contributes NOTHING (neither
/// numerator nor denominator): the share stays "of the prompts that reported cache info", so a
/// provider that stopped reporting cannot drag the percentage down with prompts it never measured.
/// </para>
/// <para>
/// <see cref="long"/> because the sum is unbounded: a long agent run at 90k cached tokens per turn
/// passes <see cref="int.MaxValue"/> after ~24 000 turns, and a wrapped negative would draw an
/// empty gauge.
/// </para>
/// </summary>
public sealed record PromptCacheHit(long CachedTokens, long PromptTokens)
{
    /// <summary>Share of the prompt served from the cache, 0..100.</summary>
    /// <remarks>
    /// Делегирует <see cref="UsageLimit.PercentOf"/>: формула доли живёт в одном месте, иначе
    /// отрицательный <c>cached_tokens</c> от релея дал бы отрицательный процент.
    /// </remarks>
    public int Percent => UsageLimit.PercentOf(CachedTokens, PromptTokens);

    /// <summary>
    /// Adds ONE response's report to the accumulator and returns the new value (the record is
    /// immutable, so the caller assigns the result).
    /// <para>
    /// A non-positive <paramref name="cachedTokens"/> is ignored rather than subtracted: a relay
    /// sending a negative count is noise, and subtracting it would shrink a total that only ever
    /// grew. Both sums saturate at <see cref="long.MaxValue"/> instead of wrapping — an overflowed
    /// total would come back as a negative and blank the gauge.
    /// </para>
    /// </summary>
    public PromptCacheHit Accumulate(long cachedTokens, long promptTokens)
        => new(
            SaturatingAdd(CachedTokens, cachedTokens),
            SaturatingAdd(PromptTokens, promptTokens));

    private static long SaturatingAdd(long total, long delta)
    {
        var baseline = Math.Max(0, total);
        if (delta <= 0)
            return baseline;

        return baseline > long.MaxValue - delta ? long.MaxValue : baseline + delta;
    }
}
