namespace SmartQuietCinema.Core.VirtualCable
{
    /// <summary>Evaluates an attempt to install VB-CABLE or to enable its components. It reads nothing and changes nothing.</summary>
    /// <remarks>
    /// The independent diagnoses decide, and the exit code can only weaken a result. Exit code 0 was seen after an installation, after a call without an effect and after
    /// a removal, so it proves nothing. Other codes are not documented, so they get no meaning.
    /// </remarks>
    public static class VbCableResultEvaluator
    {
        /// <summary>Evaluates one attempt.</summary>
        /// <param name="attempt">The observed facts.</param>
        /// <returns>The result.</returns>
        public static VbCableResult Evaluate(VbCableAttempt attempt)
        {
            ArgumentNullException.ThrowIfNull(attempt);
            SortedSet<VbCableDoubt> doubts = [];
            VbCableOutcome outcome = IsContradictory(attempt) ? Doubt(VbCableDoubt.ContradictoryReport) : attempt.WasStarted ? DecideStarted(attempt, doubts) : DecideNotStarted(attempt, doubts);
            bool isRestartRequired = IsRestartReported(attempt) || attempt.After?.Findings.Contains(VbCableFinding.DeviceRestartRequired) == true, isRestartPending = attempt.After?.Findings.Contains(VbCableFinding.UnattributedRestartPending) == true;
            VbCableRestart restart = new(isRestartRequired, attempt is { Operation: VbCableOperation.Install, WasStarted: true, HasRestarted: false }, isRestartPending);
            return new(attempt, outcome, Recommend(attempt, outcome, doubts), restart, [.. doubts]);

            VbCableOutcome Doubt(VbCableDoubt doubt)
            {
                doubts.Add(doubt);
                return VbCableOutcome.Undetermined;
            }
        }

        /// <summary>Finds facts that exclude each other. Then no single one of them is trusted.</summary>
        /// <param name="attempt">The observed facts.</param>
        /// <returns>Whether the report is contradictory.</returns>
        private static bool IsContradictory(VbCableAttempt attempt)
        {
            const int NoError = 0; // The absence of an error is null, so this value is a mistake of the caller.
            if (!Enum.IsDefined(attempt.Operation) || attempt.NativeError == NoError) return true;
            if (!attempt.WasRequested && (attempt.WasStarted || attempt.HasEnded || attempt.HasTimedOut || attempt.NativeError is not null || attempt.ExitCode is not null)) return true;
            if (!attempt.WasStarted && attempt.HasEnded || !attempt.HasEnded && attempt.ExitCode is not null || attempt.HasEnded && attempt.HasTimedOut) return true;
            return attempt.WasStarted ? attempt.Operation == VbCableOperation.Install && attempt.NativeError is not null : attempt.WasCancelled && attempt.NativeError is not (null or VbCableAttempt.CancelledError);
        }

        /// <summary>Decides when nothing was started. The state of the device is no result of this attempt then.</summary>
        /// <param name="attempt">The observed facts.</param>
        /// <param name="doubts">Receives the doubts.</param>
        /// <returns>The outcome.</returns>
        private static VbCableOutcome DecideNotStarted(VbCableAttempt attempt, SortedSet<VbCableDoubt> doubts)
        {
            if (attempt.WasCancelled || attempt.NativeError == VbCableAttempt.CancelledError) return VbCableOutcome.Cancelled;
            if (!attempt.WasRequested) return VbCableOutcome.NotExecuted;
            if (attempt.NativeError is not null) return VbCableOutcome.Failed;
            doubts.Add(VbCableDoubt.StartNotObserved);
            return VbCableOutcome.Undetermined;
        }

