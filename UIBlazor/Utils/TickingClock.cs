namespace UIBlazor.Utils;

/// <summary>
/// A self-refreshing display string: ticks on an interval and reports a change ONLY when the string
/// it produces actually differs from the one already on screen.
/// <para>
/// This is the whole of what the two clock badges share - a tool call's countdown
/// (<c>ToolTimeoutBadge</c>) and a sub-agent's spent-of-allowed time (<c>SubAgentTimeBadge</c>). The
/// BADGES stay apart because what they show differs (time left before a kill, versus time spent
/// against a limit), and so does when their clock must run; the TICKER does not, and a second copy
/// of it would drift on the one thing that is easy to get wrong: re-rendering a header chain every
/// second for a string that did not change.
/// </para>
/// </summary>
/// <remarks>
/// The snapshot function must encode EVERYTHING the badge displays, not just the digits: a flag that
/// flips while the text stays identical (an expired countdown frozen at 0:00) would otherwise be
/// dropped and the style would never follow the state.
/// </remarks>
public sealed class TickingClock : IDisposable
{
    private readonly TimeSpan _interval;
    private readonly Func<string> _snapshot;
    private readonly Action _onChanged;
    private readonly object _gate = new();

    private Timer? _timer;
    private string? _last;
    private bool _disposed;

    /// <param name="interval">Tick interval.</param>
    /// <param name="snapshot">Everything the badge shows, as one comparable string.</param>
    /// <param name="onChanged">Called on a tick whose snapshot differs; must marshal to the renderer itself.</param>
    public TickingClock(TimeSpan interval, Func<string> snapshot, Action onChanged)
    {
        _interval = interval;
        _snapshot = snapshot;
        _onChanged = onChanged;
    }

    /// <summary>
    /// Starts ticking. Idempotent, so a caller may call it on every parameter set. The first
    /// snapshot is taken here: whatever the badge shows now is already rendered, and re-rendering it
    /// one interval later because the cache started empty is pure waste.
    /// </summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _timer is not null)
                return;

            _last = Snapshot();
            _timer = new Timer(OnTick, null, _interval, _interval);
        }
    }

    /// <summary>Stops ticking. Idempotent; a later <see cref="Start"/> begins a fresh interval.</summary>
    public void Stop()
    {
        Timer? timer;
        lock (_gate)
        {
            timer = _timer;
            _timer = null;
            _last = null;
        }

        timer?.Dispose();
    }

    private void OnTick(object? state)
    {
        lock (_gate)
        {
            if (_disposed || _timer is null)
                return;

            var current = Snapshot();
            if (current == _last)
                return;

            _last = current;
        }

        // Wrapped for the same reason the snapshot is: this runs on a thread-pool thread, and an
        // escaping exception there does not fail a render - it takes the whole runtime down.
        try
        {
            _onChanged();
        }
        catch (Exception)
        {
            // The owner decides what to do with a failed repaint (both badges swallow the two
            // "component is gone" exceptions and let the rest surface through their own path).
        }
    }

    /// <summary>
    /// Never throws: the snapshot reads component parameters, and a tick can land after the
    /// component was disposed. A clock that throws here kills the process on a thread-pool thread.
    /// </summary>
    private string Snapshot()
    {
        try
        {
            return _snapshot();
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
        }

        Stop();
    }
}
