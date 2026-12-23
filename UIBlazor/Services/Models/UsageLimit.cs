namespace UIBlazor.Services.Models;

/// <summary>
/// One provider-reported quota: how much of a limit the account has already used.
/// <para>
/// Comes from the <c>limits</c> array of the final Chat Completions chunk — a relay-specific
/// extension, OpenAI itself does not send it. <see cref="Type"/> is the provider's own name for
/// the quota (<c>completionToken</c>, <c>promptToken</c>, <c>request</c>), which is why the UI
/// names the indicator dynamically instead of keeping a fixed list.
/// </para>
/// </summary>
public sealed class UsageLimit
{
    [JsonPropertyName("type")]
    public string Type { get; init; } = string.Empty;

    /// <summary>False when the provider already refuses requests of this kind.</summary>
    [JsonPropertyName("allowed")]
    public bool Allowed { get; init; } = true;

    [JsonPropertyName("limit")]
    public long Limit { get; init; }

    [JsonPropertyName("used")]
    public long Used { get; init; }

    /// <summary>Share of the limit consumed, 0..100. Zero when the provider sent no limit.</summary>
    [JsonIgnore]
    public int Percent => PercentOf(Used, Limit);

    /// <summary>
    /// Share of <paramref name="limit"/> consumed by <paramref name="used"/>, clamped to 0..100.
    /// <para>
    /// The ONE home of the formula: the gauge value, the tooltip percentage and
    /// <see cref="Percent"/> must agree, and a relay that reports a negative <c>used</c> would
    /// otherwise hand a negative value to the gauge. The ratio is computed in double: the two
    /// guards below already keep it inside 0..1, and <c>used * 100</c> in long would overflow on
    /// a limit a hostile relay could simply declare.
    /// </para>
    /// </summary>
    public static int PercentOf(long used, long limit)
    {
        if (limit <= 0 || used <= 0)
            return 0;

        if (used >= limit)
            return 100;

        return (int)(used * 100.0 / limit);
    }
}

/// <summary>
/// Quota state of the LAST response that reported one: the <c>limits</c> array of the final SSE
/// chunk and/or the <c>x-ratelimit-*</c> response headers.
/// <para>
/// The two channels are kept apart on purpose. A chunk that carries <c>limits</c> is the
/// provider's own structured answer and wins; the headers are a fallback for relays that send
/// only those, and the UI shows them only when no chunk-level limit arrived
/// (<see cref="UIBlazor.Components.UsageIndicatorBuilder"/>).
/// </para>
/// <para>
/// The value describes ONE response: a turn that reports no quota removes it
/// (<c>AfDeltaMapper.FinalizeLimits</c>), so a provider that stopped sending limits cannot leave
/// the previous numbers on screen forever.
/// </para>
/// </summary>
public sealed record ProviderUsageLimits
{
    /// <summary>
    /// Key under which the transport attaches this object to
    /// <c>ChatResponse.AdditionalProperties</c> / <c>ChatResponseUpdate.AdditionalProperties</c>.
    /// <para>
    /// Microsoft.Extensions.AI has no typed slot for a provider quota, so the value rides the
    /// generic additional-properties bag. One key, one owner: the transport writes it, the delta
    /// mapper reads it.
    /// </para>
    /// </summary>
    public const string AdditionalPropertiesKey = "invait.usage.limits";

    /// <summary>Structured limits of the final chunk. Empty when the provider sent none.</summary>
    public IReadOnlyList<UsageLimit> Limits { get; init; } = [];

    /// <summary><c>x-ratelimit-remaining</c> of the response, when the header was readable.</summary>
    public long? RateLimitRemaining { get; init; }

    /// <summary><c>x-ratelimit-limit</c> of the response, when the header was readable.</summary>
    public long? RateLimitLimit { get; init; }

    /// <summary>True when nothing was reported — such a value must never replace a known one.</summary>
    [JsonIgnore]
    public bool IsEmpty => Limits.Count == 0 && RateLimitRemaining is null && RateLimitLimit is null;

    /// <summary>
    /// Merges a newer report into <paramref name="current"/> (which may be null — nothing was
    /// reported yet), LAST NON-EMPTY WINS per channel: a chunk that carries <c>limits</c>
    /// replaces the previous list, a chunk that carries no limits at all keeps the previous one.
    /// <para>
    /// The merge is WITHIN one response: a chunk without limits must not blank what the same
    /// response reported a moment ago. Between responses the value does NOT survive — the mapper
    /// removes it when a turn reports no quota at all.
    /// </para>
    /// </summary>
    public static ProviderUsageLimits? Merge(ProviderUsageLimits? current, ProviderUsageLimits? newer)
    {
        if (newer is null || newer.IsEmpty)
            return current;

        // Первое сообщение о квоте: возвращается как есть, без копии — лимиты неизменяемы,
        // так что делить один экземпляр между capture и сессией безопасно.
        if (current is null)
            return newer;

        // Список limits и пара заголовков — РАЗНЫЕ каналы: ответ, пришедший только с
        // заголовками, не должен оставлять на экране вчерашний список (UI отдаёт приоритет
        // именно списку). Поэтому список заменяется на пустой, когда новое сообщение его не
        // несёт, а пара заголовков живёт до конца ответа: её отсутствие в следующем чанке не
        // значит, что заголовков не было — они приходят один раз, в первом апдейте.
        return new ProviderUsageLimits
        {
            Limits = newer.Limits,
            RateLimitRemaining = newer.RateLimitRemaining ?? current.RateLimitRemaining,
            RateLimitLimit = newer.RateLimitLimit ?? current.RateLimitLimit
        };
    }
}
