using SmartQuietCinema.Core.VirtualCable;

namespace SmartQuietCinema.Tests;

/// <summary>Checks how attempts to change VB-CABLE are judged. The observations of the VMware experiments A to I are represented by synthetic facts only.</summary>
public sealed class VbCableResultEvaluatorTests
{
    /// <summary>A completed installation on a clean system with a repeated inspection. Experiment C.</summary>
    private static readonly VbCableAttempt Installed = Ended(VbCableOperation.Install, CableStates.NotInstalled, CableStates.Usable) with { ExitCode = 0 };

    /// <summary>
    /// A first installation (experiment C) and one over the remains of a removal (experiment I) must be confirmed, and the restart that the manufacturer asks for must stay visible
    /// although VB-CABLE already works. It ends only with a restart (experiment E).
    /// </summary>
    [Fact]
    public void InstallationIsConfirmedByItsEffect()
    {
        Assert.All(new[] { Installed, Installed with { Before = CableStates.PackageOnly }, Installed with { IsInspectionRepeated = false } }, attempt =>
        {
            VbCableResult result = Check(attempt, VbCableOutcome.Confirmed, VbCableRecommendation.Preserve);
            Assert.Equal(new VbCableRestart(IsRequiredForDevice: false, IsRequestedByManufacturer: true, IsPendingForUnknownReason: false), result.Restart);
        });
        Assert.False(Check(Installed with { HasRestarted = true }, VbCableOutcome.Confirmed, VbCableRecommendation.Preserve).Restart.IsRequestedByManufacturer);
    }

    /// <summary>A second installation over a working one (experiment F) must never count as a success, although the exit code is zero and VB-CABLE works.</summary>
    [Fact]
    public void WorkingDeviceBeforeProvesNothing()
        => Check(Installed with { Before = CableStates.Usable }, VbCableOutcome.Unconfirmed, VbCableRecommendation.Preserve, VbCableDoubt.UsableBefore);

    /// <summary>A working device with any weak or contradicting fact must stay usable but unconfirmed, and every doubt must be listed.</summary>
    [Fact]
    public void DoubtsPreventAConfirmation()
    {
        VbCableDiagnosis likely = CableStates.WithDevice(device => device with { Provider = null });
        Check(Installed with { ExitCode = 7 }, VbCableOutcome.Unconfirmed, VbCableRecommendation.Preserve, VbCableDoubt.ExitCodeNotZero);
        Check(Installed with { ExitCode = null }, VbCableOutcome.Unconfirmed, VbCableRecommendation.Preserve, VbCableDoubt.ExitCodeMissing);
        Check(Installed with { Before = null }, VbCableOutcome.Unconfirmed, VbCableRecommendation.Preserve, VbCableDoubt.StartStateUnclear);
        Check(Installed with { Before = VbCableEvaluator.CreateTimeout() }, VbCableOutcome.Unconfirmed, VbCableRecommendation.Preserve, VbCableDoubt.StartStateUnclear);
        Check(Installed with { Before = CableStates.DeviceDisabled }, VbCableOutcome.Unconfirmed, VbCableRecommendation.Preserve, VbCableDoubt.StartStateUnclear);
        Check(Installed with { After = likely }, VbCableOutcome.Unconfirmed, VbCableRecommendation.Preserve, VbCableDoubt.InspectionUncertain);
        Check(Installed with { WasCancelled = true }, VbCableOutcome.Unconfirmed, VbCableRecommendation.Preserve, VbCableDoubt.CancelledAfterStart);
        Check(Installed with { Before = CableStates.Usable, ExitCode = -1 }, VbCableOutcome.Unconfirmed, VbCableRecommendation.Preserve, VbCableDoubt.ExitCodeNotZero, VbCableDoubt.UsableBefore);
    }

    /// <summary>
    /// Exit code zero without a usable device must be a visible contradiction. It is a failure only after a repeated inspection, because Windows creates the device and the
    /// endpoints some time later. A failure must not recommend the same installation again.
    /// </summary>
    /// <param name="state">The state after the installation.</param>
    [Theory]
    [InlineData(VbCableState.NotInstalled)]
    [InlineData(VbCableState.PackageWithoutDevice)]
    [InlineData(VbCableState.DeviceProblem)]
    [InlineData(VbCableState.PlaybackEndpointMissing)]
    [InlineData(VbCableState.RecordingEndpointMissing)]
    [InlineData(VbCableState.IncompleteInstallation)]
    public void ExitCodeZeroWithoutADeviceFails(VbCableState state)
    {
        VbCableAttempt attempt = Installed with { After = CableStates.Create(state) };
        Check(attempt, VbCableOutcome.Failed, VbCableRecommendation.ReviewManually, VbCableDoubt.ExitCodeZeroWithoutSuccess);
        Check(attempt with { ExitCode = 7 }, VbCableOutcome.Failed, VbCableRecommendation.ReviewManually, VbCableDoubt.ExitCodeNotZero);
        Check(attempt with { IsInspectionRepeated = false }, VbCableOutcome.Undetermined, VbCableRecommendation.InspectAgain, VbCableDoubt.ExitCodeZeroWithoutSuccess, VbCableDoubt.InspectionNotRepeated);
    }

