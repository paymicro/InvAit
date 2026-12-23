namespace UIBlazor.Services.Interfaces;

public interface IRetryHandler
{
    /// <summary>
    /// Gets the delay in seconds for a retry attempt.
    /// </summary>
    /// <param name="attempt">1-based attempt number.</param>
    /// <param name="statusCode">
    /// HTTP status of the failure, or <c>null</c> when the failure carries none (timeout,
    /// transport error, an empty turn). A <c>429</c> switches the schedule to a minute-per-attempt
    /// rate-limit backoff - see <see cref="RetryHandler"/>.
    /// </param>
    int GetRetryDelay(int attempt, int? statusCode = null);

    /// <summary>
    /// Waits for retry with countdown, respecting cancellation.
    /// </summary>
    Task WaitForRetryAsync(
        int delaySeconds,
        Action<int> onCountdownUpdate,
        CancellationToken cancellationToken);
}
