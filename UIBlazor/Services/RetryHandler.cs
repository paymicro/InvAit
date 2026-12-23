namespace UIBlazor.Services;

public class RetryHandler : IRetryHandler
{
    /// <summary>
    /// Ceiling of the rate-limit backoff, in seconds. Without it the linear minute-per-attempt
    /// growth would let the default budget of 10 attempts wait 1+2+...+9 = 45 minutes for ONE
    /// turn, and the same again for every sub-agent branch. With it the worst case is 35 minutes
    /// (1+2+3+4+5+5+5+5+5) - still long, which is why the budget is an attempt counter and not a
    /// wall-clock limit (see docs/dev/llm-transport.md, Remaining work §3).
    /// </summary>
    public const int RateLimitCeilingSeconds = 300;

    /// <summary>
    /// Delay before the next attempt, in seconds.
    /// <para>
    /// A <c>429</c> is a RATE LIMIT, not a hiccup: the endpoint is refusing until its window
    /// rolls over, so the backoff is measured in MINUTES - one minute per attempt (1, 2, 3 ...)
    /// with a ceiling. The 2/5/10/20 s table below is for failures that recover on their own
    /// (a flapping relay, a 5xx); firing it at a rate-limited endpoint is three wasted hits
    /// inside the very window that is refusing.
    /// </para>
    /// </summary>
    /// <param name="attempt">
    /// 1-based attempt number. On the rate-limit branch values below 1 are treated as 1 (a zero
    /// delay would be a retry storm); the short table keeps its historical behaviour.
    /// </param>
    /// <param name="statusCode">
    /// HTTP status of the failure, or <c>null</c> when there is none (timeout, transport error,
    /// an empty turn). Only <c>429</c> changes the schedule.
    /// </param>
    public int GetRetryDelay(int attempt, int? statusCode = null)
        => statusCode == 429
            // 60L: the multiplication must not overflow into a NEGATIVE delay, which would skip
            // the wait entirely - the exact opposite of what the ceiling is here for.
            ? (int)Math.Min(60L * Math.Max(attempt, 1), RateLimitCeilingSeconds)
            : attempt switch
            {
                1 => 2,
                2 => 5,
                3 => 10,
                _ => 20
            };

    public async Task WaitForRetryAsync(
        int delaySeconds,
        Action<int> onCountdownUpdate,
        CancellationToken cancellationToken)
    {
        for (var i = delaySeconds; i > 0; i--)
        {
            onCountdownUpdate(i);
            await Task.Delay(1000, cancellationToken);
        }
        onCountdownUpdate(0);
    }
}
