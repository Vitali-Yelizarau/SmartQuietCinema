namespace SmartQuietCinema.Tools.VirtualAudioProbe;

/// <summary>Defines the endpoint and shared-mix requirements for the initial stereo routing trial.</summary>
internal static class RoutePreflight
{
    private const int SampleRateHz = 48000;
    private const int StereoChannels = 2;
    private const int FloatBitsPerSample = 32;
    internal const uint FrontLeftRightMask = 0x3;

    /// <summary>Rejects empty or identical opaque endpoint IDs before resolving devices, preventing a direct loopback feedback path.</summary>
    internal static void ValidateEndpointPair(string sourceId, string destinationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationId);
        if (string.Equals(sourceId, destinationId, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Source and playback endpoints must be distinct.");
    }

    /// <summary>Accepts only the interleaved float32 stereo layout the first bridge can forward without format conversion.</summary>
    internal static bool SupportsMixFormat(int sampleRate, int channels, int bitsPerSample, int validBits, int blockAlign, bool isFloat, uint channelMask)
        => sampleRate == SampleRateHz && channels == StereoChannels && bitsPerSample == FloatBitsPerSample && validBits == FloatBitsPerSample &&
           blockAlign == StereoChannels * sizeof(float) && isFloat && channelMask == FrontLeftRightMask;
}