        /// <summary>Decides for a started operation. Nothing is confirmed or failed before its end was observed and a reliable diagnosis exists.</summary>
        /// <param name="attempt">The observed facts.</param>
        /// <param name="doubts">Receives the doubts.</param>
        /// <returns>The outcome.</returns>
        private static VbCableOutcome DecideStarted(VbCableAttempt attempt, SortedSet<VbCableDoubt> doubts)
        {
            bool isInstallation = attempt.Operation == VbCableOperation.Install;
            if (attempt.WasCancelled) doubts.Add(VbCableDoubt.CancelledAfterStart);
            if (attempt.NativeError is not null) doubts.Add(VbCableDoubt.NativeErrorReported);
            if (!attempt.HasEnded) doubts.Add(VbCableDoubt.EndNotObserved);
            else if (attempt.ExitCode is null && isInstallation) doubts.Add(VbCableDoubt.ExitCodeMissing);
            if (attempt.ExitCode is not (null or 0)) doubts.Add(VbCableDoubt.ExitCodeNotZero);
            if (IsReliable(attempt.Before) && attempt.Before!.State == VbCableState.Usable) doubts.Add(VbCableDoubt.UsableBefore);
            else if (!IsReliable(attempt.Before) || !IsMeantFor(attempt.Operation, attempt.Before!.State)) doubts.Add(VbCableDoubt.StartStateUnclear);

            if (attempt.After is null) doubts.Add(VbCableDoubt.InspectionMissing);
            else if (!IsReliable(attempt.After)) doubts.Add(VbCableDoubt.InspectionUncertain);
            if (!attempt.HasEnded || !IsReliable(attempt.After)) return VbCableOutcome.Undetermined;

            VbCableDiagnosis after = attempt.After!;
            if (IsRestartReported(attempt) || after.Findings.Contains(VbCableFinding.DeviceRestartRequired)) return VbCableOutcome.RestartRequired;
            if (after.State == VbCableState.Usable)
            {
                if (after.Confidence != VbCableConfidence.Confirmed) doubts.Add(VbCableDoubt.InspectionUncertain);
                return doubts.Count == 0 ? VbCableOutcome.Confirmed : VbCableOutcome.Unconfirmed;
            }

            if (attempt.Operation == VbCableOperation.EnableDevice && VbCableDecisionPolicy.Recommend(after).Recommendation == VbCableRecommendation.EnableEndpoints) return VbCableOutcome.EndpointsRemaining;
            if (attempt.ExitCode == 0) doubts.Add(VbCableDoubt.ExitCodeZeroWithoutSuccess);
            if (!attempt.IsInspectionRepeated) doubts.Add(VbCableDoubt.InspectionNotRepeated);
            return attempt.IsInspectionRepeated && !attempt.WasCancelled && !IsInitializing(attempt) && IsFailure(isInstallation, after.State) ? VbCableOutcome.Failed : VbCableOutcome.Undetermined;
        }

        /// <summary>Checks whether the call that enables the device reported a needed restart. An error of the start of the setup and its exit code never have this meaning.</summary>
        /// <param name="attempt">The observed facts.</param>
        /// <returns>Whether Windows asked for a restart.</returns>
        private static bool IsRestartReported(VbCableAttempt attempt) => attempt is { Operation: VbCableOperation.EnableDevice, WasStarted: true, NativeError: VbCableAttempt.RestartRequiredError };

        /// <summary>Checks whether a diagnosis is good enough to compare the states before and after.</summary>
        /// <param name="diagnosis">The diagnosis, or null.</param>
        /// <returns>Whether it can be used.</returns>
        private static bool IsReliable(VbCableDiagnosis? diagnosis)
            => diagnosis is not null && Enum.IsDefined(diagnosis.State) && diagnosis.Confidence is VbCableConfidence.Likely or VbCableConfidence.Confirmed && VbCableEvaluator.IsConsistent(diagnosis);

