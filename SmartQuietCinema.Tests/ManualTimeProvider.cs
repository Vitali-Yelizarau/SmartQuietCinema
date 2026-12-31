using System.Diagnostics;

namespace SmartQuietCinema.Tests;

/// <summary>
/// A clock that moves only when the test moves it, including timers and delays created from it. Lets tests cover long waiting periods in
/// milliseconds and place events exactly before or after a time limit.
/// </summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    /// <summary>Real pause between two looks at the timers while a test waits for code on another thread.</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(1);

    private readonly Lock _lock = new();
    private readonly List<ManualTimer> _armed = [];
    private long _now;
    private int _created;

    /// <inheritdoc />
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <summary>Gets how many timers were created so far, including finished ones.</summary>
    public int CreatedTimers { get { lock (_lock) return _created; } }

    /// <inheritdoc />
    public override long GetTimestamp() { lock (_lock) return _now; }

    /// <summary>Creates a timer that fires when the clock is moved to its due time, or at once when it is due immediately.</summary>
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Assert.Equal(Timeout.InfiniteTimeSpan, period); // Periodic timers are not simulated.
        var timer = new ManualTimer(this, () => callback(state));
        lock (_lock) _created++;
        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>
    /// Moves the clock forward and starts the timers that became due on thread-pool threads, like a real clock. The caller therefore never runs
    /// the code that waited for them, and has to wait for its result.
    /// </summary>
    /// <param name="time">The elapsed time.</param>
    /// <returns>Whether at least one timer became due.</returns>
    public bool Advance(TimeSpan time)
    {
        ManualTimer[] due;
        lock (_lock)
        {
            _now += time.Ticks;
            due = [.. _armed.Where(timer => timer.DueAt <= _now).OrderBy(timer => timer.DueAt)];
            _armed.RemoveAll(due.Contains);
        }

        foreach (ManualTimer timer in due) ThreadPool.QueueUserWorkItem(_ => timer.Callback());
        return due.Length > 0;
    }

    /// <summary>Waits until code on another thread sleeps on a timer that was created after a known point.</summary>
    /// <param name="createdBefore">The number of timers that already existed at that point.</param>
    /// <returns>A task that completes when such a timer is armed. It fails after the general test timeout.</returns>
    public async Task WaitForNewTimerAsync(int createdBefore)
    {
        long started = Stopwatch.GetTimestamp();
        while (true)
        {
            lock (_lock) if (_created > createdBefore && _armed.Count > 0) return;
            Assert.True(Stopwatch.GetElapsedTime(started) < AudioProcessingFixture.Timeout, "No timer was started.");
            await Task.Delay(PollInterval);
        }
    }

    /// <summary>One timer of the enclosing clock.</summary>
    /// <param name="owner">The clock.</param>
    /// <param name="callback">The work to run when the timer is due.</param>
    private sealed class ManualTimer(ManualTimeProvider owner, Action callback) : ITimer
    {
        /// <summary>Gets the work to run when the timer is due.</summary>
        public Action Callback { get; } = callback;

        /// <summary>Gets the timestamp at which the timer fires.</summary>
        public long DueAt { get; private set; }

        /// <summary>Sets a new due time, or stops the timer when it is infinite.</summary>
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner._lock)
            {
                owner._armed.Remove(this);
                if (dueTime == Timeout.InfiniteTimeSpan) return true;
                if (dueTime > TimeSpan.Zero)
                {
                    DueAt = owner._now + dueTime.Ticks;
                    owner._armed.Add(this);
                    return true;
                }
            }

            ThreadPool.QueueUserWorkItem(_ => Callback());
            return true;
        }

        /// <summary>Stops the timer.</summary>
        public void Dispose() { lock (owner._lock) owner._armed.Remove(this); }

        /// <summary>Stops the timer.</summary>
        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
