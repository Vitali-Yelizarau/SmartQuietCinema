using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Core.Interfaces
{
    /// <summary>Creates platform routing sessions, so lifecycle code does not depend on a platform audio API.</summary>
    public interface IAudioRouteSessionFactory
    {
        /// <summary>Validates an endpoint pair and creates a session that has not been started.</summary>
        /// <param name="captureEndpointId">The opaque ID of the SmartQuietCinema virtual endpoint.</param>
        /// <param name="playbackEndpointId">The opaque ID of the selected physical output.</param>
        /// <returns>A one-shot session; the caller must dispose it.</returns>
        AudioRouteSession Create(string captureEndpointId, string playbackEndpointId);
    }
}
