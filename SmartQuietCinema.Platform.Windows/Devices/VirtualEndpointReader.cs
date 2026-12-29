using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Platform.Windows.Routing;

namespace SmartQuietCinema.Platform.Windows.Devices
{
    /// <summary>
    /// Reads the properties of virtual audio devices that <see cref="VirtualEndpointSelector"/> needs for its decision. No audio stream is
    /// initialized and no setting is changed.
    /// </summary>
    internal static class VirtualEndpointReader
    {
        /// <summary>The value <c>Speakers</c> of the native <c>EndpointFormFactor</c> enumeration. CABLE In 16ch reports <c>LineLevel</c>.</summary>
        private const uint SpeakersFormFactor = 1;

        /// <summary>Describes a render endpoint if it belongs to a known virtual audio device.</summary>
        /// <param name="device">An active render endpoint.</param>
        /// <param name="endpoint">The description, or null for any other device.</param>
        /// <param name="diagnostic">Why the endpoint was not recognized as virtual.</param>
        /// <returns>Whether the endpoint belongs to a virtual audio device. It can still be unusable for capture.</returns>
        public static bool TryRead(MMDevice device, [NotNullWhen(true)] out VirtualAudioEndpoint? endpoint, out string diagnostic)
        {
            string id = device.ID;
            endpoint = null;
            if (EndpointIdentity.IsExpected(id, out diagnostic)) endpoint = new(id, VirtualAudioTransport.SmartQuietCinema, MixFormat: ReadMixFormat(device));
            else if (EndpointIdentity.IsVbCable(id, out Version? driverVersion, out diagnostic)) endpoint = new(id, VirtualAudioTransport.VbCable, IsSpeaker(device), driverVersion, ReadMixFormat(device));
            return endpoint is not null;
        }

        /// <summary>
        /// Names the applications that currently record from VB-CABLE through Windows audio sessions. These are the applications that would
        /// receive everything played to CABLE Input.
        /// </summary>
        /// <returns>The distinct process names in alphabetical order.</returns>
        /// <remarks>
        /// Only running streams count: a session that exists but does not record is ignored. Applications that open the driver directly through
        /// kernel streaming have no audio session and are not found, and an application can start to record right after this query.
        /// </remarks>
        public static IReadOnlyList<string> FindRecordingApplications()
        {
            var applications = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            using var enumerator = new MMDeviceEnumerator();
            using var endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
            for (int i = 0; i < endpoints.Count; i++)
            {
                using var device = endpoints[i];
                if (!EndpointIdentity.IsVbCable(device.ID, out _, out _)) continue;

                using var manager = device.AudioSessionManager;
                SessionCollection sessions = manager.Sessions;
                for (int j = 0; j < sessions.Count; j++)
                {
                    using var session = sessions[j];
                    if (session.State == AudioSessionState.AudioSessionStateActive) applications.Add(DescribeProcess(session.GetProcessID));
                }
            }

            return [.. applications];
        }

        /// <summary>Checks the form factor that separates CABLE Input from CABLE In 16ch.</summary>
        /// <param name="device">The render endpoint.</param>
        /// <returns>Whether the endpoint is a speaker; false when the property is missing.</returns>
        private static bool IsSpeaker(MMDevice device) => device.Properties.TryGetValue(PropertyKeys.PKEY_AudioEndpoint_FormFactor, out uint formFactor) && formFactor == SpeakersFormFactor;

        /// <summary>Reads the shared mix format without failing the discovery of the other devices.</summary>
        /// <param name="device">The render endpoint.</param>
        /// <returns>The format, or null when the device does not answer.</returns>
        private static AudioStreamFormat? ReadMixFormat(MMDevice device)
        {
            try { return WindowsAudioRouteFactory.ReadMixFormat(device); }
            catch (Exception) { return null; }
        }

        /// <summary>Gets a process name for the message to the user.</summary>
        /// <param name="processId">The process ID of an audio session.</param>
        /// <returns>The process name, or the ID when the process already ended or cannot be queried.</returns>
        private static string DescribeProcess(uint processId)
        {
            try
            {
                using var process = Process.GetProcessById((int)processId);
                return process.ProcessName;
            }
            catch (Exception)
            {
                return $"PID {processId}";
            }
        }
    }
}
