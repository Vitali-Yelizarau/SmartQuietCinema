using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Core.VirtualCable
{
    /// <summary>
    /// Runs every operation on VB-CABLE for one click of the user: inspects, decides with <see cref="VbCableDecisionPolicy"/>, keeps processing off, protects the default devices,
    /// asks for administrator rights only when they are needed, and verifies the effect itself. The application has exactly one instance.
    /// </summary>
    /// <remarks>
    /// <para>Nothing starts by itself, nothing is repeated, and a working VB-CABLE is never changed. A call that Windows or the setup has begun is never interrupted.</para>
    /// <para>
    /// The result of the helper is only one source. The state of VB-CABLE comes from an own inspection afterwards, and <see cref="VbCableResultEvaluator"/> keeps every
    /// contradiction between both for the log.
    /// </para>
    /// </remarks>
    /// <param name="inspector">Inspects VB-CABLE.</param>
    /// <param name="diagnosisLog">Records a changed state.</param>
    /// <param name="input">Enables CABLE Input without administrator rights.</param>
    /// <param name="helper">Runs the tasks that need administrator rights.</param>
    /// <param name="roles">Returns default devices that an operation moved.</param>
    /// <param name="roleStore">Keeps the default devices until the restart.</param>
    /// <param name="processing">Tells whether an operation is possible and keeps processing off.</param>
    /// <param name="getUptime">Gets how long Windows runs.</param>
    /// <param name="timeProvider">Measures the waits.</param>
    /// <param name="log">Receives every operation.</param>
    public sealed class VbCableManager(IVbCableInspector inspector, VbCableLog diagnosisLog, VbCableDeviceActivation input, IVbCableHelper helper, VbCableRoleProtection roles, IVbCableRoleStore roleStore, IProcessingMaintenance processing, Func<TimeSpan> getUptime, TimeProvider timeProvider, IDiagnosticLog log)
    {
        /// <summary>Two calculated starts of Windows can differ by an adjustment of the clock. A restart needs more time than this.</summary>
        private static readonly TimeSpan StartTolerance = TimeSpan.FromSeconds(10);

        private const int NoCode = 0;

        private VbCableManagementStatus _status = new();
        // One operation or check at a time, in the whole application.
        private int _isRunning;
        // Kept after an operation that did not end, so processing cannot start while the driver is being changed.
        private IDisposable? _unfinished;

        /// <summary>Occurs after <see cref="Status"/> changed, on any thread.</summary>
        public event Action? StatusChanged;

        /// <summary>Gets the present status.</summary>
        public VbCableManagementStatus Status => Volatile.Read(ref _status);

        /// <summary>Gets whether a change of the driver is running or has an unknown end, so processing must stay off.</summary>
        public bool IsChanging => Volatile.Read(ref _unfinished) is not null || Status.Phase is VbCablePhase.WaitingForPermission or VbCablePhase.Working or VbCablePhase.Verifying;

        /// <summary>Gets whether a check is useful although the virtual device works: a message is shown, an operation has not ended, or default devices are still protected.</summary>
        public bool IsCheckNeeded => Volatile.Read(ref _unfinished) is not null || Status is { Outcome: not null } or { MovedRoles.Count: > 0 } || ReadRecord() is not null || helper.IsOperationRunning();

        /// <summary>Inspects VB-CABLE for the interface and the log. It only reads, except for the end of the protection of the default devices after a restart.</summary>
        /// <param name="isRequested">Whether the user asked for it. Then the result of the last operation is not needed anymore.</param>
        /// <returns>The task. A failure is a diagnosis and never an exception.</returns>
        /// <remarks>An operation that another program or an earlier run of the application has begun keeps processing off too, until it has ended.</remarks>
        public async Task CheckAsync(bool isRequested)
        {
            if (Interlocked.Exchange(ref _isRunning, 1) == 1) return;
            try
            {
                if (isRequested) Publish(Status with { Phase = VbCablePhase.Checking });
                if (Volatile.Read(ref _unfinished) is not null && !helper.IsOperationRunning())
                {
                    Interlocked.Exchange(ref _unfinished, null)?.Dispose();
                    isRequested = true; // The operation has ended meanwhile, so its message is obsolete.
                }
                else if (Volatile.Read(ref _unfinished) is null && helper.IsOperationRunning() && await processing.TryBlockAsync().ConfigureAwait(false) is IDisposable block)
                {
                    Volatile.Write(ref _unfinished, block);
                    Publish(Status with { Outcome = VbCableActionOutcome.StillRunning });
                }

                VbCableDiagnosis? diagnosis = await diagnosisLog.ExplainAsync().ConfigureAwait(false);
                bool isObsolete = isRequested && Volatile.Read(ref _unfinished) is null;
                Publish(Status with { Phase = VbCablePhase.Idle, Diagnosis = diagnosis ?? Status.Diagnosis, Outcome = isObsolete ? null : Status.Outcome, IsRestartRecommended = Status.IsRestartRecommended && !isObsolete, MovedRoles = FindMovedRoles() });
            }
            finally { Volatile.Write(ref _isRunning, 0); }
        }

        /// <summary>Enables the disabled device and CABLE Input. The click of the user is the consent for both.</summary>
        /// <returns>The task. The result is in <see cref="Status"/>.</returns>
        public Task EnableAsync() => RunAsync(VbCableConsentScope.Activation, null);

        /// <summary>Installs the package. The user has read the conditions and agreed.</summary>
        /// <param name="package">The package. The helper verifies it again.</param>
        /// <returns>The task. The result is in <see cref="Status"/>.</returns>
        public Task InstallAsync(VbCablePackageFile package)
        {
            ArgumentNullException.ThrowIfNull(package);
            return RunAsync(VbCableConsentScope.Installation, package);
        }

        /// <summary>Returns the default devices that an operation moved to VB-CABLE.</summary>
        /// <returns>The task. The roles that still wait are in <see cref="Status"/>.</returns>
        public async Task RestoreAudioAsync()
        {
            if (Interlocked.Exchange(ref _isRunning, 1) == 1) return;
            try
            {
                using IDisposable? block = await processing.TryBlockAsync().ConfigureAwait(false);
                if (block is null || ReadRecord() is not VbCableRoleRecord record) Publish(Status with { MovedRoles = block is null ? Status.MovedRoles : [], Outcome = block is null ? VbCableActionOutcome.Blocked : null });
                else Publish(Status with { MovedRoles = await RestoreRolesAsync(record, isLast: HasRestarted(record)).ConfigureAwait(false), Outcome = null });
            }
            finally { Volatile.Write(ref _isRunning, 0); }
        }

        /// <summary>Removes the message about the last operation. If default devices wait, the user has decided to keep the present ones.</summary>
        public void Dismiss()
        {
            if (Status.IsBusy) return;
            if (Status.MovedRoles.Count > 0) ClearRecord();
            Publish(Status with { Outcome = null, MovedRoles = [], IsRestartRecommended = false });
        }

        /// <summary>Runs one operation.</summary>
        /// <param name="scope">What the user agreed to.</param>
        /// <param name="package">The package for an installation.</param>
        /// <returns>The task.</returns>
        private async Task RunAsync(VbCableConsentScope scope, VbCablePackageFile? package)
        {
            if (Interlocked.Exchange(ref _isRunning, 1) == 1) return;
            VbCableState? asked = Status.Diagnosis?.State;
            VbCableOperation operation = scope == VbCableConsentScope.Installation ? VbCableOperation.Install : asked == VbCableState.EndpointDisabled ? VbCableOperation.EnableEndpoints : VbCableOperation.EnableDevice;
            IDisposable? block = null;
            try
            {
                Publish(Status with { Phase = VbCablePhase.Checking, Operation = operation, Outcome = null });
                VbCableDiagnosis before = await InspectAsync().ConfigureAwait(false);
                // Without a former diagnosis there was no question, so the consent cannot belong to this state.
                VbCableDecision decision = VbCableDecisionPolicy.Decide(before, processing.Conditions, new(scope, VbCableAnswer.Accepted, asked ?? VbCableState.Unknown));
                if (decision.Operation is not VbCableOperation permitted || decision.Authorization != VbCableAuthorization.Authorized)
                {
                    End(before, decision.Recommendation == VbCableRecommendation.Preserve ? VbCableActionOutcome.NotNeeded : decision.Authorization == VbCableAuthorization.Blocked ? VbCableActionOutcome.Blocked : null, NoCode);
                    return;
                }

                operation = permitted;
                block = await processing.TryBlockAsync().ConfigureAwait(false);
                if (block is null)
                {
                    End(before, VbCableActionOutcome.Blocked, NoCode);
                    return;
                }

                VbCableRoleRecord record = RecordRoles();
                log.Write(LogEvents.VbCableOperationStarted, operation);
                (VbCableActionOutcome outcome, VbCableResult? result, int code) = await ExecuteAsync(before, operation, scope, asked!.Value, package).ConfigureAwait(false);
                bool isUnfinished = outcome == VbCableActionOutcome.StillRunning && helper.IsOperationRunning();
                bool isRestartExpected = outcome == VbCableActionOutcome.RestartRequired || result?.Restart.IsRequestedByManufacturer == true;
                // The setup can still change the default devices while it runs, so they are examined later then.
                IReadOnlyList<AudioDefaultRole> moved = isUnfinished ? [] : await RestoreRolesAsync(record, isLast: !isRestartExpected).ConfigureAwait(false);
                if (isUnfinished)
                {
                    Volatile.Write(ref _unfinished, block);
                    block = null;
                }

                End(result?.Attempt.After ?? before, outcome, code, moved, isRestartExpected && outcome == VbCableActionOutcome.Succeeded);
            }
            catch (Exception exception)
            {
                log.Write(LogEvents.OperationFailed, exception, LogOperation.VbCableManagement);
                Publish(Status with { Phase = VbCablePhase.Idle, Outcome = VbCableActionOutcome.Uncertain });
            }
            finally
            {
                block?.Dispose();
                Volatile.Write(ref _isRunning, 0);
            }

            void End(VbCableDiagnosis diagnosis, VbCableActionOutcome? outcome, int code, IReadOnlyList<AudioDefaultRole>? moved = null, bool isRestartRecommended = false)
            {
                if (outcome is VbCableActionOutcome.Succeeded or VbCableActionOutcome.NotNeeded) log.Write(LogEvents.VbCableOperationEnded, operation, outcome, diagnosis.State, code);
                else if (outcome is not null) log.Write(LogEvents.VbCableOperationFailed, operation, outcome, diagnosis.State, code);
                Publish(Status with { Phase = VbCablePhase.Idle, Diagnosis = diagnosis, Operation = operation, Outcome = outcome, MovedRoles = moved ?? Status.MovedRoles, IsRestartRecommended = isRestartRecommended });
            }
        }

        /// <summary>Calls Windows or the helper, and verifies the effect.</summary>
        /// <param name="before">The diagnosis that the decision belongs to.</param>
        /// <param name="operation">The permitted operation.</param>
        /// <param name="scope">What the user agreed to.</param>
        /// <param name="asked">The state that the user has seen.</param>
        /// <param name="package">The package for an installation.</param>
        /// <returns>The outcome, the evaluation if something was called, and an additional code for the log.</returns>
        private async Task<(VbCableActionOutcome Outcome, VbCableResult? Result, int Code)> ExecuteAsync(VbCableDiagnosis before, VbCableOperation operation, VbCableConsentScope scope, VbCableState asked, VbCablePackageFile? package)
        {
            if (operation == VbCableOperation.EnableEndpoints)
            {
                Publish(Status with { Phase = VbCablePhase.Working, Operation = operation });
                // Windows can permit this to the user without administrator rights. Only a refused access leads to the UAC dialog.
                VbCableActivationResult direct = await input.EnableAsync(new(scope, VbCableAnswer.Accepted, asked), () => processing.Conditions).ConfigureAwait(false);
                if (direct.Status == VbCableActivationStatus.Ready || direct.Status == VbCableActivationStatus.AlreadyEnabled) return (VbCableActionOutcome.Succeeded, direct.Result, direct.Result.Attempt.NativeError ?? NoCode);
                if (direct.Status is VbCableActivationStatus.Inconclusive) return (VbCableActionOutcome.Uncertain, direct.Result, NoCode);
                if (direct.Status != VbCableActivationStatus.ElevationRequired) return (Describe(direct.Result), direct.Result, direct.Result.Attempt.NativeError ?? NoCode);
            }

            if (helper.FindProblem() is VbCableHelperProblem problem) return (problem == VbCableHelperProblem.Missing ? VbCableActionOutcome.HelperMissing : VbCableActionOutcome.Unprotected, null, NoCode);
            Publish(Status with { Phase = VbCablePhase.WaitingForPermission, Operation = operation });
            VbCableHelperReport report = await helper.RunAsync(new(operation == VbCableOperation.Install ? VbCableHelperCommand.Install : VbCableHelperCommand.Enable, package?.Path), () => Publish(Status with { Phase = VbCablePhase.Working })).ConfigureAwait(false);
            int code = report.StartError ?? report.Result?.Code ?? NoCode;
            switch (report.Result?.Outcome)
            {
                case VbCableHelperOutcome.PackageRejected: return (VbCableActionOutcome.PackageRejected, null, code);
                case VbCableHelperOutcome.Unprotected: return (VbCableActionOutcome.Unprotected, null, code);
                case VbCableHelperOutcome.Busy: return (VbCableActionOutcome.Busy, null, code);
                case VbCableHelperOutcome.NotElevated: return (VbCableActionOutcome.AccessDenied, null, code);
                case VbCableHelperOutcome.SetupNotStarted: return (VbCableActionOutcome.Failed, null, code); // Never confused with the declined UAC dialog, whatever its error is.
            }

            VbCableAttempt attempt = Describe(report, operation, before);
            if (attempt.NativeError == VbCableAttempt.CancelledError) return (VbCableActionOutcome.Declined, VbCableResultEvaluator.Evaluate(attempt), code);
            Publish(Status with { Phase = VbCablePhase.Verifying });
            (VbCableDiagnosis after, bool isRepeated) = await ObserveAsync().ConfigureAwait(false);
            VbCableResult result = VbCableResultEvaluator.Evaluate(attempt with { After = after, IsInspectionRepeated = isRepeated });
            return (Describe(result), result, code);
        }

        /// <summary>Converts the answer of the helper into the facts for the evaluation.</summary>
        /// <param name="report">The answer.</param>
        /// <param name="operation">The operation.</param>
        /// <param name="before">The diagnosis before.</param>
        /// <returns>The facts.</returns>
        private static VbCableAttempt Describe(VbCableHelperReport report, VbCableOperation operation, VbCableDiagnosis before)
        {
            var attempt = new VbCableAttempt(operation, before) { WasRequested = true };
            return report switch
            {
                { StartError: int error } => attempt with { NativeError = error },
                // The helper ended in an unknown way, so it can have called something.
                { Result: null } => attempt with { WasStarted = true },
                { Result: { } result } => result.Outcome switch
                {
                    VbCableHelperOutcome.SetupEnded => attempt with { WasStarted = true, HasEnded = true, ExitCode = result.Code },
                    VbCableHelperOutcome.NativeError => attempt with { WasStarted = true, HasEnded = true, NativeError = result.Code },
                    VbCableHelperOutcome.RestartRequired => attempt with { WasStarted = true, HasEnded = true, NativeError = VbCableAttempt.RestartRequiredError },
                    VbCableHelperOutcome.Completed => attempt with { WasStarted = true, HasEnded = true },
                    VbCableHelperOutcome.NotApplicable => attempt with { WasRequested = false },
                    _ => attempt with { WasStarted = true, HasTimedOut = true },
                },
            };
        }

        /// <summary>Summarizes an evaluation for the user. A usable VB-CABLE is what the user wanted, also when a doubt about the way stays in the log.</summary>
        /// <param name="result">The evaluation.</param>
        /// <returns>The outcome.</returns>
        private static VbCableActionOutcome Describe(VbCableResult result) => result switch
        {
            { Outcome: VbCableOutcome.Cancelled } => VbCableActionOutcome.Declined,
            { Outcome: VbCableOutcome.RestartRequired } => VbCableActionOutcome.RestartRequired,
            { Attempt.HasTimedOut: true } => VbCableActionOutcome.StillRunning,
            { Attempt.After: { State: VbCableState.Usable, Confidence: VbCableConfidence.Confirmed } } => VbCableActionOutcome.Succeeded,
            { Attempt.NativeError: VbCableAttempt.AccessDeniedError } => VbCableActionOutcome.AccessDenied,
            { Outcome: VbCableOutcome.Failed or VbCableOutcome.EndpointsRemaining } => VbCableActionOutcome.Failed,
            _ => VbCableActionOutcome.Uncertain,
        };

        /// <summary>Inspects after an operation until VB-CABLE is usable, needs a restart, or the usual time for its endpoints is over.</summary>
        /// <returns>The last diagnosis, and whether it was repeated.</returns>
        private async Task<(VbCableDiagnosis Diagnosis, bool IsRepeated)> ObserveAsync()
        {
            long begin = timeProvider.GetTimestamp();
            for (bool isRepeated = false; ; isRepeated = true)
            {
                VbCableDiagnosis diagnosis = await InspectAsync().ConfigureAwait(false);
                bool isClear = diagnosis.Confidence == VbCableConfidence.Confirmed && VbCableDecisionPolicy.Recommend(diagnosis).Recommendation is VbCableRecommendation.Preserve or VbCableRecommendation.RestartWindows;
                if (isClear || timeProvider.GetElapsedTime(begin) + VbCableDeviceActivation.ObservationInterval > VbCableDeviceActivation.ObservationLimit) return (diagnosis, isRepeated);
                await Task.Delay(VbCableDeviceActivation.ObservationInterval, timeProvider).ConfigureAwait(false);
            }
        }

        /// <summary>Inspects with new diagnostics, so an inspection that began before an operation is never taken for its result.</summary>
        /// <returns>The diagnosis.</returns>
        private Task<VbCableDiagnosis> InspectAsync() => new VbCableDiagnostics(inspector, timeProvider).DiagnoseAsync();

        /// <summary>Records the default devices before an operation. A record that is still needed stays the truth, because the present devices can already be the moved ones.</summary>
        /// <returns>The record.</returns>
        private VbCableRoleRecord RecordRoles()
        {
            VbCableRoleRecord current = roles.Record(timeProvider.GetUtcNow() - getUptime());
            if (ReadRecord() is VbCableRoleRecord earlier) current = current with { Endpoints = current.Endpoints.Concat(earlier.Endpoints.Where(item => !current.Endpoints.ContainsKey(item.Key))).ToDictionary() };
            try { roleStore.Write(current.Serialize()); }
            catch (Exception exception) { log.Write(LogEvents.OperationFailed, exception, LogOperation.DefaultDeviceRecord); } // It is still known until the application ends.
            return current;
        }

        /// <summary>Returns moved default devices and decides whether the record is still needed.</summary>
        /// <param name="record">The record.</param>
        /// <param name="isLast">Whether no restart can change them again.</param>
        /// <returns>The roles that could not be returned.</returns>
        private async Task<IReadOnlyList<AudioDefaultRole>> RestoreRolesAsync(VbCableRoleRecord record, bool isLast)
        {
            VbCableRoleResult result = await roles.RestoreAsync(record).ConfigureAwait(false);
            if (result.Restored.Count > 0) log.Write(LogEvents.DefaultDevicesReturned, result.Restored.Count);
            if (result.Unrestored.Count > 0) log.Write(LogEvents.DefaultDevicesMoved, result.Unrestored.Count);
            else if (isLast) ClearRecord();
            return result.Unrestored;
        }

        /// <summary>Checks after a start or a change of the devices whether an earlier operation has moved default devices. Nothing is changed without the user.</summary>
        /// <returns>The moved roles.</returns>
        private IReadOnlyList<AudioDefaultRole> FindMovedRoles()
        {
            // While processing uses the virtual device or a restoration waits, the default outputs name VB-CABLE for another reason.
            if (Volatile.Read(ref _unfinished) is not null || VbCableDecisionPolicy.FindBlockers(processing.Conditions).Any()) return Status.MovedRoles;
            try
            {
                if (ReadRecord() is not VbCableRoleRecord record) return [];
                IReadOnlyList<AudioDefaultRole> moved = roles.FindMoved(record);
                if (moved.Count == 0 && HasRestarted(record)) ClearRecord();
                return moved;
            }
            catch (Exception exception)
            {
                log.Write(LogEvents.OperationFailed, exception, LogOperation.DefaultDeviceRecord);
                return Status.MovedRoles;
            }
        }

        /// <summary>Checks whether Windows was started again since a record.</summary>
        /// <param name="record">The record.</param>
        /// <returns>Whether it was.</returns>
        private bool HasRestarted(VbCableRoleRecord record) => timeProvider.GetUtcNow() - getUptime() - record.SystemStartedUtc > StartTolerance;

        /// <summary>Reads the stored record.</summary>
        /// <returns>The record, or null when there is none or it is unusable.</returns>
        private VbCableRoleRecord? ReadRecord()
        {
            try { return roleStore.Read() is string content ? VbCableRoleRecord.Parse(content) : null; }
            catch (Exception exception)
            {
                log.Write(LogEvents.OperationFailed, exception, LogOperation.DefaultDeviceRecord);
                return null;
            }
        }

        /// <summary>Removes the record. If this fails, the next start examines it again, which changes nothing.</summary>
        private void ClearRecord()
        {
            try { roleStore.Clear(); }
            catch (Exception exception) { log.Write(LogEvents.OperationFailed, exception, LogOperation.DefaultDeviceRecord); }
        }

        /// <summary>Stores a status and notifies the observer.</summary>
        /// <param name="status">The status.</param>
        private void Publish(VbCableManagementStatus status)
        {
            Volatile.Write(ref _status, status);
            StatusChanged?.Invoke();
        }
    }
}
