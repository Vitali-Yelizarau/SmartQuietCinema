using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Core.DSP
{
    /// <summary>
    /// Runs the existing SmartQuietCinema processing order as one in-place processor:
    /// <see cref="AdaptiveDynamicsProcessor"/> (with its sample peak limiter) followed by
    /// <see cref="LookaheadTransientController"/> guided by the unprocessed frames.
    /// </summary>
    /// <remarks>
    /// This is the same order and the same original-frame guidance used by the Windows capture diagnostics and by the
    /// Offline Audio Test Bench, packaged so a routing session can use it through <see cref="IAudioProcessor"/>.
    /// The original frames are copied into a buffer preallocated at construction; blocks longer than that buffer are
    /// processed in consecutive slices, so processing never allocates after the first call for a format.
    /// The output is delayed by <see cref="LatencyFrames"/>, as with the transient controller alone.
    /// One instance holds continuous state for one stream and must not be shared between sessions.
    /// </remarks>
    public sealed class SmartQuietCinemaDspChain : IAudioProcessor
    {
        private readonly AdaptiveDynamicsProcessor _dynamics = new();
        private readonly LookaheadTransientController _transientController = new();
        private readonly float[] _original;

        /// <summary>Preallocates the original-frame copy.</summary>
        /// <param name="maximumSliceSamples">Samples processed per slice; longer blocks are split, so this bounds memory, not block size.</param>
        public SmartQuietCinemaDspChain(int maximumSliceSamples)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumSliceSamples);
            _original = new float[maximumSliceSamples];
        }

        /// <summary>Gets the lookahead delay in frames once the first block configured the format, otherwise zero.</summary>
        public int LatencyFrames => _transientController.LatencyFrames;

        /// <summary>
        /// Processes complete interleaved frames in place with continuous state across calls.
        /// </summary>
        /// <param name="samples">Interleaved frames replaced by the processed, delayed output.</param>
        /// <param name="channels">Channels per frame.</param>
        /// <param name="sampleRate">Sample rate in Hertz.</param>
        public void Process(Span<float> samples, int channels, int sampleRate)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
            if (samples.Length % channels != 0) throw new ArgumentException("The buffer must contain complete audio frames.", nameof(samples));
            // Slices must hold whole frames so both stages keep channel alignment at slice boundaries.
            int sliceSamples = _original.Length - _original.Length % channels;
            if (sliceSamples == 0) throw new ArgumentException("The preallocated slice is smaller than one frame.", nameof(channels));

            for (int offset = 0; offset < samples.Length; offset += sliceSamples)
            {
                Span<float> slice = samples.Slice(offset, Math.Min(sliceSamples, samples.Length - offset));
                Span<float> original = _original.AsSpan(0, slice.Length);
                slice.CopyTo(original);
                _dynamics.Process(slice, channels, sampleRate);
                _transientController.Process(slice, original, channels, sampleRate);
            }
        }
    }
}