    /// <summary>After an installation a disabled component only has to be enabled, and an unsuitable or ambiguous driver has to be reviewed. Neither proves a failed installation.</summary>
    /// <param name="state">The state after the installation.</param>
    /// <param name="expected">The recommendation.</param>
    [Theory]
    [InlineData(VbCableState.DeviceDisabled, VbCableRecommendation.EnableDevice)]
    [InlineData(VbCableState.EndpointDisabled, VbCableRecommendation.EnableEndpoints)]
    [InlineData(VbCableState.PossiblyIncompatible, VbCableRecommendation.ReviewManually)]
    [InlineData(VbCableState.AmbiguousIdentity, VbCableRecommendation.ReviewManually)]
    public void UnclearStateAfterAnInstallationIsNoFailure(VbCableState state, VbCableRecommendation expected)
        => Check(Installed with { After = CableStates.Create(state) }, VbCableOutcome.Undetermined, expected, VbCableDoubt.ExitCodeZeroWithoutSuccess);

    /// <summary>
    /// Error 1223 of Windows (experiment B) and a cancellation in the application must be a decision of the user without a fault or a restart. Error 5 and other errors must be
    /// failures, stay readable and never be confused with an exit code.
    /// </summary>
    /// <param name="operation">The operation.</param>
    /// <param name="fallback">The recommendation after a failed start.</param>
    [Theory]
    [InlineData(VbCableOperation.Install, VbCableRecommendation.ReviewManually)]
    [InlineData(VbCableOperation.EnableDevice, VbCableRecommendation.EnableManually)]
    [InlineData(VbCableOperation.EnableEndpoints, VbCableRecommendation.EnableManually)]
    public void CancellationAndStartErrorsDiffer(VbCableOperation operation, VbCableRecommendation fallback)
    {
        VbCableAttempt requested = new(operation, CableStates.NotInstalled) { WasRequested = true, After = CableStates.NotInstalled };
        VbCableResult declined = Check(requested with { NativeError = VbCableAttempt.CancelledError }, VbCableOutcome.Cancelled, VbCableRecommendation.None);
        Assert.Equal(new VbCableRestart(false, false, false), declined.Restart);
        Check(requested with { WasCancelled = true }, VbCableOutcome.Cancelled, VbCableRecommendation.None);
        Check(new(operation, CableStates.NotInstalled) { WasCancelled = true }, VbCableOutcome.Cancelled, VbCableRecommendation.None);

        VbCableResult denied = Check(requested with { NativeError = VbCableAttempt.AccessDeniedError }, VbCableOutcome.Failed, fallback);
        Assert.Equal((5, null), (denied.Attempt.NativeError, denied.Attempt.ExitCode));
        Check(requested with { NativeError = 2 }, VbCableOutcome.Failed, fallback);
    }

    /// <summary>The same numbers as exit codes must not get the meaning of the Windows errors.</summary>
    /// <param name="exitCode">The exit code.</param>
    [Theory]
    [InlineData(VbCableAttempt.CancelledError)]
    [InlineData(VbCableAttempt.AccessDeniedError)]
    public void ExitCodesHaveNoMeaningOfWindowsErrors(int exitCode)
        => Check(Installed with { ExitCode = exitCode, After = CableStates.NotInstalled }, VbCableOutcome.Failed, VbCableRecommendation.ReviewManually, VbCableDoubt.ExitCodeNotZero);

    /// <summary>An operation that was never requested must not be reported as done, even if VB-CABLE works, and a request without an observed start stays open.</summary>
    [Fact]
    public void BlockedOperationWasNotExecuted()
    {
        Check(new(VbCableOperation.Install, CableStates.NotInstalled), VbCableOutcome.NotExecuted, VbCableRecommendation.None);
        Check(new(VbCableOperation.Install, CableStates.NotInstalled) { After = CableStates.Usable }, VbCableOutcome.NotExecuted, VbCableRecommendation.None);
        Check(new(VbCableOperation.Install, CableStates.NotInstalled) { WasRequested = true, HasTimedOut = true, After = CableStates.Usable }, VbCableOutcome.Undetermined, VbCableRecommendation.InspectAgain, VbCableDoubt.StartNotObserved);
    }

