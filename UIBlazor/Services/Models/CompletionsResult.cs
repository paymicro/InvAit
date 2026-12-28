namespace UIBlazor.Services.Models;

/// <summary>
/// Captured state from a single GetCompletionsAsync call.
/// Replaces former shared instance properties (LastCompletionsModel, LastUsage, etc.)
/// on ChatService. Each caller (main agent, sub-agent, compression) creates its own
/// instance, ensuring complete isolation between concurrent or nested LLM calls.
/// </summary>
public sealed class CompletionsResult
{
    public string? Model { get; set; }
    public string? Error { get; set; }
    public UsageInfo? Usage { get; set; }
    public string? FinishReason { get; set; }

    /// <summary>
    /// True when the turn ended on the output token limit (<c>finish_reason: "length"</c>): the
    /// answer is a PREFIX of what the model meant to say, not an answer. One predicate for both
    /// loops - the branch retries such a turn, the main agent raises its toast.
    /// </summary>
    public bool IsTruncatedByLength => FinishReason?.Equals("length", StringComparison.OrdinalIgnoreCase) == true;

    public List<ToolCall>? AccumulatedToolCalls { get; set; }

    /// <summary>
    /// Responses API: ID of the last response (e.g. "resp_...").
    /// Stored for potential future use with previous_response_id.
    /// Null for Chat Completions API.
    /// </summary>
    public string? ResponseId { get; set; }

    /// <summary>
    /// Полный вывод модели: из <see cref="UsageInfo.CompletionTokens"/> или приблизительный подсчет во время стрима.
    /// Включает размышления — для места в контексте используйте <see cref="VisibleCompletionTokens"/>.
    /// </summary>
    public int CompletionTokens { get; set; }

    /// <summary>
    /// Токены размышлений. Из API (completion_tokens_details.reasoning_tokens),
    /// если провайдер их отдает, иначе приблизительный подсчет reasoning-дельт во время стрима.
    /// Размышления не отправляются повторно и место в контексте не занимают.
    /// </summary>
    public int ReasoningTokens { get; set; }

    /// <summary>
    /// Prompt-cache hit reported by THIS turn's response
    /// (<c>prompt_tokens_details.cached_tokens</c> against the prompt it was measured on), or null
    /// when the response reported no <c>cached_tokens</c>.
    /// <para>
    /// A per-turn STAGING value, not the session total: the mapper commits it into
    /// <c>ConversationSession.PromptCache</c> at the END of the turn, so a response that reports
    /// usage in several chunks (last one wins) is billed once, and a stream abandoned mid-way is
    /// billed not at all.
    /// </para>
    /// </summary>
    public PromptCacheHit? PromptCache { get; set; }

    /// <summary>
    /// Видимые токены ответа (без размышлений) — столько сообщение занимает в контексте.
    /// </summary>
    public int VisibleCompletionTokens => Math.Max(0, CompletionTokens - ReasoningTokens);

    /// <summary>
    /// Resets all captured state to null. Called at the start of each GetCompletionsAsync call.
    /// </summary>
    public void Reset()
    {
        Model = null;
        Error = null;
        FinishReason = null;
        AccumulatedToolCalls = null;
        ResetPerTurnCounters();
    }

    /// <summary>
    /// Resets the PER-TURN counters (token estimate + usage) without touching the run-wide
    /// state (Model, FinishReason, AccumulatedToolCalls). Called at the start of every LLM
    /// turn: the agent loop reuses one <see cref="CompletionsResult"/> across the whole
    /// multi-turn run, and without the reset the next turn's badge duplicates the previous
    /// message's count (the heuristic kept adding to the run-wide counter) or freezes on it
    /// (usage arrived in an earlier turn, disabling the heuristic for the rest of the run).
    /// </summary>
    public void ResetPerTurnCounters()
    {
        Usage = null;
        CompletionTokens = 0;
        ReasoningTokens = 0;
        PromptCache = null;
    }
}
