namespace SmartQuietCinema.Core.Routing
{
    /// <summary>Lifecycle states of an <see cref="AudioRouteSession"/>.</summary>
    public enum AudioRouteState
    {
        /// <summary>Constructed; no stream has been started.</summary>
        Created,

        /// <summary>Validating formats and starting the endpoints.</summary>
        Starting,

        /// <summary>Both endpoints are running.</summary>
        Running,

        /// <summary>Stopping both endpoints.</summary>
        Stopping,

        /// <summary>Stopped normally; no callback can run.</summary>
        Stopped,

        /// <summary>Stopped because start failed or an endpoint failed; no callback can run.</summary>
        Faulted,

        /// <summary>Stopped and all endpoint resources were released.</summary>
        Disposed,
    }

    /// <summary>
    /// A point-in-time view of routing counters. All frame counts are frames at the route sample rate.
    /// Counters are read individually without a global lock, so values from concurrently running threads may differ by one packet.
    /// </summary>
    /// <param name="State">The session state when the snapshot was taken.</param>
    /// <param name="CapturedFrames">Frames received from capture, including packets flagged as silent.</param>
    /// <param name="ProcessedFrames">Frames passed through the DSP processor; equals <paramref name="CapturedFrames"/> unless a callback failed.</param>
    /// <param name="EnqueuedFrames">Processed frames accepted by the FIFO.</param>
    /// <param name="OverflowDroppedFrames">Processed frames rejected because the FIFO was full.</param>
    /// <param name="OverflowEvents">Separate overflow episodes; consecutive rejected packets count as one episode.</param>
    /// <param name="CaptureDiscontinuities">Packets the platform flagged as following a gap.</param>
    /// <param name="SilentCapturePackets">Packets the platform flagged as silent; their data was replaced by zeros before processing.</param>
    /// <param name="CaptureTimestampErrors">Packets whose position/timestamp was flagged unreliable by the platform.</param>
    /// <param name="RenderedFrames">Processed frames copied into playback buffers.</param>
    /// <param name="PrimingSilenceFrames">Silence frames submitted while waiting for the prefill level.</param>
    /// <param name="UnderflowSilenceFrames">Silence frames submitted because the FIFO ran empty during a buffer.</param>
    /// <param name="UnderflowEvents">Playback buffers that ran out of processed audio; each one restarts priming.</param>
    /// <param name="OccupancyFrames">Frames buffered when the snapshot was taken.</param>
    /// <param name="MaximumOccupancyFrames">Highest occupancy observed after a capture write.</param>
    /// <param name="CapacityFrames">Configured FIFO capacity.</param>
    /// <param name="PrefillFrames">Configured priming level.</param>
    public readonly record struct AudioRouteStatistics(AudioRouteState State, long CapturedFrames, long ProcessedFrames, long EnqueuedFrames, long OverflowDroppedFrames, long OverflowEvents,
        long CaptureDiscontinuities, long SilentCapturePackets, long CaptureTimestampErrors, long RenderedFrames, long PrimingSilenceFrames, long UnderflowSilenceFrames, long UnderflowEvents,
        int OccupancyFrames, int MaximumOccupancyFrames, int CapacityFrames, int PrefillFrames);
}
