namespace SmartQuietCinema.Tests
{
    /// <summary>
    /// Generates deterministic 48 kHz stereo signals for the correction intensity tests.
    /// </summary>
    /// <remarks>
    /// The named signals are the inputs of the recorded reference hashes in <see cref="CorrectionIntensityBaselineTests"/>.
    /// Changing a generator invalidates those hashes, so add a new signal instead of changing an existing one.
    /// The noise uses its own generator because the sequence must not depend on the .NET version.
    /// </remarks>
    internal static class DspReferenceSignals
    {
        internal const int SampleRate = 48000;
        internal const int Channels = 2;

        /// <summary>Builds one of the named reference inputs.</summary>
        /// <param name="name">The name used in the reference hash table.</param>
        /// <returns>Interleaved stereo samples.</returns>
        internal static float[] Create(string name)
        {
            switch (name)
            {
                case "whisper from the first frame":
                    return Mix(Noise(2.0, -60, 9), Speech(2.0, -45, 3));

                case "steady levels":
                    return Join(Noise(1.0, -65, 1), Tone(1.0, -45), Tone(1.0, -25), Tone(1.0, -10), Noise(1.0, -4, 2), Tone(1.0, -35));

                case "silence and quiet starts":
                    return Join(new float[FrameCount(0.5) * Channels], Speech(1.0, -40, 4), new float[FrameCount(1.0) * Channels], Speech(1.0, -25, 5), Constant(0.5, 1e-30f), Constant(0.5, 1e-41f));

                case "isolated and repeated impacts":
                    float[] impacts = Mix(Noise(4.0, -60, 6), Speech(4.0, -40, 7));
                    double[] times = [0.5, 1.3, 1.45, 1.7, 2.1, 3.2];
                    float[] peaks = [0.9f, 0.5f, 0.8f, 0.3f, 0.15f, 0.95f];
                    for (int i = 0; i < times.Length; i++) AddImpact(impacts, times[i], peaks[i], 0.08, (uint)(20 + i));
                    return impacts;

                case "different stereo channels":
                    float[] left = Mix(Speech(3.0, -38, 8), Tone(3.0, -50));
                    float[] right = Noise(3.0, -28, 10);
                    AddImpact(right, 1.5, 0.85f, 0.2, 30);
                    var stereo = new float[left.Length];
                    for (int i = 0; i < stereo.Length; i++) stereo[i] = i % Channels == 0 ? left[i] : right[i];
                    // The last second carries signal in one channel only.
                    for (int i = FrameCount(2.0) * Channels; i < stereo.Length; i += Channels) stereo[i] = 0.0f;
                    return stereo;

                case "peaks above full scale":
                    float[] peaksAboveFullScale = Join(Tone(0.5, -30), Tone(1.0, 3), Noise(1.0, -1, 11), Tone(0.5, -42));
                    peaksAboveFullScale[FrameCount(0.25) * Channels] = float.NaN;
                    peaksAboveFullScale[FrameCount(0.75) * Channels + 1] = float.PositiveInfinity;
                    return peaksAboveFullScale;

                default:
                    throw new ArgumentOutOfRangeException(nameof(name));
            }
        }

        /// <summary>Generates a 220 Hz tone, identical in both channels.</summary>
        /// <param name="seconds">The duration.</param>
        /// <param name="rmsDb">The RMS level in dBFS.</param>
        /// <returns>Interleaved stereo samples.</returns>
        internal static float[] Tone(double seconds, double rmsDb)
        {
            const double FrequencyHz = 220.0;
            double amplitude = Linear(rmsDb) * Math.Sqrt(2.0);
            return Generate(seconds, frame => amplitude * Math.Sin(2.0 * Math.PI * FrequencyHz * frame / SampleRate));
        }

        /// <summary>
        /// Generates a square wave whose absolute value never changes. The level detector settles exactly at that value, so
        /// the settled gain can be compared with the gain curve without detector ripple.
        /// </summary>
        /// <param name="seconds">The duration.</param>
        /// <param name="levelDb">The level in dBFS, which is both the RMS level and the peak.</param>
        /// <returns>Interleaved stereo samples.</returns>
        internal static float[] Square(double seconds, double levelDb)
        {
            const int HalfPeriodFrames = 48;
            double amplitude = Linear(levelDb);
            return Generate(seconds, frame => frame / HalfPeriodFrames % 2 == 0 ? amplitude : -amplitude);
        }

