namespace SmartQuietCinema.Core.VirtualCable
{
    /// <summary>The overall state of the standard VB-CABLE. The names are written to the log and to reports, so they must stay stable.</summary>
    public enum VbCableState
    {
        /// <summary>The state could not be determined, because an important part of the information is missing. Nothing may be changed because of it.</summary>
        Unknown,

        /// <summary>The device and CABLE Input work, CABLE Output exists, and the driver is not older than the verified one. CABLE Output can be disabled, because processing does not need it.</summary>
        Usable,

        /// <summary>Neither a device nor a driver package exists. This is only reported when both were read completely.</summary>
        NotInstalled,

        /// <summary>Windows keeps the driver package, but no device exists.</summary>
        PackageWithoutDevice,

        /// <summary>The device exists, but is disabled.</summary>
        DeviceDisabled,

        /// <summary>Windows reports a problem of the device.</summary>
        DeviceProblem,

        /// <summary>The device works, but CABLE Input does not exist.</summary>
        PlaybackEndpointMissing,

        /// <summary>The device works, but CABLE Output does not exist.</summary>
        RecordingEndpointMissing,

        /// <summary>CABLE Input is disabled in the Windows sound settings. A disabled CABLE Output alone does not lead to this state.</summary>
        EndpointDisabled,

        /// <summary>Only remains exist, or a device without any endpoint.</summary>
        IncompleteInstallation,

        /// <summary>The driver or the architecture was not verified with the processing and can be unsuitable.</summary>
        PossiblyIncompatible,

        /// <summary>Windows reports for this device that it needs a restart.</summary>
        RestartRequired,

        /// <summary>Several devices or endpoints match, or the device does not come from the expected provider.</summary>
        AmbiguousIdentity,

        /// <summary>Windows refused the access to the devices.</summary>
        InsufficientPermissions,

        /// <summary>The devices could not be read, or the inspection took too long.</summary>
        InspectionFailed,
    }

    /// <summary>How reliable the overall state is.</summary>
    public enum VbCableConfidence
    {
        /// <summary>Important information is missing, so the state is only a hint.</summary>
        Uncertain,

        /// <summary>The findings fit, but the state can be temporary or another explanation exists.</summary>
        Likely,

        /// <summary>Windows reported everything that the state depends on.</summary>
        Confirmed,
    }

    /// <summary>
    /// What can help. It is a recommendation for a person and never an authorization: no caller may install, repair, enable or remove anything because of it without
    /// asking the user.
    /// </summary>
    public enum VbCableAction
    {
        /// <summary>Nothing has to be done.</summary>
        None,

        /// <summary>Inspect again later. The state can be temporary, or the information is incomplete.</summary>
        InspectAgain,

        /// <summary>Enable the device in the Windows Device Manager. A new installation is not necessary for this.</summary>
        EnableDevice,

        /// <summary>Enable CABLE Input in the Windows sound settings. A new installation is not necessary for this.</summary>
        EnableEndpoint,

        /// <summary>Restart Windows when it suits the user.</summary>
        RestartWindows,

        /// <summary>A person has to look at the findings, because no single step is known to help.</summary>
        ReviewManually,

        /// <summary>Offer the installation. Only possible for the confirmed state <see cref="VbCableState.NotInstalled"/>.</summary>
        OfferInstallation,

        /// <summary>Offer to run the setup of the manufacturer again.</summary>
        OfferRepair,
    }

    /// <summary>A single fact or doubt behind the overall state.</summary>
    public enum VbCableFinding
    {
        /// <summary>The list of devices could not be read.</summary>
        DevicesUnreadable,

        /// <summary>The list of endpoints could not be read.</summary>
        EndpointsUnreadable,

        /// <summary>The driver packages could not be read.</summary>
        PackagesUnreadable,

        /// <summary>The state of the audio services could not be read.</summary>
        AudioServicesUnreadable,

        /// <summary>It could not be read whether Windows waits for a restart.</summary>
        SystemRestartUnreadable,

        /// <summary>Windows refused the access to a part.</summary>
        AccessDenied,

