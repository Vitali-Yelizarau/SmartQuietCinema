namespace SmartQuietCinema.Platform.Windows.Routing
{
    /// <summary>
    /// Guarantees that no forwarded audio callback is running once <see cref="CloseAsync"/> completes,
    /// independently of when the native WASAPI worker thread actually exits.
    /// </summary>
    /// <remarks>
    /// A callback first increments the in-flight count and then checks the open flag; closing first clears the flag and then
    /// waits for the count to reach zero. Both sides use full fences, so a callback either sees the gate closed or is counted
    /// before the closer reads the count. Callbacks never wait on the gate, and closing only waits for callbacks that are
    /// already inside the forwarded code, which return without blocking.
    /// </remarks>
    internal sealed class CallbackGate
    {
        private const int DrainPollMilliseconds = 1;

        private int _open;
        private int _inFlight;

        /// <summary>Allows callbacks to be forwarded.</summary>
        public void Open() => Interlocked.Exchange(ref _open, 1);

        /// <summary>Registers a callback; when it returns true the caller must call <see cref="Exit"/> after forwarding.</summary>
        /// <returns>Whether the gate is open and the callback may forward audio.</returns>
        public bool TryEnter()
        {
            Interlocked.Increment(ref _inFlight);
            if (Volatile.Read(ref _open) == 1) return true;
            Interlocked.Decrement(ref _inFlight);
            return false;
        }

        /// <summary>Ends a callback registered by a successful <see cref="TryEnter"/>.</summary>
        public void Exit() => Interlocked.Decrement(ref _inFlight);

        /// <summary>Closes the gate and waits asynchronously until registered callbacks have returned.</summary>
        /// <returns>A task that completes when no forwarded callback is running.</returns>
        public async Task CloseAsync()
        {
            Interlocked.Exchange(ref _open, 0);
            while (Volatile.Read(ref _inFlight) != 0) await Task.Delay(DrainPollMilliseconds).ConfigureAwait(false);
        }
    }
}