        /// <summary>Generates slightly low-passed noise, identical in both channels.</summary>
        /// <param name="seconds">The duration.</param>
        /// <param name="rmsDb">The RMS level in dBFS over the whole duration.</param>
        /// <param name="seed">Selects the noise sequence.</param>
        /// <returns>Interleaved stereo samples.</returns>
        internal static float[] Noise(double seconds, double rmsDb, uint seed)
        {
            const double Smoothing = 0.6;
            var values = new double[FrameCount(seconds)];
            uint state = seed * 2654435761u + 1u;
            double value = 0.0, power = 0.0;
            for (int frame = 0; frame < values.Length; frame++)
            {
                value = Smoothing * value + NextUniform(ref state) + NextUniform(ref state) + NextUniform(ref state);
                values[frame] = value;
                power += value * value;
            }

            double scale = Linear(rmsDb) / Math.Sqrt(power / values.Length);
            return Generate(seconds, frame => values[frame] * scale);
        }

        /// <summary>Generates noise with a syllable-like envelope of eight level peaks per second.</summary>
        /// <param name="seconds">The duration.</param>
        /// <param name="rmsDb">The approximate RMS level in dBFS.</param>
        /// <param name="seed">Selects the noise sequence.</param>
        /// <returns>Interleaved stereo samples.</returns>
        internal static float[] Speech(double seconds, double rmsDb, uint seed)
        {
            const double EnvelopeHz = 4.0;
            float[] noise = Noise(seconds, rmsDb, seed);
            // The factor 1.2 compensates the level lost to the envelope, whose RMS is about 0.8.
            return Generate(seconds, frame => noise[frame * Channels] * 1.2 * (0.35 + 0.65 * Math.Abs(Math.Sin(Math.PI * EnvelopeHz * frame / SampleRate))));
        }

        /// <summary>Generates the same value in every sample, for example a value close to the smallest representable one.</summary>
        /// <param name="seconds">The duration.</param>
        /// <param name="value">The sample value.</param>
        /// <returns>Interleaved stereo samples.</returns>
        internal static float[] Constant(double seconds, float value)
        {
            var samples = new float[FrameCount(seconds) * Channels];
            Array.Fill(samples, value);
            return samples;
        }

        /// <summary>Adds a decaying noise burst to both channels. Its first frame carries the peak.</summary>
        /// <param name="samples">Interleaved stereo samples changed in place.</param>
        /// <param name="seconds">The start of the impact.</param>
        /// <param name="peak">The absolute peak of the impact alone.</param>
        /// <param name="decaySeconds">The time constant of the exponential decay.</param>
        /// <param name="seed">Selects the noise sequence.</param>
        internal static void AddImpact(float[] samples, double seconds, float peak, double decaySeconds, uint seed)
        {
            uint state = seed * 2654435761u + 1u;
            int start = FrameCount(seconds);
            for (int frame = 0; (start + frame) * Channels < samples.Length; frame++)
            {
                double shape = frame == 0 ? 1.0 : NextUniform(ref state);
                float value = (float)(peak * shape * Math.Exp(-frame / (decaySeconds * SampleRate)));
                for (int channel = 0; channel < Channels; channel++) samples[(start + frame) * Channels + channel] += value;
            }
        }

        /// <summary>Adds signals of equal length sample by sample.</summary>
        /// <param name="signals">The signals.</param>
        /// <returns>A new buffer.</returns>
        internal static float[] Mix(params float[][] signals)
        {
            var mixed = new float[signals[0].Length];
            foreach (float[] signal in signals)
                for (int i = 0; i < mixed.Length; i++) mixed[i] += signal[i];
            return mixed;
        }

        /// <summary>Appends signals to each other.</summary>
        /// <param name="signals">The signals in playback order.</param>
        /// <returns>A new buffer.</returns>
        internal static float[] Join(params float[][] signals) => [.. signals.SelectMany(signal => signal)];

        /// <summary>Converts a duration to frames.</summary>
        /// <param name="seconds">The duration.</param>
        /// <returns>The rounded number of frames.</returns>
        internal static int FrameCount(double seconds) => (int)Math.Round(seconds * SampleRate);

        /// <summary>Converts dBFS to linear amplitude.</summary>
        /// <param name="db">The level in dBFS.</param>
        /// <returns>The amplitude relative to full scale.</returns>
        internal static double Linear(double db) => Math.Pow(10.0, db / 20.0);

        /// <summary>Writes a mono function of the frame number to both channels.</summary>
        /// <param name="seconds">The duration.</param>
        /// <param name="value">Returns the sample for a frame number.</param>
        /// <returns>Interleaved stereo samples.</returns>
        private static float[] Generate(double seconds, Func<int, double> value)
        {
            var samples = new float[FrameCount(seconds) * Channels];
            for (int i = 0; i < samples.Length; i++) samples[i] = i % Channels == 0 ? (float)value(i / Channels) : samples[i - 1];
            return samples;
        }

        /// <summary>Advances a 32-bit linear congruential generator with the multiplier and increment from Numerical Recipes.</summary>
        /// <param name="state">The generator state.</param>
        /// <returns>A value from −1 (inclusive) to 1 (exclusive).</returns>
        private static double NextUniform(ref uint state)
        {
            state = state * 1664525u + 1013904223u;
            return state / 2147483648.0 - 1.0;
        }
    }
}