        /// <summary>The inspection did not end in time.</summary>
        TimedOut,

        /// <summary>A device or an endpoint disappeared during the inspection.</summary>
        ChangedDuringInspection,

        /// <summary>More than one standard VB-CABLE device is present.</summary>
        SeveralDevices,

        /// <summary>More than one endpoint could be CABLE Input.</summary>
        SeveralPlaybackEndpoints,

        /// <summary>More than one endpoint could be CABLE Output.</summary>
        SeveralRecordingEndpoints,

        /// <summary>The driver has the hardware ID of VB-CABLE, but another provider.</summary>
        UnexpectedProvider,

        /// <summary>The provider of the driver is unknown.</summary>
        ProviderUnknown,

        /// <summary>The device is disabled.</summary>
        DeviceDisabled,

        /// <summary>Windows reports a problem of the device.</summary>
        DeviceProblem,

        /// <summary>The problem code of the device could not be read.</summary>
        DeviceStatusUnknown,

        /// <summary>Windows reports for the device itself that it needs a restart.</summary>
        DeviceRestartRequired,

        /// <summary>Windows waits for a restart. The reason is unknown and is not attributed to VB-CABLE.</summary>
        UnattributedRestartPending,

        /// <summary>CABLE Input does not exist.</summary>
        PlaybackMissing,

        /// <summary>CABLE Input is disabled.</summary>
        PlaybackDisabled,

        /// <summary>CABLE Output does not exist.</summary>
        RecordingMissing,

        /// <summary>CABLE Output is disabled. The processing does not need it, so this can be a choice of the user and has to be kept.</summary>
        RecordingDisabled,

        /// <summary>CABLE In 16ch is missing or disabled. The processing does not need it.</summary>
        LinePlaybackUnavailable,

        /// <summary>Existing endpoints do not tell to which device they belong.</summary>
        UnattributedEndpoints,

        /// <summary>The Windows audio services do not run, so missing endpoints prove nothing about the driver.</summary>
        AudioServicesStopped,

        /// <summary>The driver is older than the oldest verified version.</summary>
        DriverOlderThanVerified,

        /// <summary>The driver is newer than the verified version.</summary>
        DriverNewerThanVerified,

        /// <summary>The version of the driver is unknown.</summary>
        DriverVersionUnknown,

        /// <summary>The project has not verified VB-CABLE on this processor architecture.</summary>
        ArchitectureNotVerified,

        /// <summary>The manufacturer has no current driver for this processor architecture.</summary>
        ArchitectureNotSupported,

        /// <summary>A device works, but its driver package was not found.</summary>
        PackageMissing,

        /// <summary>Windows keeps a driver package of another version than the installed driver.</summary>
        PackageVersionDiffers,

        /// <summary>Records of removed devices or endpoints exist. They are normal and harmless.</summary>
        StaleRecords,

        /// <summary>Other VB-Audio products are present. They were not counted as VB-CABLE.</summary>
        OtherProductsPresent,
    }

    /// <summary>The conclusion of one inspection.</summary>
    /// <param name="State">The overall state.</param>
    /// <param name="Confidence">How reliable the state is.</param>
    /// <param name="Action">What can help. It never authorizes a change.</param>
    /// <param name="Findings">All facts and doubts, in the order of <see cref="VbCableFinding"/>.</param>
    /// <param name="IsUsableForProcessing">
    /// Whether the rules of the processing for the device, the driver version and CABLE Input are fulfilled. This can be true although the overall state is not
    /// <see cref="VbCableState.Usable"/>, for example while CABLE Output is missing, because processing does not need it.
    /// </param>
    public sealed record VbCableDiagnosis(VbCableState State, VbCableConfidence Confidence, VbCableAction Action, IReadOnlyList<VbCableFinding> Findings, bool IsUsableForProcessing)
    {
        /// <summary>Gets the only present device, or null when none or several exist.</summary>
        public VbCableDevice? Device { get; init; }

        /// <summary>Gets what was found, or null when no inspection ended.</summary>
        public VbCableInventory? Inventory { get; init; }
    }
}
