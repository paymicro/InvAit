namespace UIBlazor.Tests.Utils;

/// <summary>
/// Scoped replacement of <see cref="ConsoleUtils.Writer"/> for the few tests that must OBSERVE the
/// console output. <see cref="TestSetup"/> installs the quiet no-op once for the whole run; a test
/// that needs the text back takes a hand-written handle and restores it on dispose.
/// <para>
/// The handle holds a <see cref="SemaphoreSlim"/> — not a <c>lock</c> — because a test awaits
/// between taking and disposing it and the continuation may resume on another thread. Holding the
/// semaphore serialises the seam users, and only those: the rest of the parallel suite keeps
/// writing into whatever writer is installed. That is why an assertion on captured text must use a
/// per-run token when several tests could log the same message.
/// </para>
/// <para>
/// The semaphore is NOT re-entrant: nesting two takes on one thread deadlocks by construction.
/// </para>
/// </summary>
public sealed class ConsoleSeam : IDisposable
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private readonly Func<string, CancellationToken, Task> _previous;
    private bool _disposed;

    private ConsoleSeam(Func<string, CancellationToken, Task> writer)
    {
        Gate.Wait();
        _previous = ConsoleUtils.Writer;
        ConsoleUtils.Writer = writer;
    }

    /// <summary>Routes every write into <paramref name="sink"/>.</summary>
    public static ConsoleSeam Capture(Action<string> sink)
        => new((message, _) =>
        {
            sink(message);
            return Task.CompletedTask;
        });

    /// <summary>Throws on every write — the seam's failure path.</summary>
    public static ConsoleSeam Throwing(Exception failure)
        => new((_, _) => throw failure);

    public void Dispose()
    {
        // Idempotent: a second Dispose would restore twice and release a semaphore never taken,
        // letting two later tests overwrite each other's writer.
        if (_disposed)
            return;
        _disposed = true;

        ConsoleUtils.Writer = _previous;
        Gate.Release();
    }
}
