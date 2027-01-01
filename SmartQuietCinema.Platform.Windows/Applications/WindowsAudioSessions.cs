using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace SmartQuietCinema.Platform.Windows.Applications
{
    /// <summary>Reads the audio sessions through the documented session API. It starts no stream, so no recording indicator appears.</summary>
    internal sealed class WindowsAudioSessions : IWindowsAudioSessions
    {
        /// <inheritdoc />
        public IReadOnlyList<ProcessSession> Read(bool isRecording)
        {
            List<ProcessSession> result = [];
            using var enumerator = new MMDeviceEnumerator();
            using var endpoints = enumerator.EnumerateAudioEndPoints(isRecording ? DataFlow.Capture : DataFlow.Render, DeviceState.Active);
            for (int i = 0; i < endpoints.Count; i++)
            {
                using MMDevice device = endpoints[i];
                // A device that disappears between both calls has no sessions anymore. Every other error means an incomplete list and must reach the caller.
                try { AddSessions(device, result); }
                catch (Exception exception) when (exception is CoreAudioException or COMException && exception.HResult == DeviceInvalidatedResult) { }
            }

            return result;
        }

        private const int DeviceInvalidatedResult = unchecked((int)0x88890004); // AUDCLNT_E_DEVICE_INVALIDATED

        /// <summary>Adds the sessions of one device.</summary>
        /// <param name="device">The device.</param>
        /// <param name="result">The list.</param>
        private static void AddSessions(MMDevice device, List<ProcessSession> result)
        {
            using AudioSessionManager manager = device.AudioSessionManager;
            SessionCollection sessions = manager.Sessions;
            for (int i = 0; i < sessions.Count; i++)
            {
                using AudioSessionControl session = sessions[i];
                if (session.IsSystemSoundsSession || session.State == AudioSessionState.AudioSessionStateExpired) continue;
                result.Add(new(session.GetProcessID, device.ID, session.State == AudioSessionState.AudioSessionStateActive));
            }
        }
    }
}
