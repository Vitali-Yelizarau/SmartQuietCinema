using NAudio.CoreAudioApi;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Platform.Windows.Routing;

namespace SmartQuietCinema.Platform.Windows.Devices
{
    /// <summary>
    /// Reads the Windows default outputs through the documented MMDevice API and changes them through <see cref="PolicyConfigClient"/>.
    /// No audio stream is opened.
    /// </summary>
    public sealed class WindowsDefaultRenderEndpoints : IDefaultRenderEndpoints
    {
        /// <summary>HRESULT_FROM_WIN32(ERROR_NOT_FOUND): Windows does not know the endpoint ID, for example after a driver was reinstalled.</summary>
        private const int NotFoundResult = unchecked((int)0x80070490);

        /// <inheritdoc />
        public DefaultRenderEndpoints Read()
        {
            using var enumerator = new MMDeviceEnumerator();
            return new(ReadDefault(enumerator, Role.Console), ReadDefault(enumerator, Role.Multimedia), ReadDefault(enumerator, Role.Communications));
        }

        /// <inheritdoc />
        public bool IsActive(string endpointId)
        {
            using var enumerator = new MMDeviceEnumerator();
            using var endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
            for (int i = 0; i < endpoints.Count; i++)
            {
                using var device = endpoints[i];
                if (string.Equals(device.ID, endpointId, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        /// <inheritdoc />
        public string? GetName(string endpointId)
        {
            using var enumerator = new MMDeviceEnumerator();
            try
            {
                using MMDevice device = enumerator.GetDevice(endpointId);
                return device.FriendlyName;
            }
            catch (CoreAudioException exception) when (exception.HResult == NotFoundResult) { return null; }
        }

        /// <inheritdoc />
        /// <remarks>Windows can keep the entry of a removed endpoint, which then has the state "not present".</remarks>
        public bool IsReplacement(string endpointId, string formerEndpointId)
        {
            if (string.Equals(endpointId, formerEndpointId, StringComparison.OrdinalIgnoreCase)) return false;
            if (!EndpointIdentity.IsVbCable(endpointId, out _, out _) && !EndpointIdentity.IsExpected(endpointId, out _)) return false;
            using var enumerator = new MMDeviceEnumerator();
            try
            {
                using MMDevice former = enumerator.GetDevice(formerEndpointId);
                return former.State == DeviceState.NotPresent;
            }
            catch (CoreAudioException exception) when (exception.HResult == NotFoundResult) { return true; }
        }

        /// <inheritdoc />
        public void SetDefault(RoutedRenderRole role, string endpointId)
        {
            Role nativeRole = role switch
            {
                RoutedRenderRole.Console => Role.Console,
                RoutedRenderRole.Multimedia => Role.Multimedia,
                _ => throw new ArgumentOutOfRangeException(nameof(role)),
            };
            PolicyConfigClient.SetDefaultEndpoint(endpointId, (int)nativeRole);
        }

        /// <summary>Reads the default output of one role.</summary>
        /// <param name="enumerator">The device enumerator.</param>
        /// <param name="role">The role to read.</param>
        /// <returns>The endpoint ID, or null when the role has no endpoint.</returns>
        private static string? ReadDefault(MMDeviceEnumerator enumerator, Role role)
        {
            if (!enumerator.TryGetDefaultAudioEndpoint(DataFlow.Render, role, out MMDevice? device)) return null;
            using (device) return device?.ID;
        }
    }
}
