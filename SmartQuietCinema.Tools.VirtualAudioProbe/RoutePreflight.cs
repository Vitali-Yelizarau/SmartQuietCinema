using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Tools.VirtualAudioProbe;

/// <summary>Exposes the shared routing rules from Core in the probe's argument form for the read-only route preflight.</summary>
internal static class RoutePreflight
{
    /// <summary>Rejects empty or identical opaque endpoint IDs before resolving devices, preventing a direct loopback feedback path.</summary>
    internal static void ValidateEndpointPair(string sourceId, string destinationId) => AudioRouteRequirements.ValidateEndpointPair(sourceId, destinationId);

    /// <summary>Accepts only the interleaved float32 stereo layout the first bridge can forward without format conversion.</summary>
    internal static bool SupportsMixFormat(int sampleRate, int channels, int bitsPerSample, int validBits, int blockAlign, bool isFloat, uint channelMask)
        => AudioRouteRequirements.IsSupportedFormat(new AudioStreamFormat(sampleRate, channels, bitsPerSample, validBits, blockAlign, isFloat, channelMask));
}
