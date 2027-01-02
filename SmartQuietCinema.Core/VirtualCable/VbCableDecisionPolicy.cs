using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Core.VirtualCable
{
    /// <summary>
    /// Decides what may be done about the present state of VB-CABLE. It reads nothing and changes nothing: the same arguments always give the same decision.
    /// </summary>
    /// <remarks>
    /// It adds the rules of the product to the diagnosis of <see cref="VbCableEvaluator"/> and does not classify the state again. An operation needs a confirmed state,
    /// an acceptance for this operation and this state, and an application without unfinished audio work. Everything that is unknown prevents an operation.
    /// </remarks>
    public static class VbCableDecisionPolicy
    {
        /// <summary>
        /// The only endpoint that production processing uses: it records CABLE Input in loopback. CABLE Output and CABLE In 16ch keep the state that the user has chosen, also
        /// when they are disabled together with CABLE Input.
        /// </summary>
        private static readonly IReadOnlyList<VbCableEndpointKind> RequiredEndpoints = [VbCableEndpointKind.Playback];

        /// <summary>Decides for one diagnosis.</summary>
        /// <param name="diagnosis">A diagnosis that was made directly before.</param>
        /// <param name="conditions">The present situation of the application.</param>
        /// <param name="consent">The answer of the user, or null when the user was not asked.</param>
        /// <returns>The decision. Only <see cref="VbCableAuthorization.Authorized"/> permits an operation.</returns>
        public static VbCableDecision Decide(VbCableDiagnosis diagnosis, VbCableConditions conditions, VbCableConsent? consent = null)
        {
            ArgumentNullException.ThrowIfNull(diagnosis);
            ArgumentNullException.ThrowIfNull(conditions);
            (VbCableRecommendation recommendation, VbCableReason reason) = Recommend(diagnosis);
            if (GetOperation(recommendation) is not VbCableOperation operation) return new(diagnosis, recommendation, reason, VbCableAuthorization.NotApplicable, [], []);

            VbCableBlocker[] blockers = [.. FindBlockers(conditions)];
            VbCableAuthorization authorization = CheckConsent(operation, diagnosis.State, consent);
            if (authorization == VbCableAuthorization.Authorized && blockers.Length > 0) authorization = VbCableAuthorization.Blocked;
            return new(diagnosis, recommendation, reason, authorization, blockers, operation == VbCableOperation.EnableEndpoints ? RequiredEndpoints : []);
        }

        /// <summary>Selects the recommendation without any knowledge about the user and the application.</summary>
        /// <param name="diagnosis">The diagnosis.</param>
        /// <returns>The recommendation and its reason.</returns>
        internal static (VbCableRecommendation Recommendation, VbCableReason Reason) Recommend(VbCableDiagnosis diagnosis)
        {
            if (!Enum.IsDefined(diagnosis.State) || !Enum.IsDefined(diagnosis.Confidence)) return (VbCableRecommendation.ReviewManually, VbCableReason.UnknownValue);
            if (!VbCableEvaluator.IsConsistent(diagnosis)) return (VbCableRecommendation.InspectAgain, VbCableReason.ContradictoryDiagnosis);

            VbCableRecommendation recommendation = diagnosis.State switch
            {
                VbCableState.Usable => VbCableRecommendation.Preserve,
                VbCableState.NotInstalled => VbCableRecommendation.Install,
                VbCableState.PackageWithoutDevice => VbCableRecommendation.InstallOnRequest,
                VbCableState.DeviceDisabled => VbCableRecommendation.EnableDevice,
                VbCableState.EndpointDisabled => VbCableRecommendation.EnableEndpoints,
                VbCableState.RestartRequired => VbCableRecommendation.RestartWindows,
                // Missing parts can appear later. The diagnosis tells whether waiting can help.
                VbCableState.PlaybackEndpointMissing or VbCableState.RecordingEndpointMissing or VbCableState.IncompleteInstallation
                    => diagnosis.Action == VbCableAction.InspectAgain ? VbCableRecommendation.InspectAgain : VbCableRecommendation.ReviewManually,
                VbCableState.Unknown or VbCableState.InspectionFailed or VbCableState.InsufficientPermissions => VbCableRecommendation.InspectAgain,
                // The diagnosis can suggest a repair for a device problem. The product never repairs by itself, so only the user can look for the cause.
                VbCableState.DeviceProblem or VbCableState.PossiblyIncompatible or VbCableState.AmbiguousIdentity => VbCableRecommendation.ReviewManually,
                _ => VbCableRecommendation.ReviewManually,
            };
            if (GetOperation(recommendation) is not VbCableOperation operation) return (recommendation, VbCableReason.DiagnosedState);

            if (operation == VbCableOperation.Install)
            {
                if (diagnosis.Findings.Any(finding => finding is VbCableFinding.ArchitectureNotVerified or VbCableFinding.ArchitectureNotSupported)) return (VbCableRecommendation.ReviewManually, VbCableReason.ArchitectureNotVerified);
            }
            else if (diagnosis.Findings.Contains(VbCableFinding.ProviderUnknown)) return (VbCableRecommendation.ReviewManually, VbCableReason.IdentityUncertain);
            return diagnosis.Confidence == VbCableConfidence.Confirmed ? (recommendation, VbCableReason.DiagnosedState) : (VbCableRecommendation.InspectAgain, VbCableReason.StateNotConfirmed);
        }

        /// <summary>Gets the operation behind a recommendation.</summary>
        /// <param name="recommendation">The recommendation.</param>
        /// <returns>The operation, or null.</returns>
        internal static VbCableOperation? GetOperation(VbCableRecommendation recommendation) => recommendation switch
        {
            VbCableRecommendation.Install or VbCableRecommendation.InstallOnRequest => VbCableOperation.Install,
            VbCableRecommendation.EnableDevice => VbCableOperation.EnableDevice,
            VbCableRecommendation.EnableEndpoints => VbCableOperation.EnableEndpoints,
            _ => null,
        };

        /// <summary>Checks whether the answer of the user covers an operation.</summary>
        /// <param name="operation">The operation.</param>
        /// <param name="state">The present state.</param>
        /// <param name="consent">The answer, or null.</param>
        /// <returns><see cref="VbCableAuthorization.Authorized"/> or what is missing. An unknown answer counts as none.</returns>
        private static VbCableAuthorization CheckConsent(VbCableOperation operation, VbCableState state, VbCableConsent? consent)
        {
            VbCableConsentScope scope = operation == VbCableOperation.Install ? VbCableConsentScope.Installation : VbCableConsentScope.Activation;
            if (consent?.Scope != scope) return VbCableAuthorization.ConsentRequired;
            return consent.Answer switch
            {
                VbCableAnswer.Accepted => IsSameQuestion(scope, consent.State, state) ? VbCableAuthorization.Authorized : VbCableAuthorization.ConsentOutdated,
                VbCableAnswer.Declined => VbCableAuthorization.Declined,
                VbCableAnswer.Skipped => VbCableAuthorization.Skipped,
                VbCableAnswer.Cancelled => VbCableAuthorization.Cancelled,
                _ => VbCableAuthorization.ConsentRequired,
            };
        }

        /// <summary>
        /// Checks whether an acceptance still answers the present question. An installation needs the same state: VB-CABLE can have been removed on purpose after the
        /// question. An activation covers the device and its endpoints, because the endpoints become visible only after the device was enabled.
        /// </summary>
        /// <param name="scope">What was asked.</param>
        /// <param name="asked">The state at the question.</param>
        /// <param name="present">The present state.</param>
        /// <returns>Whether the acceptance is still valid.</returns>
        private static bool IsSameQuestion(VbCableConsentScope scope, VbCableState asked, VbCableState present)
            => asked == present || (scope == VbCableConsentScope.Activation && asked is VbCableState.DeviceDisabled or VbCableState.EndpointDisabled);

        /// <summary>Translates the existing states of the application. An unknown state prevents a change.</summary>
        /// <param name="conditions">The situation.</param>
        /// <returns>The blockers.</returns>
        internal static IEnumerable<VbCableBlocker> FindBlockers(VbCableConditions conditions)
        {
            VbCableBlocker? processing = conditions.Processing.State switch
            {
                AudioProcessingState.Off => null,
                AudioProcessingState.Running => VbCableBlocker.ProcessingActive,
                AudioProcessingState.Starting or AudioProcessingState.Stopping => VbCableBlocker.ProcessingChanging,
                AudioProcessingState.Reconnecting or AudioProcessingState.Suspended => VbCableBlocker.OutputMissing,
                AudioProcessingState.SleepSuspended or AudioProcessingState.WaitingAfterSleep or AudioProcessingState.AwaitingConfirmation => VbCableBlocker.SleepUnresolved,
                _ => VbCableBlocker.ProcessingUnknown,
            };
            if (processing is VbCableBlocker blocker) yield return blocker;
            if (!conditions.IsRecoveryChecked) yield return VbCableBlocker.RecoveryNotChecked;
            if (conditions.Processing.Restoration is not null) yield return VbCableBlocker.OutputRestorationPending;
            if (conditions.Applications.Pending.Count > 0) yield return VbCableBlocker.ApplicationRestorationPending;
            if (conditions.Applications.HasLostRecovery || conditions.Processing.Failure == AudioProcessingFailure.RecoveryStateInvalid) yield return VbCableBlocker.RecoveryInformationLost;
            if (conditions.Processing.Failure == AudioProcessingFailure.RoutingInUse) yield return VbCableBlocker.RoutingInUse;
            if (conditions.IsOperationRunning) yield return VbCableBlocker.OperationRunning;
        }
    }
}
