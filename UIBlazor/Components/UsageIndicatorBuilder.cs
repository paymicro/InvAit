using System.Globalization;
using Radzen;

namespace UIBlazor.Components;

/// <summary>
/// One indicator of the header strip: an icon, a circular gauge and the text a tooltip shows.
/// </summary>
/// <param name="Key">
/// Stable identity of the indicator inside the strip (<c>compress</c>, <c>context</c>,
/// <c>budget</c>, <c>iterations</c>, <c>cache</c>, <c>limit:{type}</c>, <c>ratelimit</c>,
/// <c>tools</c>). The component renders the
/// strip with <c>@key</c>: the list changes COMPOSITION (provider quotas come and go with every
/// response; the cache indicator appears ONCE and then only changes its numbers, because the
/// session total never shrinks), and without a key Blazor reuses
/// one gauge widget for a different indicator — the same class of bug already fixed in
/// <c>SubAgentView</c>. The key must NOT be derived from the tooltip: the tooltip carries the
/// numbers, so it changes on every render and would defeat the diff.
/// </param>
/// <param name="Icon">FontAwesome class of the icon.</param>
/// <param name="Tooltip">Full sentence shown on hover (name, numbers, percentage).</param>
/// <param name="Percent">Gauge fill, 0..100.</param>
/// <param name="ShowCircle">
/// False for a counter with no denominator (tool calls): a gauge needs a ratio, and drawing an
/// empty one for "12 calls" would claim a limit that does not exist.
/// </param>
/// <param name="Style">Colour of the gauge, chosen by <see cref="UsageIndicatorBuilder"/>'s thresholds.</param>
/// <param name="Value">
/// The number a gauge-less counter shows next to its icon. Empty for a gauge: the gauge IS the
/// value, and printing it twice would double the width of the strip.
/// </param>
public sealed record UsageIndicator(
    string Key, string Icon, string Tooltip, int Percent, bool ShowCircle, ProgressBarStyle Style, string Value = "");

/// <summary>
/// Everything the strip shows, gathered from ONE owner: the main chat session or a sub-agent
/// branch.
/// <para>
/// A record instead of six positional arguments: the two callers fill DIFFERENT subsets (a branch
/// has an iteration limit and a token budget, the chat has neither), and a positional call site
/// with three trailing zeros says nothing about which zero means what.
/// </para>
/// </summary>
/// <param name="TotalTokens">Context position of the conversation.</param>
/// <param name="TokensToCompress">Compression threshold; 0 disables the indicator.</param>
/// <param name="ContextWindow">Context window of the profile; 0 disables the indicator.</param>
/// <param name="TokenBudget">
/// Sub-agent token budget (<c>MaxTokensPerSubAgent</c>); 0 = no budget. REPLACES
/// <paramref name="ContextWindow"/> when set: the same numerator against a tighter denominator.
/// </param>
/// <param name="IterationsUsed">Turns the branch has started; ignored when the limit is 0.</param>
/// <param name="IterationLimit">
/// Sub-agent iteration cap (<c>MaxIterationsPerSubAgent</c>); 0 = unlimited, no indicator. The main
/// chat has no such limit, so it leaves this at 0.
/// </param>
/// <param name="Limits">Provider quota of the last response, or null.</param>
/// <param name="Cache">
/// Prompt-cache hit ACCUMULATED over the session, or null when no response reported one.
/// </param>
/// <param name="ToolCalls">Tool calls in the conversation history.</param>
public readonly record struct UsageSnapshot(
    int TotalTokens,
    int TokensToCompress,
    int ContextWindow,
    ProviderUsageLimits? Limits = null,
    PromptCacheHit? Cache = null,
    int ToolCalls = 0,
    int TokenBudget = 0,
    int IterationsUsed = 0,
    int IterationLimit = 0);

/// <summary>
/// Turns the raw usage numbers into the compact strip the chat header shows.
/// <para>
/// A pure function on purpose: the thresholds and the dynamic naming of provider limits are the
/// whole behaviour of the feature, and they must be testable without a browser — the component
/// that renders them is then a plain loop.
/// </para>
/// <para>
/// The strip is a LINE of small gauges, not a stack of progress bars: the header has room for one
/// row, and the previous two-bar layout grew downward with every indicator added.
/// </para>
/// </summary>
public static class UsageIndicatorBuilder
{
    /// <summary>Above this share of a limit the gauge turns warning-coloured.</summary>
    public const int WarningThresholdPercent = 60;

    /// <summary>Above this share the gauge turns error-coloured.</summary>
    public const int DangerThresholdPercent = 85;