        /// <summary>Checks whether an operation starts from the state that <see cref="VbCableDecisionPolicy"/> accepts for it.</summary>
        /// <param name="operation">The operation.</param>
        /// <param name="state">The state before.</param>
        /// <returns>Whether the state fits.</returns>
        private static bool IsMeantFor(VbCableOperation operation, VbCableState state) => operation switch
        {
            VbCableOperation.Install => state is VbCableState.NotInstalled or VbCableState.PackageWithoutDevice,
            VbCableOperation.EnableDevice => state == VbCableState.DeviceDisabled,
            VbCableOperation.EnableEndpoints => state == VbCableState.EndpointDisabled,
            _ => false,
        };

        /// <summary>
        /// Checks whether the device was enabled and only its endpoints are still missing. Windows creates them by itself, so neither a failure is proven nor would it help the
        /// user to enable the device by hand.
        /// </summary>
        /// <param name="attempt">The facts with a reliable diagnosis after the operation.</param>
        /// <returns>Whether only time or a new inspection can help.</returns>
        private static bool IsInitializing(VbCableAttempt attempt)
            => attempt.Operation == VbCableOperation.EnableDevice && attempt.After!.Device is { ProblemCode: 0 } && VbCableDecisionPolicy.Recommend(attempt.After).Recommendation == VbCableRecommendation.InspectAgain;

        /// <summary>
        /// Checks whether a state proves that an ended operation did not reach its aim. A disabled component after an installation is no failure, because it only has to be
        /// enabled. An unsuitable or ambiguous driver proves nothing about the operation.
        /// </summary>
        /// <param name="isInstallation">Whether the operation was an installation.</param>
        /// <param name="state">The reliable state after the operation.</param>
        /// <returns>Whether the operation failed.</returns>
        private static bool IsFailure(bool isInstallation, VbCableState state) => state switch
        {
            VbCableState.NotInstalled or VbCableState.PackageWithoutDevice or VbCableState.DeviceProblem or VbCableState.IncompleteInstallation
                or VbCableState.PlaybackEndpointMissing or VbCableState.RecordingEndpointMissing => true,
            VbCableState.DeviceDisabled or VbCableState.EndpointDisabled => !isInstallation,
            _ => false,
        };

        /// <summary>Selects the next step. It never recommends the same operation again and never turns a failed activation into an installation.</summary>
        /// <param name="attempt">The observed facts.</param>
        /// <param name="outcome">The outcome.</param>
        /// <param name="doubts">The doubts.</param>
        /// <returns>The recommendation.</returns>
        private static VbCableRecommendation Recommend(VbCableAttempt attempt, VbCableOutcome outcome, SortedSet<VbCableDoubt> doubts)
        {
            bool isInstallation = attempt.Operation == VbCableOperation.Install;
            switch (outcome)
            {
                case VbCableOutcome.NotExecuted or VbCableOutcome.Cancelled: return VbCableRecommendation.None;
                case VbCableOutcome.Confirmed or VbCableOutcome.Unconfirmed: return VbCableRecommendation.Preserve;
                case VbCableOutcome.RestartRequired: return VbCableRecommendation.RestartWindows;
                case VbCableOutcome.EndpointsRemaining: return VbCableRecommendation.EnableEndpoints;
                case VbCableOutcome.Failed when !attempt.WasStarted: return isInstallation ? VbCableRecommendation.ReviewManually : VbCableRecommendation.EnableManually;
            }

            if (!IsReliable(attempt.After) || doubts.Contains(VbCableDoubt.ContradictoryReport) || doubts.Contains(VbCableDoubt.StartNotObserved) || doubts.Contains(VbCableDoubt.EndNotObserved)
                || doubts.Contains(VbCableDoubt.InspectionNotRepeated) || IsInitializing(attempt)) return VbCableRecommendation.InspectAgain;
            bool isDisabled = attempt.After!.State is VbCableState.DeviceDisabled or VbCableState.EndpointDisabled;
            if (!isDisabled) return VbCableRecommendation.ReviewManually;
            return isInstallation ? VbCableDecisionPolicy.Recommend(attempt.After).Recommendation : VbCableRecommendation.EnableManually;
        }
    }
}
