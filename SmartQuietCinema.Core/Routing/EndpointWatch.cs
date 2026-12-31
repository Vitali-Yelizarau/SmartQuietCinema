using System.Threading.Channels;

namespace SmartQuietCinema.Core.Routing
{
    /// <summary>
    /// Lets one background task sleep until the audio endpoints change. It opens no device and decides nothing, so
    /// <see cref="AudioProcessingController"/> stays the only owner of the route and the default outputs.
    /// </summary>
    /// <param name="time">The clock of the pauses.</param>
    internal class EndpointWatch(TimeProvider time)
    {
        /// <summary>
        /// Pause before every attempt. A returning device reports several changes and can be listed before it is usable, so an attempt waits for
        /// it to settle, and a device that fails repeatedly gets a limited number of attempts per time.
        /// </summary>
        public static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(1);

        private readonly CancellationTokenSource _cancellation = new();
        // Holds at most one signal, so writing never blocks a notification thread and a burst of notifications causes one check.
        private readonly Channel<bool> _changes = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

        /// <summary>Gets the token that ends every wait and an attempt in progress.</summary>
        public CancellationToken Token => _cancellation.Token;

        /// <summary>Gets the clock.</summary>
        protected TimeProvider Time { get; } = time;

        /// <summary>Ends the watch permanently. A canceled watch cannot change anything anymore.</summary>
        public void Cancel() => _cancellation.Cancel();

        /// <summary>Asks for a new check. Never blocks and can be called from any thread, also after the watch ended.</summary>
        public void Signal() => _changes.Writer.TryWrite(true);

        /// <summary>Waits before the next attempt.</summary>
        /// <returns>A task that completes when the attempt may begin, or is canceled by <see cref="Cancel"/>.</returns>
        public virtual Task PauseAsync() => Task.Delay(RetryInterval, Time, Token);

        /// <summary>
        /// Sleeps until <see cref="Signal"/>. A signal that arrived since the last wait counts, so a change during an attempt is not lost.
        /// </summary>
        /// <returns>A task that completes when the endpoints should be checked, or is canceled by <see cref="Cancel"/>.</returns>
        public virtual async Task WaitForChangeAsync() => await _changes.Reader.ReadAsync(Token).ConfigureAwait(false);
    }
}
