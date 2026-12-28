namespace UIBlazor.Services.AgentFramework;

public sealed partial class AfSubAgentOrchestrator
{
    private sealed class DelegateBatch
    {
        public SubAgentTaskDefinition[]? Tasks { get; set; }

        // Legacy single-task shape
        public SubAgentTaskDefinition? Task { get; set; }
        public string? SystemPrompt { get; set; }
        public string[]? AllowedTools { get; set; }
    }
}
