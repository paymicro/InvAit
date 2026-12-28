namespace UIBlazor.Services.AgentFramework;

public sealed partial class AfSubAgentOrchestrator
{
    /// <summary>
    /// One delegated task bound to its UI message and tool handler.
    /// Branch result/flags are published here as <see cref="RunBranchAsync"/> runs.
    /// </summary>
    private sealed class SubAgentTicket(int index, int depth, SubAgentTaskDefinition task,
        SubAgentMessage subAgent, ToolCallHandler handler, SubAgentMessage? ownerSubAgent)
    {
        public int Index { get; } = index;

        /// <summary>Nesting depth of this branch (0 = delegated by the main agent).</summary>
        public int Depth { get; } = depth;

        public SubAgentTaskDefinition Task { get; } = task;

        public SubAgentMessage SubAgent { get; } = subAgent;

        public ToolCallHandler Handler { get; } = handler;

        /// <summary>
        /// SubAgentMessage of the branch that created this batch ('owner').
        /// Null for depth-0 batches (owned implicitly by the main chat). Bumping the owner
        /// re-renders its SubAgentView, which (re)subscribes the nested ToolCallBlocks.
        /// </summary>
        public SubAgentMessage? OwnerSubAgent { get; } = ownerSubAgent;

        /// <summary>Final branch answer text (timeout report / failure report included).</summary>
        public volatile string? ResultText;

        /// <summary>Failure message when the branch errored out.</summary>
        public volatile string? ErrorMessage;

        public bool Failed => ErrorMessage is not null;

        /// <summary>Task header for multi-task result blocks.</summary>
        public string ShortTask
        {
            get
            {
                var t = Task.Task?.Trim() ?? string.Empty;
                var nl = t.IndexOf('\n');
                var firstLine = nl > 0 ? t[..nl] : t;
                return firstLine.Length > 60 ? firstLine[..60] + "..." : firstLine;
            }
        }
    }
}
