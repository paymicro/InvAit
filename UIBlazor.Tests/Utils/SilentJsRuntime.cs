namespace UIBlazor.Tests.Utils;

/// <summary>
/// Hand-written <see cref="IJSRuntime"/> stand-in that answers every call with a completed task
/// and records the traffic.
/// <para>
/// A <see cref="Moq"/> mock cannot do this job: <c>InvokeAsync&lt;TValue&gt;</c> is ONE generic
/// method, and a setup typed <c>InvokeAsync&lt;object&gt;</c> also matches the
/// <c>InvokeAsync&lt;IJSVoidResult&gt;</c> overload that <c>InvokeVoidAsync</c> calls —
/// returning a <c>ValueTask&lt;object&gt;</c> the caller then cannot cast to
/// <c>ValueTask&lt;IJSVoidResult&gt;</c>. That cast failure surfaced as
/// <c>[UiErrorLogger] Failed to post log entry to host: Unable to cast …</c> in every test that
/// used such a mock.
/// </para>
/// </summary>
public sealed class SilentJsRuntime : IJSRuntime
{
    private readonly List<(string Identifier, object?[]? Args)> _calls = [];

    /// <summary>
    /// Snapshot of every invocation in order — the observable for tests that assert a JS call.
    /// A COPY on purpose: the fire-and-forget publish (and its assertion) may run on different
    /// threads, and a live <see cref="List{T}"/> would neither tolerate the concurrent add nor the
    /// enumeration.
    /// </summary>
    public IReadOnlyList<(string Identifier, object?[]? Args)> Calls
    {
        get
        {
            lock (_calls)
                return [.. _calls];
        }
    }

    /// <summary>When set, every invocation throws this instead of answering (a dead bridge).</summary>
    public Exception? Failure { get; set; }

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        => InvokeAsync<TValue>(identifier, CancellationToken.None, args);

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
    {
        lock (_calls)
            _calls.Add((identifier, args));

        if (Failure is not null)
            throw Failure;

        return ValueTask.FromResult(default(TValue)!);
    }
}
