using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Core.Interfaces
{
    /// <summary>
    /// Fills one playback buffer completely with interleaved frames in <see cref="IAudioRoutePlayback.Format"/>.
    /// The span is valid only during the call.
    /// </summary>
    /// <param name="destination">Space for complete interleaved frames; every sample must be written.</param>
    public delegate void AudioRenderCallback(Span<float> destination);

    /// <summary>
    /// A playback stream for one routing session, opened on an explicitly selected endpoint but not yet started.
    /// </summary>
    /// <remarks>
    /// Implementations follow the same start, failure, stop, and disposal contract as <see cref="IAudioRouteCapture"/>.
    /// Completing a render callback means the samples were submitted to the platform playback API; it does not prove that
    /// the audio was presented by the device.
    /// </remarks>
    public interface IAudioRoutePlayback : IAsyncDisposable
    {
        /// <summary>
        /// Gets the format every render buffer must contain. This is the application stream format, which can differ from the mix format
        /// of the output device when the platform converts between them.
        /// </summary>
        AudioStreamFormat Format { get; }

        /// <summary>Starts requesting buffers.</summary>
        /// <param name="fill">Fills each playback buffer.</param>
        /// <param name="onFailure">Receives a stream failure that ended playback, as an <see cref="AudioRoutePlaybackException"/>.</param>
        void Start(AudioRenderCallback fill, Action<Exception> onFailure);

        /// <summary>Stops playback and waits until callbacks have ended.</summary>
        /// <returns>A task that completes when no further callback can run.</returns>
        Task StopAsync();
    }
}