    /// <summary>
    /// After a timeout the setup can still run, so the result must stay open also for a usable device, which remains visible, and the restart of the manufacturer must not be
    /// forgotten.
    /// </summary>
    /// <param name="hasTimedOut">Whether the caller gave up, or the end is only unknown.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnobservedEndIsUndetermined(bool hasTimedOut)
    {
        VbCableAttempt running = Installed with { HasEnded = false, ExitCode = null, HasTimedOut = hasTimedOut };
        VbCableResult result = Check(running, VbCableOutcome.Undetermined, VbCableRecommendation.InspectAgain, VbCableDoubt.EndNotObserved);
        Assert.True(result.Attempt.After!.IsUsableForProcessing && result.Restart.IsRequestedByManufacturer);
        Check(running with { After = CableStates.NotInstalled }, VbCableOutcome.Undetermined, VbCableRecommendation.InspectAgain, VbCableDoubt.EndNotObserved);
    }

    /// <summary>Without a reliable diagnosis after the operation nothing may become a success or a failure, whatever the exit code says.</summary>
    [Fact]
    public void MissingInspectionIsNoSuccess()
    {
        Check(Installed with { After = null }, VbCableOutcome.Undetermined, VbCableRecommendation.InspectAgain, VbCableDoubt.InspectionMissing);
        VbCableDiagnosis[] unreliable =
        [
            CableStates.Create(VbCableState.Unknown), CableStates.Create(VbCableState.InspectionFailed), CableStates.Create(VbCableState.InsufficientPermissions),
            CableStates.Usable with { Inventory = CableStates.NotInstalled.Inventory }, CableStates.Usable with { Inventory = null }, CableStates.Usable with { State = (VbCableState)99 }, CableStates.Usable with { Confidence = (VbCableConfidence)99 },
        ];
        Assert.All(unreliable, after => Check(Installed with { After = after }, VbCableOutcome.Undetermined, VbCableRecommendation.InspectAgain, VbCableDoubt.InspectionUncertain));
    }

    /// <summary>
    /// A restart for the device, the request of the manufacturer and a general mark of Windows must be three separate facts. The general mark (experiment D) must not change
    /// the outcome.
    /// </summary>
    [Fact]
    public void RestartReasonsAreSeparate()
    {
        VbCableResult device = Check(Installed with { After = CableStates.Create(VbCableState.RestartRequired) }, VbCableOutcome.RestartRequired, VbCableRecommendation.RestartWindows);
        Assert.Equal(new VbCableRestart(true, true, false), device.Restart);
        Assert.Contains(VbCableDoubt.ExitCodeNotZero, VbCableResultEvaluator.Evaluate(device.Attempt with { ExitCode = 7 }).Doubts);

        VbCableDiagnosis waiting = CableStates.Diagnose(SimulatedCable.Healthy with { IsSystemRestartPending = true });
        Assert.Equal(new VbCableRestart(false, true, true), Check(Installed with { After = waiting }, VbCableOutcome.Confirmed, VbCableRecommendation.Preserve).Restart);
        Assert.Equal(new VbCableRestart(false, false, true), Check(Ended(VbCableOperation.EnableDevice, CableStates.DeviceDisabled, waiting), VbCableOutcome.Confirmed, VbCableRecommendation.Preserve).Restart);
    }

    /// <summary>A device that was enabled must be confirmed by the new diagnosis. A disabled CABLE Input must continue the same activation, a disabled CABLE Output must not, and missing endpoints must be waited for.</summary>
    [Fact]
    public void EnabledDeviceCanLeaveEndpoints()
    {
        VbCableAttempt enabled = Ended(VbCableOperation.EnableDevice, CableStates.DeviceDisabled, CableStates.Usable);
        Check(enabled, VbCableOutcome.Confirmed, VbCableRecommendation.Preserve);
        VbCableDiagnosis withoutOutput = CableStates.WithEndpoints(VbCableEndpointState.Active, VbCableEndpointState.Disabled);
        Check(enabled with { After = withoutOutput }, VbCableOutcome.Confirmed, VbCableRecommendation.Preserve);
        Check(Ended(VbCableOperation.EnableEndpoints, CableStates.EndpointsDisabled, withoutOutput), VbCableOutcome.Confirmed, VbCableRecommendation.Preserve);
        Check(enabled with { After = CableStates.EndpointsDisabled, IsInspectionRepeated = false }, VbCableOutcome.EndpointsRemaining, VbCableRecommendation.EnableEndpoints);
        Check(enabled with { After = CableStates.Create(VbCableState.IncompleteInstallation), IsInspectionRepeated = false }, VbCableOutcome.Undetermined, VbCableRecommendation.InspectAgain, VbCableDoubt.InspectionNotRepeated);
        Check(enabled with { After = CableStates.WithDevice(device => device with { ProblemCode = 22, IsRestartRequired = true }, hasEndpoints: false) }, VbCableOutcome.RestartRequired, VbCableRecommendation.RestartWindows);
        Check(Ended(VbCableOperation.EnableEndpoints, CableStates.EndpointsDisabled, CableStates.Usable), VbCableOutcome.Confirmed, VbCableRecommendation.Preserve);
    }

