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
    /// A changed <see cref="CorrectionIntensity"/> is picked up at the next slice and applied as a linear transition over the following
    /// frames. Buffers, envelopes and the delay continue unchanged. The first processed frame already uses the selected intensity.
    /// One instance holds continuous state for one stream and must not be shared between sessions.
    /// </remarks>
    public sealed class SmartQuietCinemaDspChain : IAudioProcessor
    {
        /// <summary>
        /// Time for a change over the whole intensity range; smaller changes take proportionally less. The sound follows the slider without
        /// a noticeable wait, while every slider event is spread over many frames. A much shorter time lets each event become a gain step.
        /// </summary>
        internal const double FullIntensityRangeMilliseconds = 300.0;

        private readonly AdaptiveDynamicsProcessor _dynamics = new();
        private readonly LookaheadTransientController _transientController = new();
        private readonly CorrectionIntensity _intensity;
        private readonly float[] _original;
        private readonly double[] _intensityPercent;
        private readonly float[] _referencePeaks;

        // Null until the first slice, which starts at the selected intensity without a transition.
        private double? _currentPercent;

        /// <summary>Preallocates the original-frame copy and the per-frame intensity data.</summary>
        /// <param name="maximumSliceSamples">Samples processed per slice; longer blocks are split, so this bounds memory, not block size.</param>
        /// <param name="intensity">The intensity shared with the user interface, or null for the default intensity.</param>
        public SmartQuietCinemaDspChain(int maximumSliceSamples, CorrectionIntensity? intensity = null)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumSliceSamples);
            _intensity = intensity ?? new CorrectionIntensity();
            _original = new float[maximumSliceSamples];
            // A slice holds at most one frame per sample.
            _intensityPercent = new double[maximumSliceSamples];
            _referencePeaks = new float[maximumSliceSamples];
        }

        /// <summary>Gets the lookahead delay in frames once the first block configured the format, otherwise zero.</summary>
        public int LatencyFrames => _transientController.LatencyFrames;

        /// <summary>Gets the intensity applied to the last processed frame, or null before the first one. For tests of the transition.</summary>
        internal double? CurrentIntensityPercent => _currentPercent;

        /// <summary>Gets the attenuation of the transient stage after the last processed frame in decibels. For tests of false detections.</summary>
        internal double CurrentTransientReductionDb => _transientController.CurrentReductionDb;

        /// <summary>
        /// Processes complete interleaved frames in place with continuous state across calls.
        /// </summary>
        /// <param name="samples">Interleaved frames replaced by the processed, delayed output.</param>
        /// <param name="channels">Channels per frame.</param>
        /// <param name="sampleRate">Sample rate in Hertz.</param>
        public void Process(Span<float> samples, int channels, int sampleRate)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
            if (samples.Length % channels != 0) throw new ArgumentException("The buffer must contain complete audio frames.", nameof(samples));
            // Slices must hold whole frames so both stages keep channel alignment at slice boundaries.
            int sliceSamples = _original.Length - _original.Length % channels;
            if (sliceSamples == 0) throw new ArgumentException("The preallocated slice is smaller than one frame.", nameof(channels));

            for (int offset = 0; offset < samples.Length; offset += sliceSamples)
            {
                Span<float> slice = samples.Slice(offset, Math.Min(sliceSamples, samples.Length - offset));
                Span<float> original = _original.AsSpan(0, slice.Length);
                slice.CopyTo(original);
                Span<double> intensity = _intensityPercent.AsSpan(0, slice.Length / channels);
                Span<float> referencePeaks = _referencePeaks.AsSpan(0, intensity.Length);
                AdvanceIntensity(intensity, sampleRate);
                _dynamics.Process(slice, channels, sampleRate, intensity, referencePeaks);
                _transientController.Process(slice, original, channels, sampleRate, intensity, referencePeaks);
            }
        }

        /// <summary>
        /// Writes the intensity of every frame of a slice, moving from the current value toward the selected one at a constant rate.
        /// A new selection during a transition continues from the value reached so far.
        /// </summary>
        /// <param name="percents">Receives one intensity per frame.</param>
        /// <param name="sampleRate">Sample rate in Hertz.</param>
        private void AdvanceIntensity(Span<double> percents, int sampleRate)
        {
            const double MillisecondsPerSecond = 1000.0;
            double target = _intensity.Percent;
            double current = _currentPercent ?? target;
            double step = (CorrectionIntensity.MaximumPercent - CorrectionIntensity.MinimumPercent) * MillisecondsPerSecond / (FullIntensityRangeMilliseconds * sampleRate);
            for (int frame = 0; frame < percents.Length; frame++)
            {
                // Stopping at the target reaches it exactly, so the default intensity reproduces the accepted processing again.
                current = current < target ? Math.Min(current + step, target) : Math.Max(current - step, target);
                percents[frame] = current;
            }

            _currentPercent = current;
        }
    }
}
