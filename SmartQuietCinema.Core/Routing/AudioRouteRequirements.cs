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

        /// <summary>Checks whether a stream can be forwarded by the first route without any format conversion.</summary>
        /// <param name="format">The endpoint's shared mix format.</param>
        /// <returns>Whether the format equals <see cref="AudioStreamFormat.RouteFormat"/>.</returns>
        public static bool IsSupportedFormat(AudioStreamFormat format) => format == AudioStreamFormat.RouteFormat;

        /// <summary>Throws when either endpoint format differs from the supported route format.</summary>
        /// <param name="captureFormat">The capture stream format.</param>
        /// <param name="playbackFormat">The playback stream format.</param>
        /// <exception cref="NotSupportedException">Thrown when a format would require conversion.</exception>
        public static void EnsureSupportedFormats(AudioStreamFormat captureFormat, AudioStreamFormat playbackFormat)
        {
            if (!IsSupportedFormat(captureFormat)) throw new NotSupportedException($"Unsupported capture format ({captureFormat}). Required: {AudioStreamFormat.RouteFormat}.");
            if (!IsSupportedFormat(playbackFormat)) throw new NotSupportedException($"Unsupported playback format ({playbackFormat}). Required: {AudioStreamFormat.RouteFormat}.");
        }
    }
}
