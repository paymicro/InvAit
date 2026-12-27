namespace UIBlazor.Tests.Utils;

/// <summary>
/// The console seam: production writes to stdout through it, the test host installs a sink.
/// A test that redirected <c>Console.SetOut</c> instead would race the parallel run — the seam is
/// the only replaceable point.
/// </summary>
public class ConsoleUtilsTests
{
    [Fact]
    public async Task WriteLineAsync_DeliversToWriter()
    {
        var written = new List<string>();
        using (ConsoleSeam.Capture(message =>
               {
                   lock (written)
                       written.Add(message);
               }))
        {
            await ConsoleUtils.WriteLineAsync("hello", CancellationToken.None);
        }

        // Contains, not Equal: the seam is process-wide, so a parallel test's log line can land
        // in the same sink while this handle is installed.
        Assert.Contains("hello", written);
    }

    /// <summary>
    /// Logging never crashes its caller: a failing writer must be swallowed, not propagated.
    /// </summary>
    [Fact]
    public async Task WriteLineAsync_WriterThrows_DoesNotEscape()
    {
        using (ConsoleSeam.Throwing(new InvalidOperationException("console is gone")))
        {
            await ConsoleUtils.WriteLineAsync("hello", CancellationToken.None);
        }
    }
}
