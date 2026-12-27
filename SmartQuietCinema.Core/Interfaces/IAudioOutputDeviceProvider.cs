using SmartQuietCinema.Core.Models;

namespace SmartQuietCinema.Core.Interfaces
{
    /// <summary>
    /// Defines a platform-independent contract
    /// for retrieving available audio output devices.
    /// </summary>
    public interface IAudioOutputDeviceProvider
    {
        /// <summary>
        /// Retrieves all currently active render endpoints and separates the
        /// SmartQuietCinema virtual endpoint from the selectable output devices.
        /// </summary>
        /// <returns>
        /// A snapshot whose lists are empty if no active devices are found.
        /// </returns>
        AudioEndpointSnapshot GetActiveEndpoints();
    }
}
