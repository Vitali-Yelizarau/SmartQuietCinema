
using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Core.DSP
{
    /// <summary>
    /// Applies adaptive bidirectional dynamic range processing
    /// to interleaved floating-point audio samples.
    /// </summary>
    /// <remarks>
    /// Quiet signals are amplified, loud signals are attenuated,
    /// and signals within the neutral range remain unchanged
    /// after the gain has settled.
    ///
    /// Gain transitions are smoothed to avoid abrupt changes.
    /// The processor preserves its state between audio buffers.
    /// The correction intensity only scales the target gain in decibels. The level detector and all time constants stay the same.
    ///
    /// This implementation does not provide peak limiting
    /// or guarantee protection against clipping.
    /// </remarks>
    public sealed class AdaptiveDynamicsProcessor : IAudioProcessor
    {
        private const double DetectorAttackMs = 10.0;
        private const double DetectorReleaseMs = 100.0;

        private const double GainReductionAttackMs = 5.0;
        private const double GainRecoveryReleaseMs = 150.0;

        private const double DecibelFactor = 20.0;

        private readonly AudioLevelDetector _levelDetector;
        private readonly AdaptiveGainCurve _gainCurve;

        private double _currentLinearGain = 1.0;
        private readonly SamplePeakLimiter _peakLimiter = new();

        // Gain and limiter of the default intensity, tracked for the peak alone. They let the transient detection ignore the selected intensity.
        private double _referenceLinearGain = 1.0;
        private readonly SamplePeakLimiter _referencePeakLimiter = new();

        /// <summary>
        /// Gets the currently applied gain in decibels.
        /// </summary>
        public double CurrentGainDb => DecibelFactor * Math.Log10(_currentLinearGain);

        /// <summary>
        /// Initializes a new adaptive dynamics processor.
        /// </summary>
        public AdaptiveDynamicsProcessor()
        {
            _levelDetector = new AudioLevelDetector(DetectorAttackMs, DetectorReleaseMs);

            _gainCurve = new AdaptiveGainCurve();
        }

        /// <summary>
        /// Applies adaptive gain to interleaved audio samples.
        /// The input buffer is modified in place.
        /// </summary>
        /// <param name="samples">
        /// Interleaved 32-bit floating-point audio samples.
        /// </param>
        /// <param name="channels">
        /// Number of audio channels.
        /// </param>
        /// <param name="sampleRate">
        /// Sample rate in Hertz.
        /// </param>
        public void Process(Span<float> samples, int channels, int sampleRate) => Process(samples, channels, sampleRate, default, default);

        /// <summary>
        /// Applies adaptive gain with a correction intensity for every frame and reports the frame peaks that the default
        /// intensity would have produced.
        /// </summary>
        /// <remarks>
        /// All channels share one gain, so the largest input sample is also the largest output sample. The gain and the limiter of the
        /// default intensity are therefore needed for one value per frame only, not for a second copy of the signal. At the default
        /// intensity the reported peaks equal the processed peaks exactly.
        /// </remarks>
        /// <param name="samples">Interleaved samples, modified in place.</param>
        /// <param name="channels">Number of audio channels.</param>
        /// <param name="sampleRate">Sample rate in Hertz.</param>
        /// <param name="intensityPercent">One intensity per frame, or an empty span for the default intensity.</param>
        /// <param name="referencePeaks">Receives one peak per frame, or an empty span if they are not needed.</param>
        internal void Process(Span<float> samples, int channels, int sampleRate, ReadOnlySpan<double> intensityPercent, Span<float> referencePeaks)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);

            if (samples.Length % channels != 0) throw new ArgumentException("The buffer length must be divisible by the channel count.", nameof(samples));

            const double MillisecondsPerSecond = 1000.0;
            const double DecibelBase = 10.0;

            // Calculate smoothing coefficients once per buffer.
            double attackCoefficient = Math.Exp(-MillisecondsPerSecond / (GainReductionAttackMs * sampleRate));

            double releaseCoefficient = Math.Exp(-MillisecondsPerSecond / (GainRecoveryReleaseMs * sampleRate));

            // Process complete audio frames to preserve
            // channel synchronization.
            for (int i = 0, frameIndex = 0; i < samples.Length; i += channels, frameIndex++)
            {
                ReadOnlySpan<float> frame = samples.Slice(i, channels);

                // Analyze the original frame before modification.
                double detectedLevel = _levelDetector.AnalyzeFrame(frame, sampleRate);

                // Convert the measured linear amplitude to dBFS.
                double levelDb = detectedLevel > 0 ? DecibelFactor * Math.Log10(detectedLevel) : double.NegativeInfinity;

                // Calculate the desired gain adjustment for the default and for the selected intensity.
                double intensity = intensityPercent.IsEmpty ? CorrectionIntensity.DefaultPercent : intensityPercent[frameIndex];
                double referenceTargetGain = Math.Pow(DecibelBase, _gainCurve.CalculateTargetGainDb(levelDb) / DecibelFactor);
                double targetLinearGain = intensity == CorrectionIntensity.DefaultPercent ? referenceTargetGain : Math.Pow(DecibelBase, _gainCurve.CalculateTargetGainDb(levelDb, intensity) / DecibelFactor);

                _referenceLinearGain = SmoothGain(_referenceLinearGain, referenceTargetGain, attackCoefficient, releaseCoefficient);
                _currentLinearGain = SmoothGain(_currentLinearGain, targetLinearGain, attackCoefficient, releaseCoefficient);

                float referencePeak = LimitReferencePeak(frame, sampleRate);
                if (!referencePeaks.IsEmpty) referencePeaks[frameIndex] = referencePeak;

                // Apply the same gain to every channel in the frame.
                for (int channel = 0; channel < channels; channel++)
                {
                    samples[i + channel] = (float)(samples[i + channel] * _currentLinearGain);
                }

                // Protect the processed frame from sample-level overshoot.
                _peakLimiter.ProcessFrame(samples.Slice(i, channels), sampleRate);
            }
        }

        /// <summary>Moves a gain toward its target. Reduces it quickly, but recovers more slowly.</summary>
        /// <param name="gain">The current linear gain.</param>
        /// <param name="target">The target linear gain.</param>
        /// <param name="attackCoefficient">Smoothing coefficient for a falling gain.</param>
        /// <param name="releaseCoefficient">Smoothing coefficient for a rising gain.</param>
        /// <returns>The gain for the current frame.</returns>
        private static double SmoothGain(double gain, double target, double attackCoefficient, double releaseCoefficient)
        {
            double coefficient = target < gain ? attackCoefficient : releaseCoefficient;
            return target + coefficient * (gain - target);
        }

        /// <summary>Calculates the peak of one frame after the gain and the limiter of the default intensity.</summary>
        /// <param name="frame">The unprocessed frame.</param>
        /// <param name="sampleRate">Sample rate in Hertz.</param>
        /// <returns>The absolute peak. Samples that the output limiter replaces by silence do not count.</returns>
        private float LimitReferencePeak(ReadOnlySpan<float> frame, int sampleRate)
        {
            float peak = 0.0f;
            foreach (float sample in frame)
            {
                // The same rounding to float as in the output path keeps both peaks identical at the default intensity.
                float amplified = Math.Abs((float)(sample * _referenceLinearGain));
                if (float.IsFinite(amplified)) peak = Math.Max(peak, amplified);
            }

            _referencePeakLimiter.ProcessFrame(new Span<float>(ref peak), sampleRate);
            return peak;
        }

        /// <summary>
        /// Resets the detector and gain smoothing state.
        /// </summary>
        public void Reset()
        {
            _levelDetector.Reset();
            _peakLimiter.Reset();
            _referencePeakLimiter.Reset();
            _currentLinearGain = 1.0;
            _referenceLinearGain = 1.0;
        }
    }
}
