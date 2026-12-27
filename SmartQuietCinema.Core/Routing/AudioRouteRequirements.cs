namespace SmartQuietCinema.Core.Routing
{
    /// <summary>
    /// Holds the platform-independent endpoint and format rules for an explicitly configured processing route.
    /// Platform code applies hardware identity checks separately and then calls these rules before opening streams.
    /// </summary>
    public static class AudioRouteRequirements
    {
        /// <summary>
        /// Rejects empty or identical opaque endpoint IDs before any device is resolved.
        /// Capturing and playing on the same endpoint would loop processed audio back into the capture path.
        /// </summary>
        /// <param name="captureEndpointId">The opaque ID of the render endpoint whose loopback mix is captured.</param>
        /// <param name="playbackEndpointId">The opaque ID of the separately selected playback endpoint.</param>
        /// <exception cref="ArgumentException">Thrown when an ID is empty or both IDs name the same endpoint.</exception>
        public static void ValidateEndpointPair(string captureEndpointId, string playbackEndpointId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(captureEndpointId);
            ArgumentException.ThrowIfNullOrWhiteSpace(playbackEndpointId);
            // Endpoint IDs are opaque strings compared case-insensitively by the Windows device APIs.
            if (string.Equals(captureEndpointId, playbackEndpointId, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Capture and playback endpoints must be distinct.");
        }

        /// <summary>
        /// Checks whether an output can be offered for playback. Its sample rate and channel count do not matter, because the platform
        /// audio engine converts the application stream to the output's mix format.
        /// </summary>
        /// <param name="isPhysicalHardware">Whether the output was verified as physical hardware. This excludes the virtual endpoint and thereby a feedback route.</param>
        /// <param name="mixFormat">The output's shared mix format, or null when it could not be read.</param>
        /// <returns>Whether the output can be selected. Only starting playback proves that the device accepts the stream.</returns>
        public static bool IsPlaybackCandidate(bool isPhysicalHardware, AudioStreamFormat? mixFormat) => isPhysicalHardware && mixFormat is { SampleRate: > 0, Channels: > 0 };

        /// <summary>Checks whether a stream has the internal route format, so no conversion is needed.</summary>
        /// <param name="format">A stream format, or an endpoint's shared mix format.</param>
        /// <returns>Whether the format equals <see cref="AudioStreamFormat.RouteFormat"/>.</returns>
        public static bool IsSupportedFormat(AudioStreamFormat format) => format == AudioStreamFormat.RouteFormat;

        /// <summary>Throws when the capture stream or the application playback stream does not have the internal route format.</summary>
        /// <param name="captureFormat">The capture stream format.</param>
        /// <param name="playbackFormat">The application playback stream format, not the output's mix format.</param>
        /// <exception cref="NotSupportedException">Thrown when a format would require conversion.</exception>
        public static void EnsureSupportedFormats(AudioStreamFormat captureFormat, AudioStreamFormat playbackFormat)
        {
            if (!IsSupportedFormat(captureFormat)) throw new NotSupportedException($"Unsupported capture format ({captureFormat}). Required: {AudioStreamFormat.RouteFormat}.");
            if (!IsSupportedFormat(playbackFormat)) throw new NotSupportedException($"Unsupported playback format ({playbackFormat}). Required: {AudioStreamFormat.RouteFormat}.");
        }
    }
}
