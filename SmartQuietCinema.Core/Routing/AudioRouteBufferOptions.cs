namespace SmartQuietCinema.Core.Routing
{
    /// <summary>
    /// Sizes the processed-audio FIFO between capture and playback. All values are frames at the route sample rate.
    /// </summary>
    /// <param name="CapacityFrames">Maximum buffered processed frames. Frames arriving while the FIFO is full are dropped and counted.</param>
    /// <param name="PrefillFrames">
    /// Buffered frames required before playback leaves silence, both at startup and after every underflow.
    /// This sets the nominal FIFO latency.
    /// </param>
    /// <param name="ProcessingChunkFrames">Size of the preallocated DSP scratch block; longer capture packets are processed in several chunks.</param>
    /// <remarks>
    /// The defaults from <see cref="ForSampleRate"/> assume the 10 ms shared-mode engine period observed on both lab endpoints:
    /// <list type="bullet">
    /// <item>Prefill 30 ms = three engine periods. Capture delivery may arrive in bursts, so one or two late packets must not empty
    /// the FIFO. A larger value adds latency one-for-one; a smaller value makes underflows more likely.</item>
    /// <item>Capacity 120 ms = twelve periods, leaving 90 ms above the prefill level for bursts and for a capture clock that runs
    /// faster than the playback clock. At a 100 ppm mismatch that headroom fills in about 15 minutes.</item>
    /// <item>Processing chunk 20 ms = two periods, so a normal 10 ms packet is processed in one call without splitting.</item>
    /// </list>
    /// </remarks>
    public sealed record AudioRouteBufferOptions(int CapacityFrames, int PrefillFrames, int ProcessingChunkFrames)
    {
        private const int DefaultCapacityMilliseconds = 120;
        private const int DefaultPrefillMilliseconds = 30;
        private const int DefaultProcessingChunkMilliseconds = 20;
        private const int MillisecondsPerSecond = 1000;

        /// <summary>Creates the documented default sizes for a sample rate.</summary>
        /// <param name="sampleRate">The route sample rate in Hertz.</param>
        /// <returns>Validated options.</returns>
        public static AudioRouteBufferOptions ForSampleRate(int sampleRate)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
            var options = new AudioRouteBufferOptions(ToFrames(DefaultCapacityMilliseconds, sampleRate), ToFrames(DefaultPrefillMilliseconds, sampleRate), ToFrames(DefaultProcessingChunkMilliseconds, sampleRate));
            options.Validate();
            return options;
        }

        /// <summary>Rejects sizes that cannot hold audio or that leave no headroom above the prefill level.</summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when a size is not positive or the prefill is not below the capacity.</exception>
        public void Validate()
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(CapacityFrames);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(PrefillFrames);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ProcessingChunkFrames);
            // A prefill equal to the capacity would make every burst above the target an overflow.
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(PrefillFrames, CapacityFrames);
        }

        /// <summary>Converts milliseconds to whole frames, rounding up so short durations never become zero.</summary>
        /// <param name="milliseconds">A duration in milliseconds.</param>
        /// <param name="sampleRate">The sample rate in Hertz.</param>
        /// <returns>The duration in frames.</returns>
        private static int ToFrames(int milliseconds, int sampleRate) => (int)Math.Ceiling((double)milliseconds * sampleRate / MillisecondsPerSecond);
    }
}