    /// <summary>
    /// Builds the strip for one conversation — the main chat or a sub-agent branch.
    /// </summary>
    public static IReadOnlyList<UsageIndicator> Build(UsageSnapshot snapshot)
    {
        var items = new List<UsageIndicator>();

        if (snapshot.TokensToCompress > 0)
        {
            items.Add(Ratio(
                "compress",
                "fa-solid fa-compress",
                SharedResource.CompressionTokenThreshold,
                snapshot.TotalTokens,
                snapshot.TokensToCompress));
        }

        // Бюджет субагента ЗАМЕНЯЕТ контекстное окно, а не дополняет его: это тот же числитель
        // против более тесного знаменателя, и два круга для одного числа разошлись бы в тот же
        // момент, когда один из них отстанет. Без бюджета остаётся окно профиля — тот же смысл,
        // что и в шапке чата.
        if (snapshot.TokenBudget > 0)
        {
            items.Add(Ratio(
                "budget",
                "fa-solid fa-microchip",
                SharedResource.MaxTokensPerSubAgent,
                snapshot.TotalTokens,
                snapshot.TokenBudget));
        }
        else if (snapshot.ContextWindow > 0)
        {
            items.Add(Ratio(
                "context",
                "fa-solid fa-window-maximize",
                SharedResource.ContextWindow,
                snapshot.TotalTokens,
                snapshot.ContextWindow));
        }

        // Итерации есть только у ветки субагента: у главного чата лимита нет, и 0 его выключает.
        if (snapshot.IterationLimit > 0)
        {
            items.Add(Ratio(
                "iterations",
                "fa-solid fa-repeat",
                SharedResource.MaxIterationsPerSubAgent,
                snapshot.IterationsUsed,
                snapshot.IterationLimit));
        }

        // cached_tokens приходит только у провайдеров, которые его считают: без данных индикатора
        // нет вовсе (ноль здесь значил бы «кэш не сработал», хотя на самом деле «неизвестно»).
        // PromptTokens > 0 — знаменатель: без него тултип показал бы «X / 0 (0%)» и пустой круг.
        //
        // Оба числа — НАКОПЛЕННЫЕ по сессии, а не последнего ответа: индикатор отвечает на
        // вопрос «сколько промпта я получил из кэша», и это сумма, которая только растёт.
        if (snapshot.Cache is { CachedTokens: > 0, PromptTokens: > 0 } cache)
        {
            // Пороги к кэшу НЕ применяются: высокий процент здесь — успех (промпт обслужен
            // из кэша, дешевле и быстрее), и красный кружок на 99% читался бы как «почти
            // лимит» — ровно наоборот к смыслу числа.
            items.Add(Ratio(
                "cache",
                "fa-solid fa-bolt",
                SharedResource.UsageCachedTokens,
                cache.CachedTokens,
                cache.PromptTokens,
                colourByThreshold: false));
        }

        BuildLimits(items, snapshot.Limits);

        // Счётчик без знаменателя: круг не рисуется, значение живёт в тултипе и рядом с иконкой.
        if (snapshot.ToolCalls > 0)
        {
            items.Add(new UsageIndicator(
                "tools",
                "fa-solid fa-wrench",
                string.Format(
                    CultureInfo.CurrentCulture,
                    SharedResource.ToolCallsTooltipFormat,
                    SharedResource.ToolCalls,
                    snapshot.ToolCalls),
                Percent: 0,
                ShowCircle: false,
                Style: ProgressBarStyle.Primary,
                Value: snapshot.ToolCalls.ToString(CultureInfo.CurrentCulture)));
        }

        return items;
    }

