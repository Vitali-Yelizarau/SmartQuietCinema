using NAudio.CoreAudioApi;
using SmartQuietCinema.Core.DSP;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Platform.Windows.Devices;

namespace SmartQuietCinema.Platform.Windows.Routing
{
    /// <summary>Selects which playback endpoints an explicitly configured route may use.</summary>
    public enum WindowsRoutePlaybackPolicy
    {
        /// <summary>An active render endpoint with verified HDA, USB, or Bluetooth hardware ancestry.</summary>
        AnyPhysicalEndpoint,

        /// <summary>
        /// Laboratory only: require a positively identified High Definition Audio codec in the endpoint's PnP ancestry and an endpoint mix
        /// format equal to <see cref="AudioStreamFormat.RouteFormat"/>. The laboratory measurements compare recorded output frames with
        /// the route frames, which is valid only when Windows does not convert between them.
        /// </summary>
        RequireHdaCodec,
    }

    /// <summary>
    /// Opens and validates the two endpoints of a routing session and creates the session with the existing DSP chain.
    /// </summary>
    /// <remarks>
    /// Validation happens before any stream is started and never changes default roles, volumes, or routing:
    /// <list type="number">
    /// <item>The opaque IDs must be distinct (<see cref="AudioRouteRequirements.ValidateEndpointPair"/>).</item>
    /// <item>Both IDs must resolve to active render endpoints.</item>
    /// <item>The capture endpoint must have the hardware ID of a supported virtual device in its PnP ancestry and pass <see cref="VirtualEndpointSelector.FindProblem"/>. Unresolved ancestry fails closed.</item>
    /// <item>The playback endpoint must have positive hardware identity for the selected playback policy.</item>
    /// <item>The virtual endpoint's shared mix format must equal <see cref="AudioStreamFormat.RouteFormat"/>; captured audio is not converted.</item>
    /// </list>
    /// The application playback stream always uses <see cref="AudioStreamFormat.RouteFormat"/>. The Windows audio engine converts it to
    /// the mix format of the physical output, so that format is checked only by the laboratory policy.
    /// Devices are identified by hardware ancestry and opaque IDs, never by friendly names, and no endpoint ID is hardcoded.
    /// </remarks>
    public static class WindowsAudioRouteFactory
    {
        /// <summary>Validates an explicit endpoint pair and creates a route session that has not been started.</summary>
        /// <param name="captureEndpointId">The opaque MMDevice ID of the render endpoint of the SmartQuietCinema virtual device, or of CABLE Input.</param>
        /// <param name="playbackEndpointId">The opaque MMDevice ID of the separately selected playback endpoint.</param>
        /// <param name="playbackPolicy">Which playback endpoints are allowed.</param>
        /// <param name="options">FIFO sizes, or null for the defaults at the route sample rate.</param>
        /// <param name="telemetry">Opt-in diagnostic recorder shared by both streams and the session, or null (default) to record nothing.</param>
        /// <param name="intensity">The correction intensity, which may change while the session runs, or null for the default intensity.</param>
        /// <returns>A session that owns both opened streams; the caller must dispose it.</returns>
        /// <exception cref="ArgumentException">Thrown when the IDs are empty or identical.</exception>
        /// <exception cref="InvalidOperationException">Thrown when an endpoint is inactive, not a render endpoint, or has the wrong identity.</exception>
        /// <exception cref="NotSupportedException">Thrown when the virtual endpoint, or the output under the laboratory policy, does not use the route format.</exception>
        /// <exception cref="AudioRoutingException">Thrown when the virtual device was recognized but its driver or format is not supported.</exception>
        /// <exception cref="AudioRoutePlaybackException">Thrown when Windows cannot open the output.</exception>
        public static AudioRouteSession CreateSession(string captureEndpointId, string playbackEndpointId, WindowsRoutePlaybackPolicy playbackPolicy = WindowsRoutePlaybackPolicy.AnyPhysicalEndpoint, AudioRouteBufferOptions? options = null, AudioRouteTelemetry? telemetry = null, CorrectionIntensity? intensity = null)
        {
            AudioRouteRequirements.ValidateEndpointPair(captureEndpointId, playbackEndpointId);
            MMDevice? captureDevice = null, playbackDevice = null;
            WasapiRouteCapture? capture = null;
            WasapiRoutePlayback? playback = null;
            try
            {
                using (var enumerator = new MMDeviceEnumerator())
                {
                    captureDevice = enumerator.GetDevice(captureEndpointId);
                    playbackDevice = enumerator.GetDevice(playbackEndpointId);
                }
                // Compare the canonical IDs Windows returned as well as the requested strings.
                AudioRouteRequirements.ValidateEndpointPair(captureDevice.ID, playbackDevice.ID);
                EnsureActiveRender(captureDevice, "capture");
                EnsureActiveRender(playbackDevice, "playback");
                if (!VirtualEndpointReader.TryRead(captureDevice, out VirtualAudioEndpoint? virtualEndpoint, out string diagnostic)) throw new InvalidOperationException($"The capture endpoint is not a supported virtual endpoint. {diagnostic}");
                if (VirtualEndpointSelector.FindProblem(virtualEndpoint) is AudioRoutingException problem) throw problem;
                bool playbackVerified = playbackPolicy switch
                {
                    WindowsRoutePlaybackPolicy.RequireHdaCodec => EndpointIdentity.IsHdaPlayback(playbackDevice.ID, out diagnostic),
                    WindowsRoutePlaybackPolicy.AnyPhysicalEndpoint => EndpointIdentity.IsPhysicalPlayback(playbackDevice.ID, out diagnostic),
                    _ => throw new ArgumentOutOfRangeException(nameof(playbackPolicy)),
                };
                if (!playbackVerified) throw new InvalidOperationException($"The playback endpoint could not be verified. {diagnostic}");

                AudioRouteRequirements.EnsureSupportedFormats(ReadMixFormat(captureDevice), AudioStreamFormat.RouteFormat);
                if (playbackPolicy == WindowsRoutePlaybackPolicy.RequireHdaCodec) AudioRouteRequirements.EnsureSupportedFormats(AudioStreamFormat.RouteFormat, ReadMixFormat(playbackDevice));

                capture = new WasapiRouteCapture(captureDevice, telemetry);
                captureDevice = null;
                playback = new WasapiRoutePlayback(playbackDevice, telemetry);
                playbackDevice = null;
                // The loopback stream must still have the format read above, and the application playback stream always has it.
                AudioRouteRequirements.EnsureSupportedFormats(capture.Format, playback.Format);

                options ??= AudioRouteBufferOptions.ForSampleRate(AudioStreamFormat.RouteFormat.SampleRate);
                var processor = new SmartQuietCinemaDspChain(checked(options.ProcessingChunkFrames * AudioStreamFormat.RouteFormat.Channels), intensity);
                var session = new AudioRouteSession(capture, playback, processor, options, telemetry);
                capture = null;
                playback = null;
                return session;
            }
            finally
            {
                // Release whatever was opened before a validation failure; ownership moved to the session on success.
                try { capture?.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
                finally
                {
                    try { playback?.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
                    finally
                    {
                        try { captureDevice?.Dispose(); }
                        finally { playbackDevice?.Dispose(); }
                    }
                }
            }
        }

        /// <summary>Requires an active render endpoint, because loopback capture and playback both use render endpoints.</summary>
        /// <param name="device">The resolved endpoint.</param>
        /// <param name="role">The route role, for the exception message.</param>
        /// <exception cref="InvalidOperationException">Thrown for capture devices or inactive endpoints.</exception>
        private static void EnsureActiveRender(MMDevice device, string role)
        {
            if (device.DataFlow != DataFlow.Render || device.State != DeviceState.Active) throw new InvalidOperationException($"The {role} endpoint must be an active render endpoint.");
        }

        /// <summary>Reads the shared mix format through a temporary audio client without initializing a stream.</summary>
        /// <param name="device">The endpoint.</param>
        /// <returns>The mix format as a routing format.</returns>
        internal static AudioStreamFormat ReadMixFormat(MMDevice device)
        {
            using var client = device.CreateAudioClient();
            return WasapiStreamFormat.ToRouteFormat(client.MixFormat);
        }
    }
}
