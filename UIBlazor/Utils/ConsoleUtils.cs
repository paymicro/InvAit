namespace UIBlazor.Utils;

/// <summary>
/// The single funnel for text the UI prints to the browser console (devtools).
/// <para>
/// Every stdout write goes through <see cref="Writer"/> so the console has ONE seam: production
/// keeps the default (stdout), the test host installs a sink in its assembly fixture. A test that
/// redirected <c>Console.SetOut</c> instead would race every other test of the parallel run.
/// </para>
/// <para>
/// The ERROR channel is a different thing on purpose: <c>Throttle.LogFailure</c> writes to
/// <c>Console.Error</c> and is NOT routed here, because the channel is what Blazor WASM watches for
/// the <c>#blazor-error-ui</c> banner. This seam covers stdout only.
/// </para>
/// </summary>
public static class ConsoleUtils
{
    private static volatile Func<string, CancellationToken, Task> _writer = DefaultWriter;

    /// <summary>
    /// Where <see cref="WriteLineAsync"/> writes. Internal: replacing it is a test-host concern
    /// (<c>InternalsVisibleTo</c>), not a public knob of the shipped UI.
    /// </summary>
    internal static Func<string, CancellationToken, Task> Writer
    {
        get => _writer;
        set => _writer = value;
    }

    public static async Task WriteLineAsync(string message, CancellationToken cancellationToken)
    {
        try
        {
            await Writer(message, cancellationToken);
        }
        catch
        {
            // логирование не имеет права крешить
        }
    }

    private static async Task DefaultWriter(string message, CancellationToken cancellationToken)
        => await Console.Out.WriteLineAsync(message.AsMemory(), cancellationToken);
}
