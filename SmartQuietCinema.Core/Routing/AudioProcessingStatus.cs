namespace SmartQuietCinema.Core.Routing
{
    /// <summary>What the processing toggle currently does, independent of the one-shot sessions behind it.</summary>
    public enum AudioProcessingState
    {
        /// <summary>No route exists; processing can be activated.</summary>
        Off,

        /// <summary>Discovering endpoints and starting a new session.</summary>
        Starting,

        /// <summary>Captured audio is processed and played on the selected output.</summary>
        Running,

        /// <summary>Stopping the session and releasing its devices.</summary>
        Stopping,
    }

    /// <summary>Why processing is off although activation was requested, in a form the UI can localize.</summary>
    public enum AudioProcessingFailure
    {
        /// <summary>No active endpoint has the SmartQuietCinema virtual adapter in its hardware ancestry.</summary>
        VirtualEndpointMissing,

        /// <summary>Several endpoints match the virtual adapter, so the capture source is ambiguous.</summary>
        MultipleVirtualEndpoints,

        /// <summary>The selected output is missing, inactive, or not verified physical hardware.</summary>
        InvalidOutput,

        /// <summary>The selected output was valid, but the platform could not open or start playback on it.</summary>
        OutputFailed,

        /// <summary>The endpoints were valid, but the session could not be created or started.</summary>
        StartFailed,

        /// <summary>A running session ended because an endpoint or the processor failed.</summary>
        RouteFailed,

        /// <summary>Processing stopped, but an endpoint reported an error while it was being released.</summary>
        StopFailed,
    }

    /// <summary>An immutable view of the processing state and the last failure.</summary>
    /// <param name="State">The current state.</param>
    /// <param name="Failure">The reason processing is off, or null after a normal stop or while no failure occurred.</param>
    /// <param name="Error">The exception behind <paramref name="Failure"/>, when one exists.</param>
    public sealed record AudioProcessingStatus(AudioProcessingState State, AudioProcessingFailure? Failure = null, Exception? Error = null);
}
