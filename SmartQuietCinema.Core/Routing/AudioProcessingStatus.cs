namespace SmartQuietCinema.Core.Routing
{
    /// <summary>What the processing toggle currently does, independent of the one-shot sessions behind it.</summary>
    public enum AudioProcessingState
    {
        /// <summary>No route exists; processing can be activated.</summary>
        Off,

        /// <summary>Discovering endpoints, starting a new session, and moving the default outputs to the virtual endpoint.</summary>
        Starting,

        /// <summary>The default outputs name the virtual endpoint, and its audio is processed and played on the selected output.</summary>
        Running,

        /// <summary>Restoring the default outputs, stopping the session, and releasing its devices.</summary>
        Stopping,
    }

    /// <summary>Why processing is off or what the user must know after it ended, in a form the UI can localize.</summary>
    public enum AudioProcessingFailure
    {
        /// <summary>No active endpoint belongs to a supported virtual audio device.</summary>
        VirtualEndpointMissing,

        /// <summary>Several endpoints match the preferred virtual device, so the capture source is ambiguous.</summary>
        MultipleVirtualEndpoints,

        /// <summary>The virtual device was found, but its driver is too old or its version is unknown.</summary>
        VirtualEndpointUnsupported,

        /// <summary>The shared mix format of the virtual endpoint is not the internal route format.</summary>
        VirtualFormatUnsupported,

        /// <summary>Another application records from the virtual device and would receive the sound of the whole computer.</summary>
        VirtualEndpointInUse,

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

        /// <summary>Another running application instance controls the default outputs.</summary>
        RoutingInUse,

        /// <summary>The operating system did not move the default outputs to the virtual endpoint. Processing was not activated.</summary>
        SwitchFailed,

        /// <summary>A default output still names the virtual endpoint because it could not be restored. The recovery state is kept.</summary>
        RestoreFailed,

        /// <summary>Processing stopped normally, but a default output named the virtual endpoint before activation, so there is nothing to restore it to.</summary>
        VirtualStillDefault,

        /// <summary>The stored recovery state is damaged, so an interrupted activation cannot be undone automatically.</summary>
        RecoveryStateInvalid,
    }

    /// <summary>An immutable view of the processing state and the last failure.</summary>
    /// <param name="State">The current state.</param>
    /// <param name="Failure">The reason processing is off, or null after a normal stop or while no failure occurred.</param>
    /// <param name="Error">The exception behind <paramref name="Failure"/>, when one exists.</param>
    public sealed record AudioProcessingStatus(AudioProcessingState State, AudioProcessingFailure? Failure = null, Exception? Error = null);
}
