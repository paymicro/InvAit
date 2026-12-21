namespace UIBlazor.Services.Models;

/// <summary>
/// Details of the function to be executed
/// </summary>
public class ToolCall
{
    [JsonPropertyName("index")]
    public int? Index { get; set; } = 0;

    /// <summary>
    /// Used later to submit the function result back to the AI.
    /// </summary>
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// It will probably always be "function", indicating that the execution of a function is being requested.
    /// </summary>
    /// <returns>
    [JsonPropertyName("type")]
    public string Type { get; set; } = "function";

    /// <summary>
    /// Gets or sets the function to call, represented by the <see cref="ToolCallFunction"/> object.
    /// </summary>
    [JsonPropertyName("function")]
    public ToolCallFunction Function { get; set; } = new();

    [JsonIgnore]
    public int Tokens => (int)(8 + (Result?.Content.Length ?? 0) / 3.5);

    [JsonIgnore]
    public ToolApprovalStatus? ApprovalStatus { get; set; } = ToolApprovalStatus.Approved;

    /// <summary>
    /// True while the arguments of this call are still being assembled from the stream.
    /// <para>
    /// The UI needs to know whether a value it cannot use is a value that is still ARRIVING or one
    /// the model actually sent: the arguments are repaired to valid JSON at every chunk, so a
    /// truncated `"append"` arrives as the perfectly legal `"app"`. Claiming "the host refuses this"
    /// for it would be a lie about a call that was never broken.
    /// </para>
    /// <para>
    /// Set by <c>AfUsageHelpers.AccumulateToolCall</c> when the call is born and cleared in
    /// <c>ToolCallHandler.PrepareToolsForApprovals</c> — the same step that CLEANS the arguments,
    /// i.e. the last write before the approval gate. Not persisted, and therefore DEFAULT FALSE: a
    /// call restored from a session is complete by definition, and a flag derived from
    /// <see cref="Result"/> instead would stay "arriving" for the whole approval wait — exactly when
    /// a destructive mode must be visible.
    /// </para>
    /// </summary>
    [JsonIgnore]
    public bool ArgumentsOpen { get; set; }

    private ToolResult? _result;

    /// <summary>
    /// The answer of this call. Assigning it raises <see cref="Changed"/>: the result is written
    /// by the handler OUTSIDE the render cascade (mid-batch, while sibling calls are still queued
    /// or waiting for approval), so nothing else would repaint the owning block — the block kept
    /// rendering the progress line while the badge inside it already showed the measured time.
    /// </summary>
    [JsonPropertyName("result")]
    public ToolResult? Result
    {
        get => _result;
        set
        {
            // Same instance twice (a re-run path reusing the object) renders identically:
            // raising there would re-render every sibling block for nothing.
            if (ReferenceEquals(_result, value))
                return;

            _result = value;
            NotifyChanged();
        }
    }

    /// <summary>
    /// UTC moment when the tool body was actually invoked. Stamped by
    /// <see cref="ToolCallHandler"/> AFTER the approval was resolved and immediately
    /// before the tool is executed, so the approval wait (and the wait in the
    /// sequential batch queue) is never part of the measured interval.
    /// Never persisted: after a session reload an in-flight call must not show a
    /// "zombie" countdown for a tool that is not running in this process anymore.
    /// </summary>
    [JsonIgnore]
    public DateTime? ExecutionStartedAtUtc { get; set; }

    /// <summary>
    /// Measured execution duration in ms (start → result). Persisted with the session,
    /// so the finished-state badge survives reload and compression.
    /// </summary>
    [JsonPropertyName("executionElapsedMs")]
    public long? ExecutionElapsedMs { get; set; }

    /// <summary>True while the tool body runs: start stamped, duration not measured yet.</summary>
    [JsonIgnore]
    public bool IsExecuting => ExecutionStartedAtUtc is not null && ExecutionElapsedMs is null;

    /// <summary>
    /// Raised when a field the UI renders changed OUTSIDE the render cascade: the result
    /// assignment and the execution clock (start stamped / duration measured).
    /// <para>
    /// The handler writes both from the batch loop, and the parent's cascade reaches the
    /// tool-call blocks only once the WHOLE batch is done (<c>ExecuteToolBatchAsync</c> renders
    /// in its <c>finally</c>). So a call that finished while a sibling still waited for approval
    /// had no render of its own: its block stayed on the progress line although the badge inside
    /// it already carried the measured duration, and the result appeared only after the sibling
    /// was approved. Both subscribers <see cref="ToolTimeoutBadge"/> (the clock) and the owning
    /// <c>ToolCallBlock</c> (the result block) listen here — same pattern as
    /// <see cref="SubAgentsChanged"/>.
    /// </para>
    /// </summary>
    public event Action? Changed;

    /// <summary>
    /// Stamps the execution start. Idempotent: a repeated call keeps the first stamp,
    /// so a re-entered execution path cannot shift the clock.
    /// </summary>
    public void MarkExecutionStarted()
    {
        if (ExecutionStartedAtUtc is not null)
            return;

        ExecutionStartedAtUtc = DateTime.UtcNow;
        NotifyChanged();
    }

    /// <summary>
    /// Measures the execution duration from <see cref="ExecutionStartedAtUtc"/>.
    /// No-op when the clock never started (denied / not executed / ask_user) and when
    /// the duration is already recorded (first measurement wins).
    /// </summary>
    public void MarkExecutionFinished()
    {
        if (ExecutionElapsedMs is not null || ExecutionStartedAtUtc is not { } startedAt)
            return;

        var elapsedMs = (DateTime.UtcNow - startedAt).TotalMilliseconds;
        ExecutionElapsedMs = (long)Math.Max(0, elapsedMs);
        NotifyChanged();
    }

    /// <summary>Notifies subscribers that a rendered field changed outside the render cascade.</summary>
    public void NotifyChanged()
        => Volatile.Read(ref Changed)?.Invoke();

    /// <summary>
    /// All sub-agent branches created by this delegate_task call
    /// </summary>
    [JsonIgnore]
    public List<SubAgentMessage>? SubAgents { get; set; }

    /// <summary>
    /// Nesting depth of this delegate_task call: 0 — called by the main agent,
    /// 1+ — called by a sub-agent (used to enforce MaxSubAgentDepth recursion cap).
    /// </summary>
    [JsonIgnore]
    public int SubAgentDepth { get; set; }

    /// <summary>
    /// Raised when SubAgents/SubAgent attach to this call (orchestrator fan-out without
    /// existing rows or a nested batch later). The rendering ToolCallBlock subscribes
    /// in OnInitialized and re-renders itself on each raise: attach discovery must not
    /// rely on parent re-render cascades, because the Blazor renderer SKIPS re-processing
    /// child components whose parameters are unchanged.
    /// </summary>
    public event Action? SubAgentsChanged;

    /// <summary>
    /// Raises <see cref="SubAgentsChanged"/> after an attach-mutation of SubAgents/SubAgent.
    /// </summary>
    public void NotifySubAgentsChanged()
        => Volatile.Read(ref SubAgentsChanged)?.Invoke();
}
