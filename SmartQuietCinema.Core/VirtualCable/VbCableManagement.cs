namespace SmartQuietCinema.Core.VirtualCable
{
    /// <summary>What the coordinator does at the moment.</summary>
    public enum VbCablePhase
    {
        /// <summary>Nothing. The user can act.</summary>
        Idle,

        /// <summary>It inspects VB-CABLE before an operation or because of a request.</summary>
        Checking,

        /// <summary>It waits for the answer in the UAC dialog of Windows.</summary>
        WaitingForPermission,

        /// <summary>Windows or the setup of the manufacturer works.</summary>
        Working,

        /// <summary>It checks the effect.</summary>
        Verifying,
    }

    /// <summary>How an operation ended, as the user has to know it. The details are in the log.</summary>
    public enum VbCableActionOutcome
    {
        /// <summary>VB-CABLE is usable. An independent inspection confirmed it.</summary>
        Succeeded,

        /// <summary>VB-CABLE was usable before, so nothing was changed.</summary>
        NotNeeded,

        /// <summary>The user declined the UAC dialog. Nothing was changed.</summary>
        Declined,

        /// <summary>Processing, a recovery or another state of the application prevented the operation. Nothing was changed.</summary>
        Blocked,

        /// <summary>The helper is missing. Nothing was changed.</summary>
        HelperMissing,

        /// <summary>The application is in a folder in which the helper must not get administrator rights, for example a portable copy. Nothing was changed.</summary>
        Unprotected,

        /// <summary>The package is not the examined one, or its signature is not valid. Nothing was changed.</summary>
        PackageRejected,

        /// <summary>An installer or another operation is running. Nothing was changed.</summary>
        Busy,

        /// <summary>Windows refused the access although the user had agreed.</summary>
        AccessDenied,

        /// <summary>The operation ended, and VB-CABLE does not work.</summary>
        Failed,

        /// <summary>The setup of the manufacturer or the call of Windows did not end in time. It is not interrupted.</summary>
        StillRunning,

        /// <summary>It is not known what happened.</summary>
        Uncertain,

        /// <summary>Windows needs a restart before VB-CABLE can work.</summary>
        RestartRequired,
    }

    /// <summary>Everything that the interface shows about VB-CABLE.</summary>
    /// <param name="Phase">The present activity.</param>
    /// <param name="Diagnosis">The last diagnosis, or null before the first one.</param>
    /// <param name="Operation">The last or the present operation, or null.</param>
    /// <param name="Outcome">The result of the last operation until the user has seen it, or null.</param>
    public sealed record VbCableManagementStatus(VbCablePhase Phase = VbCablePhase.Idle, VbCableDiagnosis? Diagnosis = null, VbCableOperation? Operation = null, VbCableActionOutcome? Outcome = null)
    {
        /// <summary>Gets the default roles that an operation moved to VB-CABLE and that still wait for their device.</summary>
        public IReadOnlyList<AudioDefaultRole> MovedRoles { get; init; } = [];

        /// <summary>Gets whether the manufacturer asks for a restart after this installation. VB-CABLE can work before it, but this is not guaranteed.</summary>
        public bool IsRestartRecommended { get; init; }

        /// <summary>Gets what helps according to the last diagnosis. It is a recommendation and never an authorization.</summary>
        public VbCableRecommendation Recommendation => Diagnosis is null ? VbCableRecommendation.None : VbCableDecisionPolicy.Recommend(Diagnosis).Recommendation;

        /// <summary>Gets whether an operation or a check is running.</summary>
        public bool IsBusy => Phase != VbCablePhase.Idle;
    }
}
