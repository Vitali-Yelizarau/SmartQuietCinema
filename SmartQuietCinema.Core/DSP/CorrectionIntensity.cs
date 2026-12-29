namespace SmartQuietCinema.Core.DSP
{
    /// <summary>
    /// Holds the audio correction intensity selected by the user, from 0 percent (no loudness correction) over 50 percent
    /// (the accepted processing) to 100 percent (the strongest correction).
    /// </summary>
    /// <remarks>
    /// One instance connects the user interface with the processing chains of all sessions. The interface writes and the audio
    /// thread reads a single integer, so neither side can block the other or see a partial value. Every
    /// <see cref="SmartQuietCinemaDspChain"/> moves smoothly to a changed value by itself.
    /// </remarks>
    public sealed class CorrectionIntensity
    {
        /// <summary>No dynamic loudness correction. The peak limiter and the lookahead delay stay active.</summary>
        public const int MinimumPercent = 0;

        /// <summary>The processing accepted by the project owner, reproduced exactly.</summary>
        public const int DefaultPercent = 50;

        /// <summary>The strongest correction.</summary>
        public const int MaximumPercent = 100;

        private int _percent = DefaultPercent;

        /// <summary>Gets or sets the selected intensity in percent. Values outside the range are limited to it. Safe to use from any thread.</summary>
        public int Percent
        {
            get => Volatile.Read(ref _percent);
            set => Volatile.Write(ref _percent, Math.Clamp(value, MinimumPercent, MaximumPercent));
        }

        /// <summary>
        /// Interpolates a decibel value linearly between zero at 0 percent, its accepted value at 50 percent and its strongest value
        /// at 100 percent.
        /// </summary>
        /// <param name="percent">The intensity, which has fractional values during a transition.</param>
        /// <param name="acceptedDb">The value of the accepted processing.</param>
        /// <param name="strongestDb">The value of the strongest correction.</param>
        /// <returns>The interpolated value, which equals <paramref name="acceptedDb"/> without rounding at 50 percent.</returns>
        internal static double InterpolateDb(double percent, double acceptedDb, double strongestDb) => percent <= DefaultPercent
            ? acceptedDb * (percent / DefaultPercent)
            : acceptedDb + (percent - DefaultPercent) / (MaximumPercent - DefaultPercent) * (strongestDb - acceptedDb);
    }
}
