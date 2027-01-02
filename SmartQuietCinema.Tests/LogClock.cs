namespace SmartQuietCinema.Tests;

/// <summary>
/// A clock with a calendar for the tests of the application log. It changes only when a test says so, and its timers run on the thread of the test, so the
/// results do not depend on the speed of the computer.
/// </summary>
internal sealed class LogClock : TimeProvider
{
    private readonly List<Timer> _timers = [];
    private TimeZoneInfo _zone = TimeZoneInfo.Utc;

    /// <summary>Gets or sets the time in UTC. Setting it starts no timer, like a clock that the user changes.</summary>
    public DateTimeOffset Now { get; set; } = new(2027, 1, 2, 10, 0, 0, TimeSpan.Zero);

    /// <summary>Gets or sets the time zone.</summary>
    public TimeZoneInfo Zone { get => _zone; set => _zone = value; }

    /// <summary>Gets the time until the next timer, or null when none is set.</summary>
    public TimeSpan? NextTimer => _timers.Where(timer => timer.DueAt is not null).Select(timer => timer.DueAt - Now).Min();

    /// <inheritdoc />
    public override TimeZoneInfo LocalTimeZone => _zone;

    /// <inheritdoc />
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => Now;

    /// <inheritdoc />
    public override long GetTimestamp() => Now.Ticks;

    /// <summary>Moves the clock and runs the timers that became due.</summary>
    /// <param name="time">The elapsed time.</param>
    public void Advance(TimeSpan time)
    {
        Now += time;
        foreach (Timer timer in _timers.Where(timer => timer.DueAt <= Now).ToArray()) timer.Fire();
    }

    /// <inheritdoc />
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new Timer(this, () => callback(state));
        _timers.Add(timer);
        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>A timer that fires once.</summary>
    /// <param name="clock">The clock.</param>
    /// <param name="callback">The work.</param>
    private sealed class Timer(LogClock clock, Action callback) : ITimer
    {
        /// <summary>Gets the time of the next call, or null.</summary>
        public DateTimeOffset? DueAt { get; private set; }

        /// <inheritdoc />
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            DueAt = dueTime == Timeout.InfiniteTimeSpan ? null : clock.Now + dueTime;
            return true;
        }

        /// <summary>Runs the work.</summary>
        public void Fire()
        {
            DueAt = null;
            callback();
        }

        /// <inheritdoc />
        public void Dispose() => DueAt = null;

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
