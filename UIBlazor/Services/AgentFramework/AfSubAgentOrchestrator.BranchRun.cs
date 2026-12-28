namespace UIBlazor.Services.AgentFramework;

public sealed partial class AfSubAgentOrchestrator
{
    /// <summary>
    /// Run-scoped state of ONE branch run: the pinned session, the branch's own tool list, its
    /// tool handler and the RUN-level counters.
    /// <para>
    /// One instance is created per <see cref="RunBranchAsync"/> and shared by every turn. That
    /// is the point: the retry counter belongs to the RUN, so a branch may burn its whole retry
    /// budget across turns - it never gets N retries per turn (which would multiply the LLM
    /// calls and the tokens counted against <c>MaxTokensPerSubAgent</c>). The compression notes
    /// accumulated between the turns are reported to the parent agent once, with the answer.
    /// </para>
    /// </summary>
    private sealed class BranchRun(
        SubAgentTicket ticket,
        ConversationSession session,
        IReadOnlyList<Tool> tools,
        Throttle uiThrottle,
        CancellationToken token,
        int maxRetries,
        int iterationLimit,
        int minAnswerChars)
    {
        private readonly List<string> _notes = [];

        public SubAgentMessage SubAgent { get; } = ticket.SubAgent;

        public ToolCallHandler Handler { get; } = ticket.Handler;

        public ConversationSession Session { get; } = session;

        /// <summary>Explicit tool list of this branch (never null - see RunBranchAsync).</summary>
        public IReadOnlyList<Tool> Tools { get; } = tools;

        /// <summary>Run token: fires on the branch time limit AND on root cancellation.</summary>
        public CancellationToken Token { get; } = token;

        /// <summary>Total attempts allowed for the WHOLE run (not per turn).</summary>
        public int MaxRetries { get; } = maxRetries;

        /// <summary>Turn cap of the run (<see cref="int.MaxValue"/> when unlimited).</summary>
        public int IterationLimit { get; } = iterationLimit;

        /// <summary>Minimum answer length of the run, in characters. 0 = disabled.</summary>
        public int MinAnswerChars { get; } = minAnswerChars;

        public int Index { get; } = ticket.Index;

        /// <summary>Retry attempts consumed by the WHOLE run.</summary>
        public int RetriesUsed;

        /// <summary>Reminders sent for answers that were too short.</summary>
        public int StallNudgesUsed;

        /// <summary>
        /// Set when the turn that just ended is the LAST one the run may make: the retry budget is
        /// spent on a truncated answer, so the loop must not buy another turn for it (a stall
        /// reminder or an interject would issue a call past the budget, with the prefix still in
        /// the history).
        /// </summary>
        public bool EndsRun;

        /// <summary>Appends a note reported to the parent agent together with the answer.</summary>
        public void AddNote(string note) => _notes.Add(note);

        /// <summary>All notes as one text, prefixed so they never glue onto the answer.</summary>
        public string NoteText => _notes.Count == 0 ? string.Empty : " " + string.Join(" ", _notes);

        /// <summary>
        /// Per-delta UI touch: marks the streaming message for render and reports the change
        /// through the RUN-wide throttle (one subscriber notification per window for all
        /// messages of all turns).
        /// </summary>
        public void Touch(VisualChatMessage message)
        {
            message.IsShouldRender = true;
            uiThrottle.Notify();
        }
    }
}
