using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Core.VirtualCable
{
    /// <summary>
    /// Enables one disabled component of VB-CABLE for one click of the user, either the device or CABLE Input: decides with fresh facts, lets the platform call the system at most
    /// once, and verifies the effect with independent inspections. <see cref="VbCableActivationSequence"/> connects both steps.
    /// </summary>
    /// <remarks>
    /// All rules stay in <see cref="VbCableDecisionPolicy"/> and <see cref="VbCableResultEvaluator"/>. The caller is responsible for the question to the user, for preventing a
    /// start of the processing meanwhile, for the default devices and for the next step. Nothing is repeated, undone or enabled in addition.
    /// </remarks>
    /// <param name="enabler">Calls the system.</param>
    /// <param name="inspector">Reads the system after the call.</param>
    /// <param name="timeProvider">Measures the time limits.</param>
    /// <param name="operation">What the enabler enables: <see cref="VbCableOperation.EnableDevice"/> or <see cref="VbCableOperation.EnableEndpoints"/>.</param>
    public sealed class VbCableDeviceActivation(IVbCableDeviceEnabler enabler, IVbCableInspector inspector, TimeProvider timeProvider, VbCableOperation operation = VbCableOperation.EnableDevice)
    {
        /// <summary>The time limit of the search and the call together. It contains one inspection with its usual limit and the same time for the system to start the device.</summary>
        public static readonly TimeSpan CallLimit = 2 * VbCableDiagnostics.DefaultTimeout;

        /// <summary>
        /// How long the endpoints are waited for. Windows creates them some time after the device; in the VMware guest they were active about 4 seconds after a start. The wait
        /// ends at once when the state is clear, so only an unfinished state needs the whole time.
        /// </summary>
        public static readonly TimeSpan ObservationLimit = TimeSpan.FromSeconds(15);

        /// <summary>The pause between two inspections.</summary>
        public static readonly TimeSpan ObservationInterval = TimeSpan.FromSeconds(1);

        // The single step from "nothing happened" to "the system may have been called". Exactly one side wins it, so an abandoned attempt can never call the system later.
        private const int Waiting = 0;
        private const int Started = 1;
        private const int Abandoned = 2;

        private readonly IVbCableDeviceEnabler _enabler = enabler ?? throw new ArgumentNullException(nameof(enabler));
        private readonly IVbCableInspector _inspector = inspector ?? throw new ArgumentNullException(nameof(inspector));
        private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        private readonly VbCableOperation _operation = operation is VbCableOperation.EnableDevice or VbCableOperation.EnableEndpoints ? operation : throw new ArgumentOutOfRangeException(nameof(operation));
        private int _isRunning;

        /// <summary>Tries to enable the device once.</summary>
        /// <param name="consent">The click of the user, or null. Without a valid acceptance nothing is changed.</param>
        /// <param name="readConditions">Reads the present situation of the application. It is called on another thread, directly before the call of the system.</param>
        /// <param name="cancellationToken">
        /// Cancels the attempt. Before the call nothing happens any more. Afterwards the call cannot be stopped, so its end is awaited and the device is inspected once.
        /// </param>
        /// <returns>The result. Errors, time limits and a cancellation are results and not exceptions.</returns>
        public async Task<VbCableActivationResult> EnableAsync(VbCableConsent? consent, Func<VbCableConditions> readConditions, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(readConditions);
            if (Interlocked.Exchange(ref _isRunning, 1) == 1) return new(VbCableActivationStatus.AlreadyRunning, VbCableResultEvaluator.Evaluate(new(_operation, null)));

            int phase = Waiting;
            VbCableDecision? decision = null;
            var abandon = new CancellationTokenSource();
            using var limitEnd = new CancellationTokenSource();
            var cancellation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using CancellationTokenRegistration registration = cancellationToken.Register(() => cancellation.TrySetResult());
            Task<VbCableEnableReport> call = Task.Run(Execute, CancellationToken.None);
            try
            {
                Task limit = Task.Delay(CallLimit, _timeProvider, limitEnd.Token);
                await Task.WhenAny(call, limit, cancellation.Task).ConfigureAwait(false);
                if (!call.IsCompleted && Interlocked.CompareExchange(ref phase, Abandoned, Waiting) == Waiting)
                {
                    abandon.Cancel();
                    bool isCancelled = cancellationToken.IsCancellationRequested;
                    return new(isCancelled ? VbCableActivationStatus.Cancelled : VbCableActivationStatus.NotPossible, VbCableResultEvaluator.Evaluate(new(_operation, null) { WasCancelled = isCancelled }));
                }

                if (!call.IsCompleted) await Task.WhenAny(call, limit).ConfigureAwait(false);
                return await FinishAsync(call, Volatile.Read(ref phase) == Started, decision, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                limitEnd.Cancel();
                // A call that did not return in time can still be running, so the next attempt has to wait for its real end.
                _ = call.ContinueWith(ended => { _ = ended.Exception; Volatile.Write(ref _isRunning, 0); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }

            VbCableEnableReport Execute()
            {
                VbCableEnableReport report = _enabler.Enable(MayStart, abandon.Token);
                decision ??= VbCableDecisionPolicy.Decide(report.Diagnosis, readConditions(), consent);
                return report;
            }

            bool MayStart(VbCableDiagnosis diagnosis)
            {
                decision = VbCableDecisionPolicy.Decide(diagnosis, readConditions(), consent);
                return decision.Operation == _operation && decision.Authorization == VbCableAuthorization.Authorized && !cancellationToken.IsCancellationRequested
                    && Interlocked.CompareExchange(ref phase, Started, Waiting) == Waiting;
            }
        }

        /// <summary>Evaluates a call that ended, failed or is still running after its time limit, and verifies its effect.</summary>
        /// <param name="call">The call.</param>
        /// <param name="wasPermitted">Whether the system was allowed to be called.</param>
        /// <param name="decision">The decision before the call.</param>
        /// <param name="cancellationToken">Shortens the verification.</param>
        /// <returns>The result.</returns>
        private async Task<VbCableActivationResult> FinishAsync(Task<VbCableEnableReport> call, bool wasPermitted, VbCableDecision? decision, CancellationToken cancellationToken)
        {
            // Looked at once: a call that ends directly after the time limit still counts as not observed.
            bool isCompleted = call.IsCompleted;
            VbCableEnableReport? report = isCompleted && call.IsCompletedSuccessfully ? call.Result : null;
            Exception? error = isCompleted ? call.Exception?.InnerException : null;
            // Without an answer it is not known whether the permitted call was reached, so the more careful assumption is made.
            bool wasStarted = wasPermitted && report?.WasCalled != false;
            VbCableAttempt attempt = new(_operation, report?.Diagnosis ?? decision?.Diagnosis)
            {
                WasRequested = wasPermitted,
                WasStarted = wasStarted,
                NativeError = wasPermitted ? report?.NativeError : null,
                HasEnded = wasStarted && report is not null,
                HasTimedOut = wasStarted && !isCompleted,
            };
            if (attempt.HasEnded)
            {
                (VbCableDiagnosis after, bool isRepeated) = await ObserveAsync(attempt.NativeError is not null, cancellationToken).ConfigureAwait(false);
                attempt = attempt with { After = after, IsInspectionRepeated = isRepeated };
            }

            VbCableResult result = VbCableResultEvaluator.Evaluate(attempt with { WasCancelled = cancellationToken.IsCancellationRequested });
            return new(result.Attempt.WasStarted ? DescribeStarted(result) : DescribeNotStarted(result, report, decision), result, decision, report, error);
        }

        /// <summary>Inspects the system after the call until the state is clear or the time is over. It only reads.</summary>
        /// <param name="hasError">Whether Windows reported an error. Then a second look is enough, because nothing is expected to appear.</param>
        /// <param name="cancellationToken">Ends the repetition. At least one inspection is always made.</param>
        /// <returns>The last diagnosis, and whether it was repeated after a pause.</returns>
        /// <remarks>The diagnostics are created for each attempt, so an inspection that began before the call can never be taken for its result.</remarks>
        private async Task<(VbCableDiagnosis Diagnosis, bool IsRepeated)> ObserveAsync(bool hasError, CancellationToken cancellationToken)
        {
            var diagnostics = new VbCableDiagnostics(_inspector, _timeProvider);
            long begin = _timeProvider.GetTimestamp();
            for (bool isRepeated = false; ; isRepeated = true)
            {
                VbCableDiagnosis diagnosis = await diagnostics.DiagnoseAsync(CancellationToken.None).ConfigureAwait(false);
                if (IsClear(diagnosis) || (hasError && isRepeated) || _timeProvider.GetElapsedTime(begin) + ObservationInterval > ObservationLimit) return (diagnosis, isRepeated);
                await Task.Delay(ObservationInterval, _timeProvider, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (cancellationToken.IsCancellationRequested) return (diagnosis, isRepeated);
            }
        }

        /// <summary>
        /// Checks whether waiting cannot improve a state: VB-CABLE works, CABLE Input has to be enabled after the device, or Windows needs a restart. After an attempt to enable
        /// CABLE Input itself its disabled state is not clear yet, because Windows can show the change a moment later.
        /// </summary>
        /// <param name="diagnosis">The diagnosis after the call.</param>
        /// <returns>Whether the observation can end.</returns>
        private bool IsClear(VbCableDiagnosis diagnosis) => diagnosis.Confidence == VbCableConfidence.Confirmed && VbCableDecisionPolicy.Recommend(diagnosis).Recommendation switch
        {
            VbCableRecommendation.Preserve or VbCableRecommendation.RestartWindows => true,
            VbCableRecommendation.EnableEndpoints => _operation == VbCableOperation.EnableDevice,
            _ => false,
        };

        /// <summary>Summarizes an attempt that did not call the system.</summary>
        /// <param name="result">The evaluation.</param>
        /// <param name="report">The answer of the platform, or null.</param>
        /// <param name="decision">The decision, or null.</param>
        /// <returns>The status.</returns>
        private VbCableActivationStatus DescribeNotStarted(VbCableResult result, VbCableEnableReport? report, VbCableDecision? decision)
        {
            if (result.Outcome == VbCableOutcome.Cancelled) return VbCableActivationStatus.Cancelled;
            if (result.Attempt.NativeError == VbCableAttempt.AccessDeniedError) return VbCableActivationStatus.ElevationRequired;
            if (result.Attempt.NativeError is not null) return VbCableActivationStatus.NativeError;
            if (report is null || decision is null) return VbCableActivationStatus.NotPossible;
            switch (report.Target)
            {
                case VbCableTarget.Missing: return VbCableActivationStatus.DeviceMissing;
                case VbCableTarget.Changed: return VbCableActivationStatus.DeviceChanged;
                case VbCableTarget.AlreadyEnabled: return VbCableActivationStatus.AlreadyEnabled;
                case VbCableTarget.Unreadable: return VbCableActivationStatus.NotPossible;
            }

            if (report.Diagnosis.State == (_operation == VbCableOperation.EnableDevice ? VbCableState.DeviceDisabled : VbCableState.EndpointDisabled))
            {
                if (decision.Reason == VbCableReason.IdentityUncertain) return VbCableActivationStatus.AmbiguousIdentity;
                return decision.Operation is null ? VbCableActivationStatus.NotPossible : VbCableActivationStatus.NotAuthorized;
            }

            return report.Diagnosis.State switch
            {
                VbCableState.AmbiguousIdentity => VbCableActivationStatus.AmbiguousIdentity,
                VbCableState.NotInstalled or VbCableState.PackageWithoutDevice => VbCableActivationStatus.DeviceMissing,
                VbCableState.RestartRequired => VbCableActivationStatus.RestartRequired,
                VbCableState.Usable => VbCableActivationStatus.AlreadyEnabled,
                VbCableState.EndpointDisabled or VbCableState.PlaybackEndpointMissing or VbCableState.RecordingEndpointMissing when _operation == VbCableOperation.EnableDevice => VbCableActivationStatus.AlreadyEnabled,
                _ => VbCableActivationStatus.NotPossible,
            };
        }

        /// <summary>Summarizes an attempt that called the system. A usable device comes before an error, because the diagnosis decides and the error stays visible as a doubt.</summary>
        /// <param name="result">The evaluation.</param>
        /// <returns>The status.</returns>
        private static VbCableActivationStatus DescribeStarted(VbCableResult result)
        {
            switch (result.Outcome)
            {
                case VbCableOutcome.Confirmed: return VbCableActivationStatus.Ready;
                case VbCableOutcome.Unconfirmed: return VbCableActivationStatus.ReadyUnconfirmed;
                case VbCableOutcome.EndpointsRemaining: return VbCableActivationStatus.InputDisabled;
                case VbCableOutcome.RestartRequired: return VbCableActivationStatus.RestartRequired;
            }

            VbCableAttempt attempt = result.Attempt;
            if (!attempt.HasEnded) return VbCableActivationStatus.Inconclusive;
            if (attempt.NativeError == VbCableAttempt.AccessDeniedError) return VbCableActivationStatus.ElevationRequired;
            bool isVerified = !result.Doubts.Contains(VbCableDoubt.InspectionUncertain);
            if (isVerified && attempt.After!.State == VbCableState.AmbiguousIdentity) return VbCableActivationStatus.AmbiguousIdentity;
            if (isVerified && attempt.After!.Device is null) return VbCableActivationStatus.DeviceMissing;
            if (attempt.NativeError is not null) return VbCableActivationStatus.NativeError;
            if (!isVerified) return VbCableActivationStatus.NotVerified;
            if (attempt.WasCancelled) return VbCableActivationStatus.Inconclusive;
            return result.Recommendation == VbCableRecommendation.InspectAgain ? VbCableActivationStatus.Initializing : VbCableActivationStatus.NotReady;
        }
    }
}