    /// <summary>
    /// A failed activation must recommend the manual way and never an installation, also when only CABLE Output became active. A reported error must stay visible next to a
    /// working device.
    /// </summary>
    [Fact]
    public void FailedActivationNeverBecomesAnInstallation()
    {
        VbCableAttempt device = Ended(VbCableOperation.EnableDevice, CableStates.DeviceDisabled, CableStates.DeviceDisabled), endpoints = Ended(VbCableOperation.EnableEndpoints, CableStates.EndpointsDisabled, CableStates.EndpointsDisabled);
        Check(device, VbCableOutcome.Failed, VbCableRecommendation.EnableManually);
        Check(device with { NativeError = 5 }, VbCableOutcome.Failed, VbCableRecommendation.EnableManually, VbCableDoubt.NativeErrorReported);
        Check(endpoints, VbCableOutcome.Failed, VbCableRecommendation.EnableManually);
        Check(endpoints with { After = CableStates.WithEndpoints(VbCableEndpointState.Disabled, VbCableEndpointState.Active) }, VbCableOutcome.Failed, VbCableRecommendation.EnableManually);
        Check(endpoints with { After = CableStates.Usable, NativeError = 5 }, VbCableOutcome.Unconfirmed, VbCableRecommendation.Preserve, VbCableDoubt.NativeErrorReported);

        foreach (VbCableAttempt attempt in new[] { device, endpoints })
            foreach (VbCableState state in Enum.GetValues<VbCableState>())
                foreach (bool isRepeated in new[] { true, false })
                    Assert.DoesNotContain(VbCableResultEvaluator.Evaluate(attempt with { After = CableStates.Create(state), IsInspectionRepeated = isRepeated }).Recommendation, new[] { VbCableRecommendation.Install, VbCableRecommendation.InstallOnRequest });
    }

    /// <summary>
    /// Missing endpoints of an enabled device must never count as a failed activation, also after a repeated inspection, because enabling the device by hand would not help. A device
    /// that disappeared or does not work is a failure.
    /// </summary>
    [Fact]
    public void MissingEndpointsAfterAnActivationAreUndetermined()
    {
        VbCableAttempt enabled = Ended(VbCableOperation.EnableDevice, CableStates.DeviceDisabled, CableStates.Usable);
        foreach (VbCableState state in new[] { VbCableState.PlaybackEndpointMissing, VbCableState.RecordingEndpointMissing, VbCableState.IncompleteInstallation })
            Check(enabled with { After = CableStates.Create(state) }, VbCableOutcome.Undetermined, VbCableRecommendation.InspectAgain);
        foreach (VbCableState state in new[] { VbCableState.NotInstalled, VbCableState.PackageWithoutDevice, VbCableState.DeviceProblem })
            Check(enabled with { After = CableStates.Create(state) }, VbCableOutcome.Failed, VbCableRecommendation.ReviewManually);
    }

    /// <summary>The Windows error for a needed restart must ask for the restart instead of counting as a failure, also when the diagnosis does not show it yet.</summary>
    [Fact]
    public void RestartErrorAsksForTheRestart()
    {
        VbCableAttempt enabled = Ended(VbCableOperation.EnableDevice, CableStates.DeviceDisabled, CableStates.DeviceDisabled) with { NativeError = VbCableAttempt.RestartRequiredError };
        Assert.True(Check(enabled, VbCableOutcome.RestartRequired, VbCableRecommendation.RestartWindows, VbCableDoubt.NativeErrorReported).Restart.IsRequiredForDevice);
    }

