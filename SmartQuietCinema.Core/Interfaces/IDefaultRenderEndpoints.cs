using SmartQuietCinema.Core.Models;

namespace SmartQuietCinema.Core.Interfaces
{
    /// <summary>Reads and changes the default outputs of the operating system without exposing a platform audio API.</summary>
    public interface IDefaultRenderEndpoints
    {
        /// <summary>Reads the current default endpoints. Every call queries the system again.</summary>
        /// <returns>The current endpoint of every role.</returns>
        DefaultRenderEndpoints Read();

        /// <summary>Checks whether an endpoint can currently be a default output.</summary>
        /// <param name="endpointId">The opaque endpoint ID.</param>
        /// <returns>Whether the endpoint is an active render endpoint; false when it is disabled, unplugged, or unknown.</returns>
        bool IsActive(string endpointId);

        /// <summary>Reads the display name of an endpoint, which the system also knows while the device is disconnected.</summary>
        /// <param name="endpointId">The opaque endpoint ID.</param>
        /// <returns>The name for messages, or null when the system does not know the endpoint. It must not be used to recognize a device.</returns>
        string? GetName(string endpointId);

        /// <summary>
        /// Checks whether an endpoint belongs to a supported virtual device while another endpoint does not exist anymore. This is the situation after the virtual device was
        /// installed again, which gives it new endpoint IDs.
        /// </summary>
        /// <param name="endpointId">The opaque ID of the present endpoint.</param>
        /// <param name="formerEndpointId">The opaque ID of the virtual endpoint that was used before.</param>
        /// <returns>Whether the present endpoint can only be the replacement. False while the former one exists, also when it is disabled.</returns>
        bool IsReplacement(string endpointId, string formerEndpointId);

        /// <summary>Asks the operating system to assign one role to an endpoint.</summary>
        /// <param name="role">The role to change.</param>
        /// <param name="endpointId">The opaque ID of an active render endpoint.</param>
        /// <remarks>
        /// Returning without an exception means only that the system accepted the request. Callers must confirm the result with <see cref="Read"/>.
        /// </remarks>
        void SetDefault(RoutedRenderRole role, string endpointId);
    }
}
