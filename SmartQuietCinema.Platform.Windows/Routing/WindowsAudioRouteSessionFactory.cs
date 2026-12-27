using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Platform.Windows.Routing
{
    /// <summary>Exposes the production <see cref="WindowsAudioRouteFactory"/> with its default buffers and DSP to platform-independent code.</summary>
    public sealed class WindowsAudioRouteSessionFactory : IAudioRouteSessionFactory
    {
        /// <inheritdoc />
        public AudioRouteSession Create(string captureEndpointId, string playbackEndpointId) => WindowsAudioRouteFactory.CreateSession(captureEndpointId, playbackEndpointId);
    }
}
