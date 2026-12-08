namespace UIBlazor.Utils;

/// <summary>
/// m:ss rendering of a duration, shared by every clock in the UI - a tool call's countdown
/// (<c>ToolTimeoutBadge</c>) and a sub-agent's elapsed time (<c>SubAgentTimeBadge</c>).
/// <para>
/// One implementation on purpose: two copies round differently (ceil vs round) and the same second
/// then reads as two different quantities in two badges sitting next to each other.
/// </para>
/// </summary>
public static class ClockText
{
    /// <summary>Formats a duration as m:ss (2:00, 1:05, 0:00).</summary>
    /// <param name="milliseconds">Duration; negative values are clamped to zero.</param>
    /// <param name="roundUp">
    /// True for a COUNTDOWN (1 ms left must read 0:01, not 0:00), false for a measured duration.
    /// </param>
    public static string Format(double milliseconds, bool roundUp = false)
    {
        var seconds = roundUp
            ? (long)Math.Ceiling(Math.Max(0, milliseconds) / 1000.0)
            : (long)Math.Round(Math.Max(0, milliseconds) / 1000.0);

        return $"{seconds / 60}:{seconds % 60:D2}";
    }
}