    /// <summary>
    /// Provider quotas. The structured <c>limits</c> array wins; the <c>x-ratelimit-*</c> headers
    /// are shown ONLY when no chunk-level limit arrived, because both describe the same quota and
    /// two gauges for one number would disagree the moment one of them lags.
    /// </summary>
    /// <remarks>
    /// Appends into the caller's list instead of returning a <c>yield</c> iterator: the strip is
    /// rebuilt on every allowed render, and a lazy iterator would add an intermediate object per
    /// call for nothing.
    /// </remarks>
    private static void BuildLimits(List<UsageIndicator> items, ProviderUsageLimits? limits)
    {
        if (limits is null)
            return;

        if (limits.Limits.Count > 0)
        {
            var emitted = false;
            // Счётчик вхождений НА ТИП, а не индекс массива: индекс — это позиция в ответе
            // провайдера, и когда состав массива меняется (лимит пропал, добавился,
            // переупорядочился), ключ `limit:0:request` достался бы другому индикатору —
            // Blazor переиспользовал бы DOM-узел и виджет круга для чужого лимита.
            var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < limits.Limits.Count; i++)
            {
                var limit = limits.Limits[i];
                if (limit.Limit <= 0)
                    continue;

                emitted = true;

                // Повтор типа получает #2, #3…: два одинаковых @key Blazor не прощает.
                var type = limit.Type;
                var occurrence = seen.TryGetValue(type, out var count) ? count + 1 : 1;
                seen[type] = occurrence;
                var key = occurrence == 1 ? $"limit:{type}" : $"limit:{type}#{occurrence}";

                var indicator = Ratio(
                    key,
                    IconForLimit(limit.Type),
                    NameForLimit(limit.Type),
                    limit.Used,
                    limit.Limit);

                // allowed=false — провайдер уже отказывает в запросах этого типа: красим в
                // error независимо от процента (он может быть и ниже 85%, если лимит снят
                // административно) и говорим об этом в тултипе.
                items.Add(limit.Allowed
                    ? indicator
                    : indicator with
                    {
                        Style = ProgressBarStyle.Danger,
                        Tooltip = string.Format(
                            CultureInfo.CurrentCulture,
                            SharedResource.UsageLimitNotAllowedFormat,
                            indicator.Tooltip,
                            SharedResource.UsageLimitNotAllowed)
                    });
            }

            // Только если список РЕАЛЬНО что-то дал: провайдер, приславший limits с нулевым
            // limit вместе с валидными заголовками, не должен остаться без индикатора вовсе.
            if (emitted)
                return;
        }

        // Заголовки: used = limit - remaining. Без limit заголовок remaining сам по себе не
        // даёт доли, поэтому пара нужна целиком.
        if (limits.RateLimitLimit is > 0 and var limitTotal && limits.RateLimitRemaining is { } remaining)
        {
            items.Add(Ratio(
                "ratelimit",
                "fa-solid fa-gauge-high",
                SharedResource.UsageLimitRateLimit,
                Math.Max(0, limitTotal - remaining),
                limitTotal));
        }
    }

    /// <summary>
    /// Name of a provider quota, by its own <c>type</c>. Unknown types are shown VERBATIM: the
    /// provider names its quotas, and inventing a translation for a type we do not know would
    /// hide which quota is nearly exhausted.
    /// </summary>
    private static string NameForLimit(string type) => type.ToLowerInvariant() switch
    {
        "completiontoken" => SharedResource.UsageLimitCompletionToken,
        "prompttoken" => SharedResource.UsageLimitPromptToken,
        "request" => SharedResource.UsageLimitRequest,
        "ratelimit" => SharedResource.UsageLimitRateLimit,
        _ => type
    };

    private static string IconForLimit(string type) => type.ToLowerInvariant() switch
    {
        "completiontoken" => "fa-solid fa-pen",
        "prompttoken" => "fa-solid fa-file-lines",
        "request" => "fa-solid fa-paper-plane",
        _ => "fa-solid fa-gauge-high"
    };

    /// <summary>
    /// A gauge indicator for <paramref name="used"/> of <paramref name="limit"/>.
    /// </summary>
    /// <param name="colourByThreshold">
    /// False for a ratio where a HIGH value is good (the prompt cache): the thresholds answer
    /// "how close to the limit", which is the wrong question there.
    /// </param>
    private static UsageIndicator Ratio(
        string key,
        string icon,
        string name,
        long used,
        long limit,
        bool colourByThreshold = true)
    {
        var percent = UsageLimit.PercentOf(used, limit);
        return new UsageIndicator(
            key,
            icon,
            // Форматная строка — ресурс: разделители и порядок слов локализуемы, а N0
            // форматируется по текущей культуре (тултип читает человек, а не парсер).
            string.Format(
                CultureInfo.CurrentCulture,
                SharedResource.UsageLimitTooltipFormat,
                name,
                used,
                limit,
                percent),
            percent,
            ShowCircle: true,
            Style: colourByThreshold ? StyleFor(percent) : ProgressBarStyle.Primary);
    }

    /// <summary>
    /// Colour by how much of the limit is gone. The thresholds are strict (<c>&gt;</c>): at exactly
    /// 60% the gauge is still neutral, so a value sitting on the boundary does not flicker between
    /// two colours as it moves by one token.
    /// </summary>
    public static ProgressBarStyle StyleFor(int percent) => percent switch
    {
        > DangerThresholdPercent => ProgressBarStyle.Danger,
        > WarningThresholdPercent => ProgressBarStyle.Warning,
        _ => ProgressBarStyle.Primary
    };
}
