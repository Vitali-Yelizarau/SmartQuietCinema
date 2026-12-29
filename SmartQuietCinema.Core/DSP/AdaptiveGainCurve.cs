
namespace SmartQuietCinema.Core.DSP
{
    /// <summary>
    /// Calculates the target gain for adaptive
    /// bidirectional audio dynamics processing.
    /// </summary>
    /// <remarks>
    /// Quiet signals may be amplified, loud signals
    /// may be attenuated, and signals within the
    /// comfortable range remain unchanged.
    ///
    /// This class only calculates target gain.
    /// It does not modify audio samples or smooth
    /// gain transitions.
    /// </remarks>
    public sealed class AdaptiveGainCurve
    {
        // Initial experimental noise floor in dBFS, the same at every correction intensity.
        private const double NoiseFloorDb = -70.0;

        /// <summary>The accepted curve, used at the default correction intensity.</summary>
        private static readonly CurveShape AcceptedShape = new(MaximumBoostLevelDb: -50.0, QuietNeutralLevelDb: -30.0, LoudThresholdDb: -20.0, MaximumBoostDb: 12.0, MaximumAttenuationDb: 18.0);

        /// <summary>
        /// The curve at 100 percent intensity, accepted for the prototype by subjective listening in VMware. Its boost rises from the noise floor
        /// with the same slope as the accepted curve (15 dB over 25 dB and 12 dB over 20 dB), so levels up to -50 dBFS are never boosted
        /// more than at the default intensity. Changing one of the two boost values alone removes this protection of background noise.
        /// </summary>
        private static readonly CurveShape StrongestShape = new(MaximumBoostLevelDb: -45.0, QuietNeutralLevelDb: -28.0, LoudThresholdDb: -24.0, MaximumBoostDb: 15.0, MaximumAttenuationDb: 22.0);

        private const double CompressionRatio = 4.0;
        private const double LoudOutputHeadroomDb = 1.0;

        /// <summary>The points of one gain curve: levels in dBFS and gains in decibels.</summary>
        private readonly record struct CurveShape(double MaximumBoostLevelDb, double QuietNeutralLevelDb, double LoudThresholdDb, double MaximumBoostDb, double MaximumAttenuationDb);

        /// <summary>
        /// Calculates the desired gain adjustment for a correction intensity by interpolating between no correction, the accepted
        /// curve and the strongest curve in decibels.
        /// </summary>
        /// <remarks>
        /// The interpolation keeps the order of output levels: at every intensity a louder steady input stays at least as loud as a
        /// quieter one. Scaling the accepted gain beyond 100 percent of its value would reverse that order.
        /// </remarks>
        /// <param name="signalLevelDb">The detected signal level in dBFS. Negative infinity represents silence.</param>
        /// <param name="intensityPercent">The correction intensity from 0 to 100 percent, fractional during a transition.</param>
        /// <returns>The gain in decibels, exactly the accepted gain at the default intensity.</returns>
        public double CalculateTargetGainDb(double signalLevelDb, double intensityPercent)
        {
            if (!(intensityPercent >= CorrectionIntensity.MinimumPercent && intensityPercent <= CorrectionIntensity.MaximumPercent)) throw new ArgumentOutOfRangeException(nameof(intensityPercent));

            double acceptedDb = CalculateTargetGainDb(signalLevelDb);
            double strongestDb = intensityPercent > CorrectionIntensity.DefaultPercent ? CalculateGainDb(signalLevelDb, StrongestShape) : acceptedDb;
            return CorrectionIntensity.InterpolateDb(intensityPercent, acceptedDb, strongestDb);
        }

        /// <summary>
        /// Calculates the desired gain adjustment
        /// based on the detected signal level at the default correction intensity.
        /// </summary>
        /// <remarks>
        /// Above the loud threshold, compression starts at 4:1 and increases smoothly as the compressed level approaches
        /// the experimental headroom above the threshold. The attenuation cap takes precedence for extreme input levels.
        /// </remarks>
        /// <param name="signalLevelDb">
        /// The detected signal level in dBFS.
        /// Negative infinity represents silence.
        /// </param>
        /// <returns>
        /// Positive gain for quiet signals,
        /// negative gain above the experimental -20 dBFS threshold,
        /// or zero when no adjustment is required.
        /// </returns>
        public double CalculateTargetGainDb(double signalLevelDb) => CalculateGainDb(signalLevelDb, AcceptedShape);

        /// <summary>Evaluates one gain curve.</summary>
        /// <param name="signalLevelDb">The detected signal level in dBFS. Negative infinity represents silence.</param>
        /// <param name="shape">The points of the curve.</param>
        /// <returns>The gain in decibels.</returns>
        private static double CalculateGainDb(double signalLevelDb, in CurveShape shape)
        {
            if (double.IsNegativeInfinity(signalLevelDb)) return 0.0;

            if (!double.IsFinite(signalLevelDb)) throw new ArgumentOutOfRangeException(nameof(signalLevelDb));

            // Do not amplify near-silence.
            if (signalLevelDb <= NoiseFloorDb) return 0.0;

            // Gradually introduce amplification
            // above the configured noise floor.
            if (signalLevelDb < shape.MaximumBoostLevelDb)
            {
                double factor = (signalLevelDb - NoiseFloorDb) / (shape.MaximumBoostLevelDb - NoiseFloorDb);

                return shape.MaximumBoostDb * factor;
            }

            // Gradually reduce amplification
            // as the signal approaches the neutral range.
            if (signalLevelDb < shape.QuietNeutralLevelDb)
            {
                double factor = (shape.QuietNeutralLevelDb - signalLevelDb) / (shape.QuietNeutralLevelDb - shape.MaximumBoostLevelDb);

                return shape.MaximumBoostDb * factor;
            }

            // Preserve signals within the neutral range.
            if (signalLevelDb <= shape.LoudThresholdDb) return 0.0;

            // Bound the rise in output level without changing the slope at the knee or reversing the output curve.
            double excessDb = signalLevelDb - shape.LoudThresholdDb;
            double compressedExcessDb = excessDb / (CompressionRatio + excessDb / LoudOutputHeadroomDb);
            return -Math.Min(excessDb - compressedExcessDb, shape.MaximumAttenuationDb);
        }
    }
}
