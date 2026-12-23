namespace UIBlazor.Tests.Services;

/// <summary>
/// Tests for <see cref="RetryHandler"/>.
/// </summary>
public class RetryHandlerTests
{
    private readonly RetryHandler _sut;

    public RetryHandlerTests()
    {
        _sut = new RetryHandler();
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 5)]
    [InlineData(3, 10)]
    [InlineData(4, 20)]
    [InlineData(5, 20)]
    [InlineData(100, 20)]
    public void GetRetryDelay_VariousAttempts_ReturnsCorrectDelay(int attempt, int expectedDelay)
    {
        // Act
        var delay = _sut.GetRetryDelay(attempt);

        // Assert
        Assert.Equal(expectedDelay, delay);
    }

    /// <summary>
    /// A 429 is a rate limit, not a hiccup: the endpoint is refusing until its window rolls over,
    /// so the wait is measured in MINUTES - one minute per attempt, capped at five so the default
    /// budget of 10 attempts waits 35 minutes instead of 45.
    /// </summary>
    [Theory]
    [InlineData(1, 60)]
    [InlineData(2, 120)]
    [InlineData(3, 180)]
    [InlineData(4, 240)]
    [InlineData(5, 300)]
    [InlineData(6, 300)]
    [InlineData(100, 300)]
    // The multiplication must not overflow into a NEGATIVE delay: a negative wait is skipped
    // entirely, which is the opposite of what the ceiling exists for.
    [InlineData(35_791_395, 300)]
    [InlineData(int.MaxValue, 300)]
    public void GetRetryDelay_RateLimited_GrowsByOneMinutePerAttempt(int attempt, int expectedDelay)
    {
        // Act
        var delay = _sut.GetRetryDelay(attempt, 429);

        // Assert
        Assert.Equal(expectedDelay, delay);
    }

    /// <summary>
    /// An attempt number below 1 must not produce a zero delay: a rate-limited retry storm is the
    /// one thing this schedule exists to prevent.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void GetRetryDelay_RateLimited_NonPositiveAttempt_WaitsOneMinute(int attempt)
    {
        Assert.Equal(60, _sut.GetRetryDelay(attempt, 429));
    }

    /// <summary>
    /// Only 429 changes the schedule. Every other retryable status (5xx, 408, no status at all)
    /// keeps the short table - a flapping relay recovers in seconds, not minutes.
    /// </summary>
    [Theory]
    [InlineData(null, 2)]
    [InlineData(500, 2)]
    [InlineData(503, 2)]
    [InlineData(408, 2)]
    [InlineData(429, 60)]
    public void GetRetryDelay_OnlyRateLimitUsesTheMinuteSchedule(int? statusCode, int expectedDelay)
    {
        var delay = _sut.GetRetryDelay(1, statusCode);

        Assert.Equal(expectedDelay, delay);
    }

    [Fact]
    public async Task WaitForRetryAsync_CountsDown_CallbackCalledEachSecond()
    {
        // Arrange
        var countdownValues = new List<int>();
        var tcs = new TaskCompletionSource();

        // Act
        var task = _sut.WaitForRetryAsync(3, i => countdownValues.Add(i), CancellationToken.None);
        await task;

        // Assert
        Assert.Contains(3, countdownValues);
        Assert.Contains(2, countdownValues);
        Assert.Contains(1, countdownValues);
        Assert.Contains(0, countdownValues);
        Assert.Equal(4, countdownValues.Count);
    }

    [Fact]
    public async Task WaitForRetryAsync_Cancellation_ThrowsCancellationException()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        // Act & Assert
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _sut.WaitForRetryAsync(10, _ => { }, cts.Token));
        Assert.True(exception.CancellationToken.IsCancellationRequested);
    }

    [Fact]
    public async Task WaitForRetryAsync_ZeroDelay_CallbackCalledOnceWithZero()
    {
        // Arrange
        var countdownValues = new List<int>();

        // Act
        await _sut.WaitForRetryAsync(0, i => countdownValues.Add(i), CancellationToken.None);

        // Assert
        Assert.Single(countdownValues);
        Assert.Equal(0, countdownValues[0]);
    }

    [Fact]
    public async Task WaitForRetryAsync_OneSecondDelay_CallbackCalledTwice()
    {
        // Arrange
        var countdownValues = new List<int>();

        // Act
        await _sut.WaitForRetryAsync(1, i => countdownValues.Add(i), CancellationToken.None);

        // Assert
        Assert.Equal(2, countdownValues.Count);
        Assert.Equal(1, countdownValues[0]);
        Assert.Equal(0, countdownValues[1]);
    }

    [Fact]
    public async Task WaitForRetryAsync_CallbackReceivesCurrentCountdown()
    {
        // Arrange
        var lastReceivedValue = -1;

        // Act
        await _sut.WaitForRetryAsync(2, i => lastReceivedValue = i, CancellationToken.None);

        // Assert
        Assert.Equal(0, lastReceivedValue);
    }
}
