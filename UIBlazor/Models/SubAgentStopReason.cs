namespace UIBlazor.Models;

/// <summary>
/// Why a branch stopped BEFORE it ran out of work. Reported to the delegating agent and shown in
/// <c>SubAgentView</c>.
/// <para>
/// Deliberately apart from <see cref="SubAgentStatus"/>: a branch stopped at a limit is NOT failed -
/// it produced work, its answer stays in the report and a batch of such branches is still a
/// success. The status says what the branch IS, the reason says why it stopped early.
/// </para>
/// </summary>
public enum SubAgentStopReason
{
    /// <summary>The run ended on its own: an answer, a failure or a cancellation.</summary>
    None,

    /// <summary><c>MaxIterationsPerSubAgent</c> turns were spent.</summary>
    IterationLimit,

    /// <summary><c>MaxTokensPerSubAgent</c> was crossed at a turn boundary.</summary>
    TokenBudget,

    /// <summary><c>MaxExecutionTimePerSubAgent</c> fired.</summary>
    TimeLimit
}

/// <summary>
/// The one sentence a limit-stopped branch appends for the delegating agent.
/// <para>
/// The numbers come from the <see cref="SubAgentMessage"/> the branch ran on, which holds the limits
/// SNAPSHOTTED at start - so the sentence describes the run, not the settings a later edit changed.
/// </para>
/// <para>
/// It is a TRAILER, not a header: <c>ToolResult.TruncateContent</c> keeps the tail of an oversized
/// result, so a header would be the first thing a long branch lost, together with its answer.
/// </para>
/// </summary>
public static class SubAgentStopReport
{
    /// <summary>The sentence, or an empty string when nothing stopped the branch early.</summary>
    public static string ToParentText(SubAgentMessage subAgent) => subAgent.StopReason switch
    {
        SubAgentStopReason.IterationLimit =>
            $"(Sub-agent stopped at its iteration limit: {subAgent.IterationsUsed} of " +
            $"{subAgent.IterationLimit} turns used, so its work may be incomplete.)",

        SubAgentStopReason.TokenBudget =>
            $"(Sub-agent stopped at its token budget: {subAgent.TotalTokens} of " +
            $"{subAgent.TokenBudget} tokens used, so its work may be incomplete.)",

        SubAgentStopReason.TimeLimit =>
            $"(Sub-agent stopped at its time limit: {ElapsedSeconds(subAgent)} of " +
            $"{subAgent.TimeLimitSeconds} seconds used, so its work may be incomplete.)",

        _ => string.Empty
    };

    /// <summary>
    /// Wall-clock time the branch spent, in whole seconds.
    /// <para>
    /// ROUNDED, not truncated, because the badge next to this sentence renders the same instant
    /// through <c>ClockText</c>, which rounds: at 59.6 seconds the parent would otherwise read
    /// "59 of 60" while the user reads "1:00/1:00" for one and the same run.
    /// </para>
    /// </summary>
    public static int ElapsedSeconds(SubAgentMessage subAgent)
        => (int)Math.Round(((subAgent.CompletedAt ?? DateTime.Now) - subAgent.StartedAt).TotalSeconds);
}
