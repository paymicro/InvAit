namespace UIBlazor.Tests.Models;

/// <summary>
/// The one sentence a limit-stopped branch hands to its delegating agent.
/// <para>
/// The numbers are read from the branch itself, which snapshots the limits at start, so the sentence
/// describes the RUN. It is a trailer (a leading space glues it onto the answer, and
/// <c>ToolResult.TruncateContent</c> keeps the tail), and it must never read as a failure: a stopped
/// branch is completed, its work is delivered, and a batch of such branches is a success.
/// </para>
/// </summary>
public class SubAgentStopReportTests
{
    [Fact]
    public void ToParentText_None_IsEmpty()
    {
        var branch = new SubAgentMessage();

        Assert.Equal(string.Empty, SubAgentStopReport.ToParentText(branch));
    }

    [Fact]
    public void ToParentText_IterationLimit_NamesTurnsUsedAndAllowed()
    {
        var branch = new SubAgentMessage
        {
            StopReason = SubAgentStopReason.IterationLimit,
            IterationLimit = 50,
            IterationsUsed = 50
        };

        Assert.Equal(
            "(Sub-agent stopped at its iteration limit: 50 of 50 turns used, so its work may be incomplete.)",
            SubAgentStopReport.ToParentText(branch));
    }

    [Fact]
    public void ToParentText_TokenBudget_NamesTokensUsedAndBudget()
    {
        var branch = new SubAgentMessage
        {
            StopReason = SubAgentStopReason.TokenBudget,
            TokenBudget = 10_000,
            TotalTokens = 12_340
        };

        Assert.Equal(
            "(Sub-agent stopped at its token budget: 12340 of 10000 tokens used, so its work may be incomplete.)",
            SubAgentStopReport.ToParentText(branch));
    }

    /// <summary>
    /// The time limit is measured, not configured: the sentence reports what the branch SPENT, and a
    /// run can overshoot its limit (a turn in flight is not interrupted at the exact millisecond).
    /// </summary>
    [Fact]
    public void ToParentText_TimeLimit_ReportsTheMeasuredSeconds()
    {
        var branch = new SubAgentMessage
        {
            StopReason = SubAgentStopReason.TimeLimit,
            TimeLimitSeconds = 60,
            StartedAt = new DateTime(2026, 1, 1, 10, 0, 0),
            CompletedAt = new DateTime(2026, 1, 1, 10, 1, 30)
        };

        Assert.Equal(
            "(Sub-agent stopped at its time limit: 90 of 60 seconds used, so its work may be incomplete.)",
            SubAgentStopReport.ToParentText(branch));
    }

    /// <summary>
    /// A trailing fragment: it is appended to the answer with one separating space, so it may never
    /// open a sentence of its own - the parent must be able to tell where the answer stopped.
    /// </summary>
    [Fact]
    public void ToParentText_EveryReason_IsAParenthesisedTrailer()
    {
        foreach (var reason in Enum.GetValues<SubAgentStopReason>().Where(r => r != SubAgentStopReason.None))
        {
            var branch = new SubAgentMessage
            {
                StopReason = reason,
                IterationLimit = 5,
                IterationsUsed = 5,
                TokenBudget = 100,
                TotalTokens = 200,
                TimeLimitSeconds = 30,
                CompletedAt = DateTime.Now
            };

            var text = SubAgentStopReport.ToParentText(branch);

            Assert.StartsWith("(Sub-agent stopped at its ", text);
            Assert.EndsWith("its work may be incomplete.)", text);
        }
    }
}
