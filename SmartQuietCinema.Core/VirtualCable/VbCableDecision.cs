using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Core.VirtualCable
{
    /// <summary>A change of VB-CABLE that a later caller can perform. There is no removal: that needs its own separate decision of the user.</summary>
    public enum VbCableOperation
    {
        /// <summary>Run the setup of the manufacturer.</summary>
        Install,

        /// <summary>Enable the existing, disabled device.</summary>
        EnableDevice,

        /// <summary>Enable the disabled endpoint that processing requires, which is CABLE Input. Never CABLE Output or CABLE In 16ch.</summary>
        EnableEndpoints,
    }

    /// <summary>What to do about the present state of VB-CABLE. It is never an authorization, see <see cref="VbCableDecision.Authorization"/>.</summary>
    public enum VbCableRecommendation
    {
        /// <summary>Nothing. An operation was not executed or was cancelled.</summary>
        None,

        /// <summary>Keep the working installation exactly as it is, also when a newer driver exists.</summary>
        Preserve,

        /// <summary>Offer the installation.</summary>
        Install,

        /// <summary>Install only if the user asks for it. VB-CABLE was possibly removed on purpose, so nothing is offered, reported as a defect or repaired.</summary>
        InstallOnRequest,

        /// <summary>Offer to enable the existing device.</summary>
        EnableDevice,

        /// <summary>Offer to enable the endpoints in <see cref="VbCableDecision.Endpoints"/>.</summary>
        EnableEndpoints,

        /// <summary>
        /// The application could not enable a component, so explain how the user can do it: a device in the Device Manager, an endpoint in the sound settings. Never
        /// replaced by a new installation.
        /// </summary>
        EnableManually,

        /// <summary>Restart Windows when it suits the user.</summary>
        RestartWindows,

        /// <summary>Inspect again later. The state can be temporary, or the information is incomplete.</summary>
        InspectAgain,

        /// <summary>Change nothing. A person has to look at the findings.</summary>
        ReviewManually,
    }

    /// <summary>Why a recommendation was made.</summary>
    public enum VbCableReason
    {
        /// <summary>The diagnosed state itself, see <see cref="VbCableDiagnosis.State"/> and its findings.</summary>
        DiagnosedState,

        /// <summary>The state would allow a change, but it is not confirmed.</summary>
        StateNotConfirmed,

        /// <summary>It is not proven that the disabled component belongs to the standard VB-CABLE.</summary>
        IdentityUncertain,

        /// <summary>The installation was not verified on this processor architecture.</summary>
        ArchitectureNotVerified,

        /// <summary>The diagnosis does not follow from its own inventory, so nothing in it can be trusted.</summary>
        ContradictoryDiagnosis,

        /// <summary>The diagnosis contains a state or a confidence that this version does not know.</summary>
        UnknownValue,
    }

    /// <summary>What the user was asked. An answer never covers anything else.</summary>
    public enum VbCableConsentScope
    {
        /// <summary>The installation with the setup of the manufacturer.</summary>
        Installation,

        /// <summary>
        /// The button "Enable device": everything that is required and disabled, first the device and then CABLE Input. The click itself is the consent, so no second
        /// question follows.
        /// </summary>
        Activation,
    }

    /// <summary>The answer of the user.</summary>
    public enum VbCableAnswer
    {
        /// <summary>The user was not asked yet. Never treated as an acceptance.</summary>
        NotAsked,

        /// <summary>The user explicitly accepted after being informed.</summary>
        Accepted,

        /// <summary>The user declined.</summary>
        Declined,

        /// <summary>The user continued without the optional component.</summary>
        Skipped,

        /// <summary>The user cancelled the operation.</summary>
        Cancelled,
    }

    /// <summary>
    /// The answer of the user to one question. Valid for one attempt: a caller must not store it or use it for a later one. No answer prevents the installation or the
    /// use of SmartQuietCinema itself.
    /// </summary>
    /// <param name="Scope">What the user was asked.</param>
    /// <param name="Answer">The answer.</param>
    /// <param name="State">The state that was shown to the user with the question.</param>
    public sealed record VbCableConsent(VbCableConsentScope Scope, VbCableAnswer Answer, VbCableState State);

    /// <summary>Whether the recommended operation may be executed now.</summary>
    public enum VbCableAuthorization
    {
        /// <summary>The recommendation is no operation of the application.</summary>
        NotApplicable,

        /// <summary>The user has not answered this question yet.</summary>
        ConsentRequired,

        /// <summary>The user accepted, but the state has changed since then. Ask again.</summary>
        ConsentOutdated,

        /// <summary>The user declined.</summary>
        Declined,

        /// <summary>The user continues without the component.</summary>
        Skipped,

        /// <summary>The user cancelled.</summary>
        Cancelled,

        /// <summary>The user accepted, but <see cref="VbCableDecision.Blockers"/> prevent every change now.</summary>
        Blocked,

        /// <summary>The operation may be executed for exactly the state that was evaluated.</summary>
        Authorized,
    }

    /// <summary>A condition of the application that prevents every change of VB-CABLE.</summary>
    public enum VbCableBlocker
    {
        /// <summary>Audio is being processed.</summary>
        ProcessingActive,

        /// <summary>Processing is starting or stopping.</summary>
        ProcessingChanging,

        /// <summary>Processing waits for its missing output device or for another one.</summary>
        OutputMissing,

        /// <summary>A sleep is not resolved yet: the application waits for the output or for the answer of the user.</summary>
        SleepUnresolved,

        /// <summary>The state of processing is unknown to this version.</summary>
        ProcessingUnknown,

        /// <summary>The application has not looked for an interrupted session yet.</summary>
        RecoveryNotChecked,

        /// <summary>Windows outputs still wait for their original device.</summary>
        OutputRestorationPending,

        /// <summary>Applications still wait for their own output.</summary>
        ApplicationRestorationPending,

        /// <summary>Stored information about an interrupted session is damaged, and the user has not resolved it yet.</summary>
        RecoveryInformationLost,

        /// <summary>Another instance of the application controls the outputs.</summary>
        RoutingInUse,

        /// <summary>Another change of a driver or a device is running.</summary>
        OperationRunning,
    }

    /// <summary>The situation of the application, taken from its existing states. Read it directly before each decision.</summary>
    /// <param name="Processing">The status of <see cref="AudioProcessingController"/>.</param>
    /// <param name="Applications">The status of <see cref="ApplicationProcessing"/>, or <see cref="ApplicationProcessingStatus.Empty"/> where it is not supported.</param>
    /// <param name="IsRecoveryChecked">Whether <see cref="AudioProcessingController.RecoverAsync"/> has ended. Before that an interrupted session is not visible in the states.</param>
    /// <param name="IsOperationRunning">Whether another change of a driver or a device is running.</param>
    public sealed record VbCableConditions(AudioProcessingStatus Processing, ApplicationProcessingStatus Applications, bool IsRecoveryChecked, bool IsOperationRunning);

    /// <summary>The decision for one diagnosis, one situation and one answer. It is valid only for these, so a caller decides again directly before an operation.</summary>
    /// <param name="Diagnosis">The evaluated diagnosis, including whether processing can already use VB-CABLE.</param>
    /// <param name="Recommendation">What to do.</param>
    /// <param name="Reason">Why.</param>
    /// <param name="Authorization">Whether the operation may be executed.</param>
    /// <param name="Blockers">Everything that prevents a change now. Also filled before the user is asked. Empty when no operation is recommended.</param>
    /// <param name="Endpoints">The endpoints to enable. Only for <see cref="VbCableRecommendation.EnableEndpoints"/>.</param>
    public sealed record VbCableDecision(VbCableDiagnosis Diagnosis, VbCableRecommendation Recommendation, VbCableReason Reason, VbCableAuthorization Authorization, IReadOnlyList<VbCableBlocker> Blockers, IReadOnlyList<VbCableEndpointKind> Endpoints)
    {
        /// <summary>Gets the operation that the recommendation stands for, or null.</summary>
        public VbCableOperation? Operation => VbCableDecisionPolicy.GetOperation(Recommendation);
    }
}
