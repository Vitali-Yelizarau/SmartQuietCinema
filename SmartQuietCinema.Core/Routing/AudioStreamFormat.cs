namespace SmartQuietCinema.Core.Routing
{
    /// <summary>
    /// Describes an interleaved PCM stream format in platform-independent terms.
    /// Platform adapters translate their native format descriptions into this record before a route is validated.
    /// </summary>
    /// <param name="SampleRate">Frames per second, in Hertz.</param>
    /// <param name="Channels">Interleaved channels per frame.</param>
    /// <param name="BitsPerSample">Container bits per sample.</param>
    /// <param name="ValidBitsPerSample">Bits per sample that carry audio data.</param>
    /// <param name="BlockAlign">Bytes per interleaved frame.</param>
    /// <param name="IsIeeeFloat">Whether samples are IEEE floating-point values.</param>
    /// <param name="ChannelMask">Speaker-position mask in Windows <c>SPEAKER_*</c> bit order; front left is bit 0 and front right is bit 1.</param>
    public readonly record struct AudioStreamFormat(int SampleRate, int Channels, int BitsPerSample, int ValidBitsPerSample, int BlockAlign, bool IsIeeeFloat, uint ChannelMask)
    {
        /// <summary>Front left plus front right speaker positions.</summary>
        public const uint FrontLeftRightMask = 0x3;

        private const int Float32Bits = 32;
        private const int StereoChannels = 2;
        private const int RouteSampleRateHz = 48000;

        /// <summary>
        /// Gets the internal route format: 48 kHz interleaved stereo IEEE float32 in left/right order.
        /// </summary>
        /// <remarks>
        /// Capture, DSP, FIFO, and the application playback stream all use this format, so the route itself converts nothing and rejects
        /// other formats. The physical output's shared mix format is separate: the platform audio engine converts to it after the route.
        /// </remarks>
        public static AudioStreamFormat RouteFormat { get; } = new(RouteSampleRateHz, StereoChannels, Float32Bits, Float32Bits, StereoChannels * sizeof(float), true, FrontLeftRightMask);

        /// <summary>Returns a readable description for diagnostics and exception messages.</summary>
        /// <returns>The format fields in a compact form.</returns>
        public override string ToString() => $"{SampleRate} Hz, {Channels} ch, {BitsPerSample}/{ValidBitsPerSample} bit {(IsIeeeFloat ? "float" : "integer")}, block {BlockAlign} B, mask 0x{ChannelMask:X}";
    }
}