    /// <summary>
    /// The number 3010 must mean a restart only as the error of the call that enables the device. As an exit code of the setup or as an error of its start it has no documented
    /// meaning, so it must not become a restart that Windows requires.
    /// </summary>
    [Fact]
    public void RestartNumberHasNoMeaningForTheSetup()
    {
        const int Number = VbCableAttempt.RestartRequiredError;
        Assert.False(Check(Installed with { ExitCode = Number }, VbCableOutcome.Unconfirmed, VbCableRecommendation.Preserve, VbCableDoubt.ExitCodeNotZero).Restart.IsRequiredForDevice);
        VbCableAttempt notStarted = new(VbCableOperation.Install, CableStates.NotInstalled) { WasRequested = true, NativeError = Number };
        Assert.False(Check(notStarted, VbCableOutcome.Failed, VbCableRecommendation.ReviewManually).Restart.IsRequiredForDevice);
    }

    /// <summary>Facts that exclude each other must give no outcome, because then it is not known which of them is wrong.</summary>
    [Fact]
    public void ImpossibleReportsAreUndetermined()
    {
        VbCableAttempt notStarted = new(VbCableOperation.Install, CableStates.NotInstalled) { WasRequested = true, After = CableStates.Usable };
        VbCableAttempt[] impossible =
        [
            Installed with { WasRequested = false }, Installed with { WasStarted = false }, Installed with { HasEnded = false }, Installed with { HasTimedOut = true }, Installed with { NativeError = 5 },
            Installed with { Operation = (VbCableOperation)99 }, notStarted with { ExitCode = 0 }, notStarted with { NativeError = 0 }, notStarted with { NativeError = 5, WasCancelled = true }, notStarted with { NativeError = 1223, WasRequested = false },
        ];
        Assert.All(impossible, attempt => Check(attempt, VbCableOutcome.Undetermined, VbCableRecommendation.InspectAgain, VbCableDoubt.ContradictoryReport));
    }

    /// <summary>
    /// The states of all experiments must lead to the agreed decisions: clean (A, B), installed before and after the restart (C, D, E, F), removed before and after the restart
    /// (G, H) and installed again (I). The remains of a removal are never offered for a repair.
    /// </summary>
    [Fact]
    public void ExperimentStatesLeadToTheAgreedDecisions()
    {
        VbCableConditions idle = new(new(Core.Routing.AudioProcessingState.Off), Core.Routing.ApplicationProcessingStatus.Empty, IsRecoveryChecked: true, IsOperationRunning: false);
        VbCableDiagnosis servicing = CableStates.Diagnose(SimulatedCable.Healthy with { IsSystemRestartPending = true }), removedAndRestarted = CableStates.Diagnose(CableStates.PackageOnly.Inventory! with { StaleEndpointCount = 0 });
        (VbCableDiagnosis Diagnosis, VbCableRecommendation Expected)[] experiments =
        [
            (CableStates.NotInstalled, VbCableRecommendation.Install), (CableStates.Usable, VbCableRecommendation.Preserve), (servicing, VbCableRecommendation.Preserve),
            (CableStates.PackageOnly, VbCableRecommendation.InstallOnRequest), (removedAndRestarted, VbCableRecommendation.InstallOnRequest),
        ];
        Assert.All(experiments, item => Assert.Equal(item.Expected, VbCableDecisionPolicy.Decide(item.Diagnosis, idle).Recommendation));
        Check(Installed with { Before = removedAndRestarted }, VbCableOutcome.Confirmed, VbCableRecommendation.Preserve);
    }

    /// <summary>Creates an operation whose end was observed and whose inspection was repeated.</summary>
    /// <param name="operation">The operation.</param>
    /// <param name="before">The diagnosis before.</param>
    /// <param name="after">The diagnosis after.</param>
    /// <returns>The attempt.</returns>
    private static VbCableAttempt Ended(VbCableOperation operation, VbCableDiagnosis before, VbCableDiagnosis after)
        => new(operation, before) { WasRequested = true, WasStarted = true, HasEnded = true, After = after, IsInspectionRepeated = true };

    /// <summary>Evaluates an attempt and compares everything that a caller would show.</summary>
    /// <param name="attempt">The attempt.</param>
    /// <param name="outcome">The expected outcome.</param>
    /// <param name="recommendation">The expected next step.</param>
    /// <param name="doubts">All expected doubts.</param>
    /// <returns>The result.</returns>
    private static VbCableResult Check(VbCableAttempt attempt, VbCableOutcome outcome, VbCableRecommendation recommendation, params VbCableDoubt[] doubts)
    {
        VbCableResult result = VbCableResultEvaluator.Evaluate(attempt);
        Assert.Equal((outcome, recommendation), (result.Outcome, result.Recommendation));
        Assert.Equal(doubts, result.Doubts);
        Assert.Same(attempt, result.Attempt);
        return result;
    }
}
