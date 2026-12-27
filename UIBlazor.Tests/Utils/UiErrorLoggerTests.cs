namespace UIBlazor.Tests.Utils;

using System.Diagnostics;

/// <summary>
/// Tests for <see cref="UiErrorLogger"/>: browser console output + fire-and-forget
/// host posting (log_error VsRequest via postVsMessage) with swallow-on-failure.
/// <para>
/// The JS stand-in is <see cref="SilentJsRuntime"/> rather than a <c>Moq</c> mock: the generic
/// <c>InvokeAsync&lt;TValue&gt;</c> overload cannot be set up for one closed type without also
/// answering the <c>IJSVoidResult</c> overload that <c>InvokeVoidAsync</c> actually calls — the
/// mock then returns a <c>ValueTask&lt;object&gt;</c> the caller cannot cast, which used to surface
/// as a cast failure in the test run. The console is captured through
/// <see cref="ConsoleUtils.Writer"/> (the seam), because <c>Console.SetOut</c> would race every
/// other test of the parallel run.
/// </para>
/// </summary>
public class UiErrorLoggerTests
{
    private static UiErrorLogger CreateLogger(IJSRuntime? js = null)
        => new(js ?? new SilentJsRuntime());

    [Fact]
    public async Task Log_WritesToBrowserConsole()
    {
        // Arrange - capture the console seam (UiErrorLogger writes via ConsoleUtils.WriteLineAsync).
        // The message carries a per-run token: the seam is PROCESS-wide, so another parallel test
        // logging the same text through UiErrorLogger would otherwise satisfy the assertion.
        var token = Guid.NewGuid().ToString("N");
        var written = new List<string>();
        using var seam = ConsoleSeam.Capture(message =>
        {
            lock (written)
                written.Add(message);
        });
        var logger = CreateLogger();

        // Act
        logger.LogError("HTTP transport", $"Stream failed {token}");

        // Assert - browser console (devtools) gets the entry (fire-and-forget: poll)
        await WaitUntilAsync(() =>
        {
            lock (written)
            {
                return written.Any(line =>
                    line.Contains(LogEntry.ErrorLevel)
                    && line.Contains("HTTP transport")
                    && line.Contains(token));
            }
        });
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs)
                Assert.Fail("Condition was not met within the timeout");
            await Task.Delay(10);
        }
    }

    /// <summary>
    /// Fire-and-forget публикации может не завершиться к моменту синхронного возврата Log —
    /// верифицируем поллингом, а не сразу (иначе флаки при смене окружения).
    /// </summary>
    private static void WaitUntilPosted(SilentJsRuntime js, Func<VsRequest, bool> predicate)
        => WaitUntilAsync(() => js.Calls.Any(call =>
            call.Identifier == "postVsMessage"
            && call.Args is { Length: 1 }
            && call.Args[0] is VsRequest request
            && predicate(request))).GetAwaiter().GetResult();

    [Fact]
    public void Log_PostsLogErrorRequestToHost()
    {
        // Arrange
        var js = new SilentJsRuntime();
        var logger = CreateLogger(js);

        // Act
        logger.LogError("VsBridge", "Request failed", new InvalidOperationException("pipe broken"));

        // Assert - fire-and-forget postVsMessage with log_error action and serialized LogEntry payload
        // (fire-and-forget: verify via polling, not immediately after the sync call)
        WaitUntilPosted(js, request =>
            request.Action == BasicEnum.LogError
            && request.Payload!.Contains("VsBridge")
            && request.Payload.Contains("Request failed")
            && request.Payload.Contains("pipe broken"));
    }

    [Fact]
    public void LogWarning_PostsWithWarnLevel()
    {
        // Arrange
        var js = new SilentJsRuntime();
        var logger = CreateLogger(js);

        // Act
        logger.LogWarning("Approval", "Approval required");

        // Assert - fire-and-forget: verify via polling
        WaitUntilPosted(js, request =>
            request.Action == BasicEnum.LogError
            && request.Payload!.Contains("WARN")
            && request.Payload.Contains("Approval"));
    }

    [Fact]
    public async Task Log_JsInteropThrows_SwallowsAndReportsToConsole()
    {
        // Arrange - bridge/JS unavailable: the logger must swallow, not throw.
        // Two halves: nothing escapes the synchronous call, AND the failure branch is observed - a
        // discarded faulted task would leave no trace at all, so the console line is the evidence
        // the catch ran.
        var token = Guid.NewGuid().ToString("N");
        var js = new SilentJsRuntime { Failure = new JSDisconnectedException($"disconnected {token}") };
        var written = new List<string>();
        using var seam = ConsoleSeam.Capture(message =>
        {
            lock (written)
                written.Add(message);
        });
        var logger = CreateLogger(js);

        // Act - no exception escapes the synchronous call
        logger.LogError("Any", $"message {token}");

        // Assert
        await WaitUntilAsync(() =>
        {
            lock (written)
                return written.Any(line =>
                    line.Contains("[UiErrorLogger] Failed to post log entry to host", StringComparison.Ordinal)
                    && line.Contains(token, StringComparison.Ordinal));
        });
        Assert.Single(js.Calls, call => call.Identifier == "postVsMessage");
    }

    /// <summary>
    /// EntryLogged is raised SYNCHRONOUSLY, before the fire-and-forget publish: the transcript
    /// subscribes here to duplicate an error into a note, and the note must exist by the time the
    /// caller returns.
    /// </summary>
    [Fact]
    public void Log_RaisesEntryLoggedSynchronously()
    {
        // Arrange
        var logger = CreateLogger();
        LogEntry? seen = null;
        logger.EntryLogged += entry => seen = entry;

        // Act
        logger.LogError("HTTP transport", "Stream failed");

        // Assert - no polling: the subscriber has already run.
        Assert.NotNull(seen);
        Assert.Equal(LogEntry.ErrorLevel, seen!.Level);
        Assert.Equal("HTTP transport", seen.Source);
        Assert.Equal("Stream failed", seen.Message);
    }

    [Fact]
    public void LogWarning_RaisesEntryLoggedWithWarnLevel()
    {
        // Arrange - the level is the subscriber's filter, so it must arrive intact.
        var logger = CreateLogger();
        LogEntry? seen = null;
        logger.EntryLogged += entry => seen = entry;

        // Act
        logger.LogWarning("Approval", "Approval required");

        // Assert
        Assert.Equal(LogEntry.WarnLevel, seen!.Level);
    }

    /// <summary>
    /// A subscriber that throws must not break the caller: logging is the last place allowed to
    /// crash the UI.
    /// </summary>
    [Fact]
    public void Log_SubscriberThrows_DoesNotCrash()
    {
        // Arrange
        var logger = CreateLogger();
        logger.EntryLogged += _ => throw new InvalidOperationException("subscriber bug");

        // Act - no exception escapes
        logger.LogError("Any", "message");
    }

    [Fact]
    public void ToNoteText_FoldsLineBreaksAndTruncates()
    {
        // Arrange - a provider error body can be a whole HTML page.
        var longText = "first line\nsecond line" + new string('x', UiErrorLogger.NoteTextMaxLength);

        // Act
        var folded = UiErrorLogger.ToNoteText("first line\nsecond line");
        var truncated = UiErrorLogger.ToNoteText(longText);

        // Assert
        Assert.Equal("first line second line", folded);
        Assert.Equal(UiErrorLogger.NoteTextMaxLength + 1, truncated.Length);
        Assert.EndsWith("…", truncated);
    }

    [Fact]
    public void ToNoteText_OfEntry_JoinsSourceAndMessage()
    {
        // Arrange
        var entry = new LogEntry { Source = "HTTP transport", Message = "Stream failed" };

        // Act / Assert
        Assert.Equal("HTTP transport: Stream failed", UiErrorLogger.ToNoteText(entry));
        Assert.Equal("Stream failed", UiErrorLogger.ToNoteText(new LogEntry { Source = "", Message = "Stream failed" }));
    }
}
