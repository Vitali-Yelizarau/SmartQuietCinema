using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Core.Interfaces
{
    /// <summary>Per-packet capture conditions reported by the platform.</summary>
    [Flags]
    public enum AudioCaptureFlags
    {
        /// <summary>The packet continues the previous packet.</summary>
        None = 0,

        /// <summary>The platform reported a gap or glitch before this packet (WASAPI <c>DATA_DISCONTINUITY</c>).</summary>
        Discontinuity = 1,

        /// <summary>The platform marked the packet as silence; its sample contents must be ignored (WASAPI <c>SILENT</c>).</summary>
        Silent = 2,

        /// <summary>The platform marked the packet's position or timestamp as unreliable.</summary>
        TimestampError = 4,
    }

    /// <summary>
    /// Receives one captured packet. The span is valid only during the call and contains complete interleaved frames
    /// in <see cref="IAudioRouteCapture.Format"/>.
    /// </summary>
    /// <param name="samples">Captured interleaved float samples.</param>
    /// <param name="flags">Platform conditions for this packet.</param>
    public delegate void AudioCaptureCallback(ReadOnlySpan<float> samples, AudioCaptureFlags flags);

    /// <summary>
    /// A capture stream for one routing session, opened on an explicitly selected endpoint but not yet started.
    /// </summary>
    /// <remarks>
    /// Contract for implementations:
    /// <list type="bullet">
    /// <item><see cref="Start"/> may be called once. It either starts delivering callbacks or throws without leaving a running stream.</item>
    /// <item>Callbacks run on one platform thread at a time and must return quickly; the receiver must not block in them.</item>
    /// <item>A stream failure after start, including device removal, is reported once through the failure handler and ends callbacks.</item>
    /// <item>When the task from <see cref="StopAsync"/> completes, no callback is running and none will start. It is idempotent.</item>
    /// <item>Disposal stops the stream if needed and releases native resources.</item>
    /// </list>
    /// </remarks>
    public interface IAudioRouteCapture : IAsyncDisposable
    {
        /// <summary>Gets the format of every delivered packet.</summary>
        AudioStreamFormat Format { get; }

        /// <summary>Starts delivering packets.</summary>
        /// <param name="onSamples">Receives each captured packet.</param>
        /// <param name="onFailure">Receives a stream failure that ended capture.</param>
        void Start(AudioCaptureCallback onSamples, Action<Exception> onFailure);

        /// <summary>Stops capture and waits until callbacks have ended.</summary>
        /// <returns>A task that completes when no further callback can run.</returns>
        Task StopAsync();
    }
}
