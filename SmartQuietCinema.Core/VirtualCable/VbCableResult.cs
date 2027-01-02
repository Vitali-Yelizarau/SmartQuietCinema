namespace SmartQuietCinema.Core.VirtualCable
{
    /// <summary>
    /// Everything that is known about one attempt to change VB-CABLE. The caller only reports what it observed. A value that was not observed stays at its default, and
    /// is never filled with an assumption.
    /// </summary>
    /// <param name="Operation">The operation.</param>
    /// <param name="Before">The diagnosis directly before the operation, or null when it is not known.</param>
    public sealed record VbCableAttempt(VbCableOperation Operation, VbCableDiagnosis? Before)
    {
        /// <summary>Windows error ERROR_ACCESS_DENIED.</summary>
        public const int AccessDeniedError = 5;

        /// <summary>Windows error ERROR_CANCELLED. Windows returned it when the user declined the UAC dialog.</summary>
        public const int CancelledError = 1223;

        /// <summary>
        /// Windows error ERROR_SUCCESS_REBOOT_REQUIRED. It has this meaning only as the <see cref="NativeError"/> of a started <see cref="VbCableOperation.EnableDevice"/>, whose
        /// adapter reports it for CR_NEED_RESTART. The same number as an <see cref="ExitCode"/> of the setup is as undocumented as every other one.
        /// </summary>
        public const int RestartRequiredError = 3010;

        /// <summary>Gets whether the execution was requested. False for a blocked operation or one without consent.</summary>
        public bool WasRequested { get; init; }

        /// <summary>Gets whether the setup process, or the call of Windows for an activation, really started.</summary>
        public bool WasStarted { get; init; }

        /// <summary>Gets whether the user cancelled in the application.</summary>
        public bool WasCancelled { get; init; }

        /// <summary>
        /// Gets the Win32 error of Windows, or null for none. For an installation it is the error of the start of the process, for an activation also the error of the call.
        /// Never the exit code of the setup.
        /// </summary>
        public int? NativeError { get; init; }

        /// <summary>Gets the exit code of the process, or null when it is unknown. Its meaning is not documented by the manufacturer.</summary>
        public int? ExitCode { get; init; }

        /// <summary>Gets whether the end of the process or the call was observed.</summary>
        public bool HasEnded { get; init; }

        /// <summary>Gets whether the caller stopped waiting. The setup can still be running.</summary>
        public bool HasTimedOut { get; init; }

        /// <summary>Gets the independent diagnosis after the operation, or null when there is none.</summary>
        public VbCableDiagnosis? After { get; init; }

        /// <summary>Gets whether <see cref="After"/> was repeated after a delay. Windows creates devices and endpoints some time later, so the first absence proves no failure.</summary>
        public bool IsInspectionRepeated { get; init; }

        /// <summary>Gets whether Windows was started again between the operation and <see cref="After"/>.</summary>
        public bool HasRestarted { get; init; }
    }

    /// <summary>How an operation ended. The state of the device and the need for a restart are separate, see <see cref="VbCableResult"/>.</summary>
    public enum VbCableOutcome
    {
        /// <summary>It is not known whether the operation is complete.</summary>
        Undetermined,

        /// <summary>The operation was never requested, for example because it was blocked.</summary>
        NotExecuted,

        /// <summary>The user cancelled or declined the UAC dialog before anything started.</summary>
        Cancelled,

        /// <summary>The diagnoses before and after show that the operation made VB-CABLE usable, and nothing contradicts it.</summary>
        Confirmed,

        /// <summary>VB-CABLE works, but it is not proven that this operation did it. See <see cref="VbCableResult.Doubts"/>.</summary>
        Unconfirmed,

        /// <summary>The device is enabled, but required endpoints are disabled. The same consent covers them. Decide again with the new diagnosis.</summary>
        EndpointsRemaining,

        /// <summary>Windows needs a restart for this device. Only an inspection after it can decide.</summary>
        RestartRequired,

        /// <summary>The operation could not be started, or it ended and VB-CABLE is not usable.</summary>
        Failed,
    }

    /// <summary>A fact that prevents or weakens a confirmation. It stays visible in every outcome.</summary>
    public enum VbCableDoubt
    {
        /// <summary>The reported facts exclude each other, for example an exit code without a started process.</summary>
        ContradictoryReport,

        /// <summary>It was not observed whether the operation started.</summary>
        StartNotObserved,

        /// <summary>The user cancelled after the start, which does not end or undo the operation.</summary>
        CancelledAfterStart,

        /// <summary>Windows reported an error for a started activation.</summary>
        NativeErrorReported,

        /// <summary>The end was not observed, so the operation can still be running.</summary>
        EndNotObserved,

        /// <summary>The exit code of the setup is unknown.</summary>
        ExitCodeMissing,

        /// <summary>The exit code is not zero. Its meaning is unknown.</summary>
        ExitCodeNotZero,

        /// <summary>The exit code is zero, but VB-CABLE is not usable.</summary>
        ExitCodeZeroWithoutSuccess,

        /// <summary>VB-CABLE was usable before, so its present state does not prove an effect.</summary>
        UsableBefore,

        /// <summary>The state before is unknown, uncertain or not the one that this operation is meant for.</summary>
        StartStateUnclear,

        /// <summary>There is no diagnosis after the operation.</summary>
        InspectionMissing,

        /// <summary>The diagnosis after the operation is uncertain or contradictory.</summary>
        InspectionUncertain,

        /// <summary>VB-CABLE is not usable yet, and the inspection was not repeated after a delay.</summary>
        InspectionNotRepeated,
    }

    /// <summary>The three independent reasons for a restart. None of them replaces another one, and none starts a restart.</summary>
    /// <param name="IsRequiredForDevice">Whether Windows reports it for the device of VB-CABLE.</param>
    /// <param name="IsRequestedByManufacturer">Whether the setup was started and Windows was not restarted since. The manufacturer documents this restart, also when VB-CABLE already works.</param>
    /// <param name="IsPendingForUnknownReason">Whether Windows waits for a restart for any reason. Never attributed to VB-CABLE.</param>
    public sealed record VbCableRestart(bool IsRequiredForDevice, bool IsRequestedByManufacturer, bool IsPendingForUnknownReason);

    /// <summary>The evaluated result of an attempt. There is deliberately no single success flag.</summary>
    /// <param name="Attempt">The observed facts, including the diagnosis after the operation.</param>
    /// <param name="Outcome">How the operation ended.</param>
    /// <param name="Recommendation">What to do next. It authorizes nothing.</param>
    /// <param name="Restart">The reasons for a restart.</param>
    /// <param name="Doubts">All doubts and contradictions, in the order of <see cref="VbCableDoubt"/>.</param>
    public sealed record VbCableResult(VbCableAttempt Attempt, VbCableOutcome Outcome, VbCableRecommendation Recommendation, VbCableRestart Restart, IReadOnlyList<VbCableDoubt> Doubts);
}
