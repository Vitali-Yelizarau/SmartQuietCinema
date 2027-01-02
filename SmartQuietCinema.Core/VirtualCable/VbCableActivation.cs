namespace SmartQuietCinema.Core.VirtualCable
{
    /// <summary>What the last check of the device directly before the call has found.</summary>
    public enum VbCableTarget
    {
        /// <summary>No device was looked for, because the diagnosis does not name exactly one disabled device.</summary>
        NotSearched,

        /// <summary>The same device exists, is disabled, and has the exact hardware ID and the expected provider.</summary>
        Confirmed,

        /// <summary>The device disappeared since the diagnosis.</summary>
        Missing,

        /// <summary>Another device has the instance ID now, its provider is not the expected one, or its problem changed.</summary>
        Changed,

        /// <summary>Somebody else enabled the device since the diagnosis.</summary>
        AlreadyEnabled,

        /// <summary>Windows did not answer the check.</summary>
        Unreadable,
    }

    /// <summary>The answer of <see cref="Interfaces.IVbCableDeviceEnabler"/>. It is no proof of success: only an inspection after the call shows the effect.</summary>
    /// <param name="Diagnosis">The diagnosis that the target comes from.</param>
    /// <param name="Target">The result of the last check before the call.</param>
    public sealed record VbCableEnableReport(VbCableDiagnosis Diagnosis, VbCableTarget Target)
    {
        /// <summary>Gets whether the function of the system that enables a device was called.</summary>
        public bool WasCalled { get; init; }

        /// <summary>Gets the Win32 error of the call or of the check, or null for none.</summary>
        public int? NativeError { get; init; }

        /// <summary>Gets the original result of the system before its conversion to <see cref="NativeError"/>, for the log. For Windows this is a <c>CONFIGRET</c>.</summary>
        public int? NativeResult { get; init; }
    }

    /// <summary>
    /// What a caller has to tell the user about an attempt to enable the device. It summarizes the facts in <see cref="VbCableActivationResult"/> and never replaces them.
    /// </summary>
    public enum VbCableActivationStatus
    {
        /// <summary>Nothing was called: another attempt is still running.</summary>
        AlreadyRunning,

        /// <summary>Nothing was called: the consent is missing or outdated, or the application has unfinished audio work. See <see cref="VbCableDecision.Authorization"/>.</summary>
        NotAuthorized,

        /// <summary>Nothing was called: the state does not permit an activation or is not known. See <see cref="VbCableDecision.Recommendation"/>.</summary>
        NotPossible,

        /// <summary>Nothing was called: the device is enabled already. CABLE Input can still be disabled, see <see cref="VbCableActivationResult.Decision"/>.</summary>
        AlreadyEnabled,

        /// <summary>No VB-CABLE device exists, or it disappeared before or during the attempt.</summary>
        DeviceMissing,

        /// <summary>Nothing was called: the device is not the one from the diagnosis any more.</summary>
        DeviceChanged,

        /// <summary>It is not certain which device is the standard VB-CABLE.</summary>
        AmbiguousIdentity,

        /// <summary>The user cancelled, or declined the UAC dialog, before anything was called.</summary>
        Cancelled,

        /// <summary>The device was enabled, and an independent inspection confirms that processing can use VB-CABLE.</summary>
        Ready,

        /// <summary>VB-CABLE is usable, but something contradicts the success of this attempt. See <see cref="VbCableResult.Doubts"/>.</summary>
        ReadyUnconfirmed,

        /// <summary>The device is enabled, and CABLE Input is still disabled. The same consent covers it.</summary>
        InputDisabled,

        /// <summary>The device is enabled, but Windows has not created all endpoints yet. Inspect again later and do not repeat the call.</summary>
        Initializing,

        /// <summary>Windows needs a restart for this device.</summary>
        RestartRequired,

        /// <summary>Windows refused the access. The call needs administrator rights.</summary>
        ElevationRequired,

        /// <summary>Windows reported another error, and VB-CABLE is not usable.</summary>
        NativeError,

        /// <summary>The call returned, but a complete inspection shows that the device does not work.</summary>
        NotReady,

        /// <summary>The call returned, but no reliable inspection exists afterwards.</summary>
        NotVerified,

        /// <summary>The call did not return in time or was followed by a cancellation, so its effect is not known. It is never undone.</summary>
        Inconclusive,
    }

    /// <summary>The result of one attempt to enable the device.</summary>
    /// <param name="Status">The summary for the user.</param>
    /// <param name="Result">The facts and their evaluation, including both diagnoses, the error of Windows and all doubts.</param>
    /// <param name="Decision">The decision directly before the call, or null when it was not reached.</param>
    /// <param name="Report">The answer of the platform, or null when there is none.</param>
    /// <param name="Error">An unexpected error for the log, or null.</param>
    public sealed record VbCableActivationResult(VbCableActivationStatus Status, VbCableResult Result, VbCableDecision? Decision = null, VbCableEnableReport? Report = null, Exception? Error = null);
}
