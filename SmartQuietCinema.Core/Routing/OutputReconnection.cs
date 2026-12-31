using SmartQuietCinema.Core.Models;

namespace SmartQuietCinema.Core.Routing
{
    /// <summary>
    /// One waiting period for a lost output: how much time is left, when to look for the output again, and whether the wait was canceled.
    /// </summary>
    /// <param name="output">The output that disappeared. It is recognized by its opaque ID only.</param>
    /// <param name="startedAt">The timestamp of <paramref name="time"/> at which the waiting period began.</param>
    /// <param name="time">The clock. Its timestamps are monotonic, so changing the system time does not change the period.</param>
    internal sealed class OutputReconnection(AudioOutputDevice output, long startedAt, TimeProvider time) : EndpointWatch(time)
    {
        /// <summary>How long the application reconnects by itself. A longer period could surprise the user with sound they no longer expect.</summary>
        public static readonly TimeSpan Window = TimeSpan.FromSeconds(30);

        /// <summary>Longest wait for a change notification while the output is absent. It only covers a notification that never arrived.</summary>
        public static readonly TimeSpan MissedNotificationInterval = TimeSpan.FromSeconds(5);

        /// <summary>Gets the lost output.</summary>
        public AudioOutputDevice Output { get; } = output;

        /// <summary>Gets when the waiting period began.</summary>
        public long StartedAt { get; } = startedAt;

        /// <summary>Gets the time left, or zero when the period is over.</summary>
        public TimeSpan Remaining
        {
            get
            {
                TimeSpan remaining = Window - Time.GetElapsedTime(StartedAt);
                return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
            }
        }

        /// <summary>Waits before the next attempt, but not beyond the end of the period.</summary>
        /// <returns>A task that completes when the attempt may begin, or is canceled by <see cref="EndpointWatch.Cancel"/>.</returns>
        public override Task PauseAsync() => Task.Delay(Limit(RetryInterval), Time, Token);

        /// <summary>Waits for a change, the end of the period, or <see cref="MissedNotificationInterval"/>.</summary>
        /// <returns>A task that completes when the output should be checked, or is canceled by <see cref="EndpointWatch.Cancel"/>.</returns>
        public override async Task WaitForChangeAsync()
        {
            using ITimer timer = Time.CreateTimer(_ => Signal(), null, Limit(MissedNotificationInterval), Timeout.InfiniteTimeSpan);
            await base.WaitForChangeAsync().ConfigureAwait(false);
        }

        /// <summary>Shortens a wait that would exceed the period.</summary>
        /// <param name="interval">The intended wait.</param>
        /// <returns>The interval, or the remaining time when that is shorter.</returns>
        private TimeSpan Limit(TimeSpan interval)
        {
            TimeSpan remaining = Remaining;
            return remaining < interval ? remaining : interval;
        }
    }
}
