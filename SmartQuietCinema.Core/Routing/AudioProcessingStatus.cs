using SmartQuietCinema.Core.Models;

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

        /// <summary>
        /// The selected output disappeared while processing was running, and the application waits a limited time for it. No route exists and the
        /// default outputs keep naming the silent virtual endpoint, so nothing plays on another device.
        /// </summary>
        Reconnecting,

        /// <summary>
        /// The output is missing and the application has stopped waiting for it. The user has to select an output or turn processing off. If the output
        /// returns although it went missing during a sleep, <see cref="AwaitingConfirmation"/> follows.
        /// </summary>
        Suspended,

        /// <summary>
        /// The computer is about to sleep, or it has just resumed and the output is being checked. No route exists, and the default outputs keep naming the
        /// silent virtual endpoint unless they were already given back.
        /// </summary>
        SleepSuspended,

        /// <summary>
        /// The computer resumed, but the output is not available yet. The application waits a limited time for it, as in <see cref="Reconnecting"/>, but
        /// asks the user before it processes anything.
        /// </summary>
        WaitingAfterSleep,

        /// <summary>
        /// The computer resumed and the default outputs were given back, so Windows plays without processing. Processing is off until the user confirms
        /// that it should continue. There is no time limit.
        /// </summary>
        AwaitingConfirmation,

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

        /// <summary>Processing stopped normally, but a default output named the virtual endpoint before activation, so there is nothing to restore it to.</summary>
        VirtualStillDefault,

        /// <summary>The stored recovery state is damaged or cannot be read, so an interrupted activation cannot be undone automatically.</summary>
        RecoveryStateInvalid,
    }

    /// <summary>
    /// Default outputs that still name the silent virtual endpoint because their original outputs could not get them back. The recovery state is
    /// kept, and the application tries again when the devices change.
    /// </summary>
    /// <param name="OutputNames">The distinct display names of the original outputs. Empty when the system does not know them.</param>
    /// <param name="IsFailed">
    /// Whether an original output is available, but the restoration failed nevertheless. Otherwise the original outputs are unavailable.
    /// </param>
    /// <param name="Error">The technical reason of a failed restoration.</param>
    public sealed record PendingRestoration(IReadOnlyList<string> OutputNames, bool IsFailed = false, Exception? Error = null);

    /// <summary>What happened to an output that the user selected for the time after the application closes.</summary>
    public enum ExitOutputResult
    {
        /// <summary>Every default output that still waited names the selected output now, so the application can close.</summary>
        Applied,

        /// <summary>No default output waited anymore, for example because the original device returned just before. The selected output was not used.</summary>
        NotNeeded,

        /// <summary>The output is not available anymore or is not physical hardware. Nothing was changed.</summary>
        OutputUnavailable,

        /// <summary>The system did not assign the output. The recovery state is kept.</summary>
        Failed,
    }

    /// <summary>An immutable view of the processing state and the last failure.</summary>
    /// <param name="State">The current state.</param>
    /// <param name="Failure">
    /// The reason processing is off, or null after a normal stop or while no failure occurred. While processing is suspended, the reason a present
    /// output could not be used, or null when the output did not return in time. While a confirmation is awaited, why the last attempt failed.
    /// </param>
    /// <param name="Error">The exception behind <paramref name="Failure"/>, when one exists.</param>
    /// <param name="Output">The output that processing continues on when it returns or when the user confirms it; null while processing is on or off.</param>
    /// <param name="Restoration">
    /// The default outputs that should have been given back, or null. Independent of <paramref name="Failure"/>: a normal stop can leave one behind. While
    /// processing is active it is set only if the application was asked to close.
    /// </param>
    /// <param name="SleepCycle">
    /// The number of the sleep that interrupted processing, or zero when no sleep did. It identifies the question after the sleep, so an answer to an
    /// older question has no effect.
    /// </param>
    public sealed record AudioProcessingStatus(AudioProcessingState State, AudioProcessingFailure? Failure = null, Exception? Error = null, AudioOutputDevice? Output = null, PendingRestoration? Restoration = null, int SleepCycle = 0)
    {
        /// <summary>Gets whether processing was requested but has no output, so the user has to be told about it.</summary>
        public bool IsOutputLost => State is AudioProcessingState.Reconnecting or AudioProcessingState.Suspended or AudioProcessingState.WaitingAfterSleep;
    }
}
