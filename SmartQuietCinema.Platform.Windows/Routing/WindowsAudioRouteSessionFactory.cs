using SmartQuietCinema.Core.DSP;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Platform.Windows.Routing
{
    /// <summary>Exposes the production <see cref="WindowsAudioRouteFactory"/> with its default buffers and DSP to platform-independent code.</summary>
    /// <param name="intensity">The correction intensity shared by all created sessions. Changing it affects a running session.</param>
    public sealed class WindowsAudioRouteSessionFactory(CorrectionIntensity intensity) : IAudioRouteSessionFactory
    {
        /// <inheritdoc />
        public AudioRouteSession Create(string captureEndpointId, string playbackEndpointId) => WindowsAudioRouteFactory.CreateSession(captureEndpointId, playbackEndpointId, intensity: intensity);
    }
}
