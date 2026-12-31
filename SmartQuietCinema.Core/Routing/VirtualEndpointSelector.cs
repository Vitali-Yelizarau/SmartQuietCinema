using SmartQuietCinema.Core.Models;

namespace SmartQuietCinema.Core.Routing
{
    /// <summary>Decides which virtual audio device supplies the audio for processing and why a found device cannot be used.</summary>
    /// <remarks>
    /// The result depends only on the present devices, so the same configuration always gives the same choice. The choice is made once per
    /// activation; a running route keeps its endpoint until it ends.
    /// </remarks>
    public static class VirtualEndpointSelector
    {
        /// <summary>The oldest VB-CABLE driver that was validated with the processing route. Older drivers are rejected.</summary>
        public static readonly Version MinimumVbCableDriverVersion = new(3, 5, 2, 0);

        /// <summary>Combines the endpoints found by the platform into a snapshot and applies the selection rules.</summary>
        /// <param name="virtualEndpoints">Every active render endpoint of a known virtual device, including endpoints that cannot be captured.</param>
        /// <param name="outputDevices">All other active render endpoints.</param>
        /// <param name="defaultOutputId">The opaque ID of the default multimedia output, or null.</param>
        /// <param name="findRecordingApplications">Names the applications that currently record from VB-CABLE. Called only when VB-CABLE is selected.</param>
        /// <returns>The snapshot. It contains only the endpoints of the preferred device, so several entries mean that the device is ambiguous.</returns>
        /// <remarks>
        /// An ambiguous or unusable preferred device does not fall back to the other one. The user would not notice that another device is in use.
        /// </remarks>
        public static AudioEndpointSnapshot CreateSnapshot(IReadOnlyList<VirtualAudioEndpoint> virtualEndpoints, IReadOnlyList<AudioOutputDevice> outputDevices, string? defaultOutputId, Func<IReadOnlyList<string>> findRecordingApplications)
        {
            ArgumentNullException.ThrowIfNull(virtualEndpoints);
            ArgumentNullException.ThrowIfNull(findRecordingApplications);
            VirtualAudioEndpoint[] preferred = virtualEndpoints.Where(IsCaptureSource).GroupBy(endpoint => endpoint.Transport).MinBy(group => group.Key)?.ToArray() ?? [];
            AudioRoutingException? error = preferred.Length == 1 ? FindProblem(preferred[0]) ?? FindConflict(preferred[0], findRecordingApplications) : null;
            return new([.. preferred.Select(endpoint => endpoint.Id)], outputDevices, defaultOutputId, error);
        }

        /// <summary>Checks the properties of one virtual endpoint that decide whether it can be captured.</summary>
        /// <param name="endpoint">The endpoint.</param>
        /// <returns>The problem with technical details, or null when the endpoint is supported.</returns>
        public static AudioRoutingException? FindProblem(VirtualAudioEndpoint endpoint)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            if (!IsCaptureSource(endpoint)) return new(AudioProcessingFailure.VirtualEndpointUnsupported, "The VB-CABLE endpoint is not CABLE Input.");
            if (endpoint.Transport == VirtualAudioTransport.VbCable && (endpoint.DriverVersion is null || endpoint.DriverVersion < MinimumVbCableDriverVersion))
                return new(AudioProcessingFailure.VirtualEndpointUnsupported, $"VB-CABLE driver {endpoint.DriverVersion?.ToString() ?? "of unknown version"}, required {MinimumVbCableDriverVersion} or later.");
            if (endpoint.MixFormat is AudioStreamFormat format && !AudioRouteRequirements.IsSupportedFormat(format))
                return new(AudioProcessingFailure.VirtualFormatUnsupported, $"{format}.");
            return null;
        }

        /// <summary>Checks whether applications can play to the endpoint in stereo. CABLE In 16ch belongs to VB-CABLE but is not a speaker.</summary>
        /// <param name="endpoint">The endpoint.</param>
        /// <returns>Whether the endpoint is a candidate for loopback capture.</returns>
        private static bool IsCaptureSource(VirtualAudioEndpoint endpoint) => endpoint.Transport != VirtualAudioTransport.VbCable || endpoint.IsSpeaker;

        /// <summary>
        /// Looks for applications that record from VB-CABLE. They would receive the sound of the whole computer as soon as the default outputs
        /// move there. The SmartQuietCinema device has no recording side.
        /// </summary>
        /// <param name="endpoint">The selected endpoint.</param>
        /// <param name="findRecordingApplications">Names the recording applications.</param>
        /// <returns>The conflict, or null. A failed query also prevents processing, because a recording could not be excluded.</returns>
        private static AudioRoutingException? FindConflict(VirtualAudioEndpoint endpoint, Func<IReadOnlyList<string>> findRecordingApplications)
        {
            if (endpoint.Transport != VirtualAudioTransport.VbCable) return null;
            try
            {
                IReadOnlyList<string> applications = findRecordingApplications();
                if (applications.Count == 0) return null;
                string names = string.Join(", ", applications);
                return new(AudioProcessingFailure.VirtualEndpointInUse, $"Recording applications: {names}.", detail: names);
            }
            catch (Exception exception)
            {
                return new(AudioProcessingFailure.StartFailed, $"The use of VB-CABLE could not be checked. {exception.Message}", exception);
            }
        }
    }
}
