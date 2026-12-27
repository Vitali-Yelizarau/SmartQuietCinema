using NAudio.CoreAudioApi;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Platform.Windows.Routing;

namespace SmartQuietCinema.Platform.Windows.Devices
{
    /// <summary>
    /// Provides access to audio output devices
    /// available through the Windows Core Audio API.
    /// </summary>
    public sealed class WindowsAudioDeviceEnumerator : IAudioOutputDeviceProvider
    {
        /// <summary>
        /// Retrieves all currently active render endpoints, recognizing the
        /// SmartQuietCinema virtual endpoint by its adapter hardware ID.
        /// </summary>
        /// <returns>
        /// The virtual endpoint IDs, the other output devices, and the current
        /// default multimedia output.
        /// </returns>
        /// <remarks>
        /// Only active playback endpoints are included.
        /// Disabled, disconnected, and inactive devices
        /// are excluded. No audio stream is initialized.
        ///
        /// Native audio resources are released after
        /// the device information has been retrieved.
        /// </remarks>
        public AudioEndpointSnapshot GetActiveEndpoints()
        {
            using var enumerator = new MMDeviceEnumerator();

            using var endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);

            var virtualEndpointIds = new List<string>();
            var devices = new List<AudioOutputDevice>(endpoints.Count);

            for (int i = 0; i < endpoints.Count; i++)
            {
                using var device = endpoints[i];

                if (EndpointIdentity.IsExpected(device.ID, out _)) virtualEndpointIds.Add(device.ID);
                else devices.Add(new AudioOutputDevice(device.ID, device.FriendlyName, IsRouteTarget(device)));
            }

            string? defaultOutputId = null;

            if (enumerator.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out MMDevice? defaultDevice))
            {
                using (defaultDevice) defaultOutputId = defaultDevice?.ID;
            }

            return new AudioEndpointSnapshot(virtualEndpointIds, devices, defaultOutputId);
        }

        /// <summary>
        /// Checks the hardware rule that the route factory enforces when a session is created
        /// and whether the device answers audio queries. The mix format itself is not restricted,
        /// because Windows converts the application stream to it.
        /// </summary>
        /// <param name="device">An active render endpoint.</param>
        /// <returns>
        /// Whether processed audio can be played on the device. A device that cannot be
        /// queried is not a target, but it does not prevent the other devices from being listed.
        /// </returns>
        private static bool IsRouteTarget(MMDevice device)
        {
            bool isPhysical = EndpointIdentity.IsPhysicalPlayback(device.ID, out _);

            try
            {
                return AudioRouteRequirements.IsPlaybackCandidate(isPhysical, isPhysical ? WindowsAudioRouteFactory.ReadMixFormat(device) : null);
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
