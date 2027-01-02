using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;

namespace SmartQuietCinema.Core.Routing
{
    /// <summary>
    /// Moves the console and multimedia default outputs to the virtual endpoint while processing is active, and returns them afterwards or
    /// after a crash. Processing that waits for a lost output is still active: the outputs stay where they are and the ownership is kept.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A role is changed only while it still names the virtual endpoint, which is checked directly before every change. Any other endpoint
    /// is kept. Each role is resolved independently, so one can return to its original output while the other still waits for a missing device.
    /// </para>
    /// <para>
    /// A role can change without a request from here. In particular, Windows was observed to change the multimedia role together with the console role, although
    /// only the console role was requested. Therefore a role that already has the wanted endpoint is normal, is not written again, and is recorded as such. Who
    /// changed a role is never known, so the log does not claim it.
    /// </para>
    /// <para>
    /// A new installation of the virtual device gives it new endpoint IDs, and Windows can make the new endpoint the default output. Such a replacement is as silent as the
    /// recorded endpoint and was not chosen by the user, so a role that names it still has to be restored.
    /// </para>
    /// <para>
    /// Not thread-safe: <see cref="AudioProcessingController"/> calls it while holding its lifecycle semaphore. Every wait is bounded, so
    /// a failing system call cannot block shutdown for longer than the verification of both roles.
    /// </para>
    /// </remarks>
    /// <param name="endpoints">Reads and changes the default outputs.</param>
    /// <param name="store">Keeps the recovery state and the ownership between application instances.</param>
    /// <param name="log">Receives every change of a default output.</param>
    /// <param name="recovery">Learns how the restoration of every role ended, or null.</param>
    internal sealed class DefaultRenderRouting(IDefaultRenderEndpoints endpoints, IRoutingRecoveryStore store, IDiagnosticLog log, RecoveryOperation? recovery = null)
    {
        /// <summary>How long the system may take to show a requested change. Longer values delay the report of a rejected change.</summary>
        private static readonly TimeSpan VerificationTimeout = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan VerificationInterval = TimeSpan.FromMilliseconds(50);
        private static readonly RoutedRenderRole[] Roles = [RoutedRenderRole.Console, RoutedRenderRole.Multimedia];

        private readonly IDefaultRenderEndpoints _endpoints = endpoints ?? throw new ArgumentNullException(nameof(endpoints));
        private readonly IRoutingRecoveryStore _store = store ?? throw new ArgumentNullException(nameof(store));
        private IRoutingRecoveryLease? _lease;
        private RoutingRecoveryState? _state;
        // The last state without pending roles. Only for reading the result: it gives no ownership, and nothing is restored from it.
        private RoutingRecoveryState? _completedState;
        // The endpoints that the present restoration has confirmed. They are checked again at its end, because the request for one role can change the other one.
        private readonly Dictionary<RoutedRenderRole, (string EndpointId, bool IsSwitched)> _confirmed = [];

        /// <summary>Gets how many roles had their original device again after a restoration of this instance so far, including those that had it already.</summary>
        public int RestoredCount { get; private set; }

        /// <summary>Gets how many of these roles this instance switched itself.</summary>
        public int SwitchedCount { get; private set; }

        /// <summary>Gets how many roles kept an output that is neither the virtual nor the original one. Nothing waits for them, so without this number a recovery would look complete.</summary>
        public int KeptCount { get; private set; }

        /// <summary>Gets the roles that the last restoration could not finish.</summary>
        public IReadOnlyList<RoutedRenderRole> PendingRoles { get; private set; } = [];

        /// <summary>Gets whether this instance owns the routing, which is the case from an activation until the outputs are given back.</summary>
        public bool IsOwned => _lease is not null;

        /// <summary>
        /// Gets the default outputs that processing has replaced, or null without ownership. Empty when one of them was the virtual endpoint already, because then it
        /// is not known where Windows would play.
        /// </summary>
        public IReadOnlyList<string>? OriginalOutputs => _lease is null || _state is not RoutingRecoveryState state ? null
            : Roles.Any(role => !state[role].RestorePending) ? [] : [.. Roles.Select(role => state[role].OriginalEndpointId).Distinct(StringComparer.OrdinalIgnoreCase)];

        /// <summary>Takes the routing ownership for a new activation. The caller must end it with <see cref="RestoreAsync"/>, also after an exception.</summary>
        /// <exception cref="AudioRoutingException">Another instance owns the routing, or the stored recovery state is unusable.</exception>
        public void Acquire()
        {
            _lease = _store.TryAcquire() ?? throw new AudioRoutingException(AudioProcessingFailure.RoutingInUse, "Another application instance owns the default output routing.");
            _state = ReadState(_lease);
            _completedState = null;
        }

        /// <summary>Stores the recovery state, assigns both roles to the virtual endpoint, and verifies the result.</summary>
        /// <param name="virtualEndpointId">The opaque ID of the virtual endpoint, whose audio must already be processed and played.</param>
        /// <param name="cancellationToken">Stops before the next role is changed.</param>
        /// <returns>A task that completes when both roles name the virtual endpoint.</returns>
        /// <remarks>
        /// The original endpoints are read immediately before they are stored, so a default output that the user changed while the route was
        /// starting is not lost. After any exception the caller must roll back with <see cref="RestoreAsync"/>, now or when processing ends.
        /// It can be called again during the ownership: roles that kept the virtual endpoint keep their recorded original and are not written.
        /// </remarks>
        /// <exception cref="AudioRoutingException">The state could not be stored, or the system did not make the requested change.</exception>
        public async Task SwitchAsync(string virtualEndpointId, CancellationToken cancellationToken)
        {
            try
            {
                DefaultRenderEndpoints before = _endpoints.Read();
                _state = new(RoutingRecoveryState.CurrentVersion, Environment.ProcessId, DateTimeOffset.UtcNow, virtualEndpointId,
                    RecordOriginal(RoutedRenderRole.Console, before, virtualEndpointId), RecordOriginal(RoutedRenderRole.Multimedia, before, virtualEndpointId));
                if (_state.HasPendingRoles) _lease!.Write(_state.Serialize());
                else _lease!.Clear();
                log.Write(LogEvents.OriginalOutputsRecorded, FindName(_state.Console.OriginalEndpointId), FindName(_state.Multimedia.OriginalEndpointId));

                foreach (RoutedRenderRole role in Roles)
                {
                    if (IsAssigned(role, virtualEndpointId))
                    {
                        log.Write(LogEvents.DefaultOutputAlreadyVirtual, role, FindName(virtualEndpointId));
                        continue;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    _endpoints.SetDefault(role, virtualEndpointId);
                    if (!await WaitUntilAsync(() => IsAssigned(role, virtualEndpointId)).ConfigureAwait(false))
                        throw new InvalidOperationException($"Windows accepted the request, but the default {role} output did not change.");
                    log.Write(LogEvents.DefaultOutputChanged, role, FindName(virtualEndpointId));
                }

                // The second role can only be judged together with the first one: another program may have reverted it meanwhile.
                DefaultRenderEndpoints after = _endpoints.Read();
                if (Roles.Any(role => !AudioEndpointSnapshot.IsSameEndpoint(after[role], virtualEndpointId))) throw new InvalidOperationException("A default output was changed again during activation.");
                if (!AudioEndpointSnapshot.IsSameEndpoint(after.CommunicationsId, before.CommunicationsId)) throw new InvalidOperationException("The default communications output changed during activation.");
                log.Write(LogEvents.DefaultOutputsVerified);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                throw new AudioRoutingException(AudioProcessingFailure.SwitchFailed, exception.Message, exception);
            }
        }

        /// <summary>
        /// Continues the ownership with the replacement of a virtual endpoint that does not exist anymore. Only roles that Windows has already moved to the replacement are
        /// considered later, so an output that the user selected meanwhile is kept. Changes no default output.
        /// </summary>
        /// <param name="virtualEndpointId">The opaque ID of the replacement.</param>
        public void AdoptVirtualEndpoint(string virtualEndpointId)
        {
            if (_lease is null || _state is null) return;
            _state = _state with { VirtualEndpointId = virtualEndpointId };
            SaveProgress(_lease, _state);
        }

        /// <summary>Returns the roles that still name the virtual endpoint to their original outputs and ends the ownership. Has no effect without ownership.</summary>
        /// <returns>What is left to do. The recovery state of an unrestored role stays stored for the next attempt, activation or application start.</returns>
        public Task<RestoreResult> RestoreAsync() => ResolveAsync(role => _state![role].OriginalEndpointId, LogEvents.DefaultOutputAlreadyOriginal, role => MoveToOriginalAsync(role, _state!));

        /// <summary>
        /// Assigns an output that the user selected to every role that still waits for its original output, and ends the ownership. The selection
        /// replaces the original output, so a later start cannot return the role to it. Also takes over a state that an earlier attempt left behind.
        /// </summary>
        /// <param name="outputId">The opaque ID of an active physical output.</param>
        /// <returns>What is left to do. An unassigned role keeps its recovery state.</returns>
        public async Task<RestoreResult> AssignAsync(string outputId)
        {
            if (!IsOwned && TryOpenState() is AudioRoutingException problem) return new(new([], IsFailed: true, problem));
            return await ResolveAsync(_ => outputId, LogEvents.ExitOutputAlreadyAssigned, async role =>
            {
                if (await MoveAsync(role, _state!.VirtualEndpointId, outputId).ConfigureAwait(false))
                {
                    log.Write(LogEvents.ExitOutputAssigned, role, FindName(outputId));
                    _confirmed[role] = (outputId, IsSwitched: true);
                }
                else KeepCurrent(role, LogEvents.DefaultOutputChangedMeanwhile);

                return true;
            }).ConfigureAwait(false);
        }

        /// <summary>Undoes an activation whose process ended without restoring the default outputs, or continues an incomplete restoration.</summary>
        /// <returns>What is left to do. Nothing when no state is stored, everything was restored, or another running instance owns the routing.</returns>
        public async Task<RestoreResult> RecoverAsync()
        {
            AudioRoutingException? problem = TryOpenState();
            // Without a state this only ends the ownership.
            RestoreResult result = await RestoreAsync().ConfigureAwait(false);
            return problem is null ? result : new(Problem: problem);
        }

        /// <summary>Finds the original outputs that <see cref="RestoreAsync"/> could assign now. Reads the system and changes nothing.</summary>
        /// <returns>The distinct opaque IDs of the active original outputs whose roles still name the virtual endpoint.</returns>
        public IReadOnlyList<string> FindRestorableOutputs() => [.. FindWaitingOriginals().Where(_endpoints.IsActive)];

        /// <summary>Checks before a restoration whether an original output is missing. Reads the system and changes nothing.</summary>
        /// <returns>The missing outputs, or null when every role can be tried. Also null when the system cannot be read: the attempt then reports the error.</returns>
        public PendingRestoration? FindMissingOutputs()
        {
            try
            {
                string[] missing = [.. FindWaitingOriginals().Where(id => !_endpoints.IsActive(id))];
                return missing.Length == 0 ? null : new(GetNames(missing));
            }
            catch (Exception) { return null; }
        }

        /// <summary>
        /// Checks whether the last restoration is complete and still in effect. It can be complete without that, because a role that the user changed is
        /// not restored. Reads the system and changes nothing, also when an original output has disappeared again.
        /// </summary>
        /// <returns>Whether every role names its original output and that output is active. False when no restoration was completed.</returns>
        public bool IsRestorationInEffect()
            => _completedState is RoutingRecoveryState state && Roles.All(role => IsAssigned(role, state[role].OriginalEndpointId) && _endpoints.IsActive(state[role].OriginalEndpointId));

        /// <summary>Takes the ownership to continue a stored state, unless another running instance has it.</summary>
        /// <returns>Null, also when nothing is stored; otherwise why the stored state is unusable.</returns>
        private AudioRoutingException? TryOpenState()
        {
            try
            {
                _lease = _store.TryAcquire();
                if (_lease is not null) _state = ReadState(_lease);
                return null;
            }
            catch (AudioRoutingException exception)
            {
                if (exception.Failure == AudioProcessingFailure.RecoveryStateInvalid) recovery?.MarkLost();
                return exception;
            }
            catch (Exception exception) { return new(AudioProcessingFailure.RecoveryStateInvalid, exception.Message, exception); }
        }

        /// <summary>Resolves every pending role, stores the progress, and ends the ownership.</summary>
        /// <param name="getTarget">Gets the endpoint that a role should have.</param>
        /// <param name="alreadyAssigned">The event for a role that has this endpoint without a request from here.</param>
        /// <param name="moveAsync">Moves one role away from the virtual endpoint. Returns false when its original output is missing.</param>
        /// <returns>What is left to do.</returns>
        /// <remarks>
        /// Every role is requested at most once in one call, also when the request for one role has changed the other one. A role that left the virtual endpoint is not changed
        /// again, even if it has the endpoint that was requested for the other role: that does not prove who changed it, and a correction could alternate between the roles.
        /// </remarks>
        private async Task<RestoreResult> ResolveAsync(Func<RoutedRenderRole, string> getTarget, LogEvent alreadyAssigned, Func<RoutedRenderRole, Task<bool>> moveAsync)
        {
            try
            {
                if (_lease is null || _state is null) return default;

                _confirmed.Clear();
                List<string> missing = [], failed = [];
                Exception? error = null;
                // Only for the log: a role that changes after this moment was not necessarily chosen by anybody, because the request for the other role can be the cause.
                DefaultRenderEndpoints? before = TryRead();
                foreach (RoutedRenderRole role in Roles)
                {
                    if (!_state[role].RestorePending) continue;
                    string originalId = _state[role].OriginalEndpointId;
                    try
                    {
                        string? currentId = _endpoints.Read()[role];
                        bool isChanged = !IsVirtual(currentId, _state.VirtualEndpointId);
                        if (isChanged && AudioEndpointSnapshot.IsSameEndpoint(currentId, getTarget(role)))
                        {
                            log.Write(alreadyAssigned, role, FindName(currentId));
                            _confirmed[role] = (currentId!, IsSwitched: false);
                        }
                        else if (isChanged) KeepCurrent(role, IsVirtual(before?[role], _state.VirtualEndpointId) ? LogEvents.DefaultOutputChangedMeanwhile : LogEvents.DefaultOutputKept);

                        if (isChanged || await moveAsync(role).ConfigureAwait(false)) _state = _state.WithResolved(role);
                        else missing.Add(originalId);
                    }
                    catch (Exception exception)
                    {
                        error ??= exception;
                        failed.Add(originalId);
                    }
                }

                ConfirmResult();
                PendingRoles = [.. Roles.Where(role => _state[role].RestorePending)];
                SaveProgress(_lease, _state);
                _completedState = _state.HasPendingRoles ? null : _state;
                if (failed.Count > 0) return new(new(GetNames(failed), IsFailed: true, error));
                if (missing.Count > 0) return new(new(GetNames(missing)));
                return IsAnyRoleAssigned(_state.VirtualEndpointId) ? new(Problem: new(AudioProcessingFailure.VirtualStillDefault, "A default output already named the virtual endpoint before activation.")) : default;
            }
            finally
            {
                _lease?.Dispose();
                (_lease, _state) = (null, null);
            }
        }

        /// <summary>
        /// Counts the confirmed roles after all requests. A role that has changed since its own confirmation is recorded as such and does not count as restored. Changes nothing.
        /// </summary>
        private void ConfirmResult()
        {
            // When the outputs are unreadable now, the confirmation of each single role stays valid.
            DefaultRenderEndpoints? after = TryRead();
            foreach ((RoutedRenderRole role, (string endpointId, bool isSwitched)) in _confirmed)
            {
                if (after is not null && !AudioEndpointSnapshot.IsSameEndpoint(after[role], endpointId))
                {
                    KeepCurrent(role, LogEvents.DefaultOutputChangedMeanwhile);
                    continue;
                }

                bool isOriginal = AudioEndpointSnapshot.IsSameEndpoint(endpointId, _state![role].OriginalEndpointId);
                if (isOriginal) RestoredCount++;
                if (isOriginal && isSwitched) SwitchedCount++;
                recovery?.Record(null, role, isOriginal ? RecoveryOutcome.Restored : RecoveryOutcome.Kept);
            }
        }

        /// <summary>Records that a role keeps an endpoint that is neither the virtual nor the wanted one. Changes nothing.</summary>
        /// <param name="role">The role.</param>
        /// <param name="logEvent">What is known about the change.</param>
        private void KeepCurrent(RoutedRenderRole role, LogEvent logEvent)
        {
            KeptCount++;
            log.Write(logEvent, role, FindCurrentName(role), FindName(_state![role].OriginalEndpointId));
            recovery?.Record(null, role, RecoveryOutcome.Kept);
        }

        /// <summary>Finds the original outputs of the roles that still name the virtual endpoint.</summary>
        /// <returns>The distinct opaque IDs, or nothing without a state.</returns>
        private IEnumerable<string> FindWaitingOriginals()
        {
            if (_state is not RoutingRecoveryState state) return [];
            return Roles.Where(role => state[role].RestorePending && IsVirtual(_endpoints.Read()[role], state.VirtualEndpointId)).Select(role => state[role].OriginalEndpointId).Distinct(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>Reads the names of original outputs for messages.</summary>
        /// <param name="endpointIds">The opaque IDs. Two roles usually have the same output.</param>
        /// <returns>The distinct known names. An unknown or unreadable name is left out, because the restoration does not depend on it.</returns>
        private string[] GetNames(IEnumerable<string> endpointIds)
        {
            return [.. endpointIds.Distinct(StringComparer.OrdinalIgnoreCase).Select(FindName).OfType<string>().Distinct()];
        }

        /// <summary>Reads the name of an endpoint for a message or for the log.</summary>
        /// <param name="endpointId">The opaque ID, or null.</param>
        /// <returns>The name, or null when it is unknown or unreadable.</returns>
        private string? FindName(string? endpointId)
        {
            try { return endpointId is null ? null : _endpoints.GetName(endpointId); }
            catch (Exception) { return null; }
        }

        /// <summary>Reads the name of a default output for the log, so an error here cannot change the result of a restoration.</summary>
        /// <param name="role">The role.</param>
        /// <returns>The name, or null when it is unknown or unreadable.</returns>
        private string? FindCurrentName(RoutedRenderRole role) => FindName(TryRead()?[role]);

        /// <summary>Reads the default outputs for a description that the restoration does not depend on.</summary>
        /// <returns>The outputs, or null when they are unreadable.</returns>
        private DefaultRenderEndpoints? TryRead()
        {
            try { return _endpoints.Read(); }
            catch (Exception) { return null; }
        }

        /// <summary>Reads the stored state. Unusable content is kept under another name, so it is reported once and does not block processing forever.</summary>
        /// <param name="lease">The current ownership.</param>
        /// <returns>The pending state, or null when nothing is stored.</returns>
        private static RoutingRecoveryState? ReadState(IRoutingRecoveryLease lease)
        {
            if (lease.Read() is not string content) return null;
            try { return RoutingRecoveryState.Parse(content); }
            catch (InvalidDataException exception)
            {
                throw new AudioRoutingException(AudioProcessingFailure.RecoveryStateInvalid, $"{exception.Message} {lease.Quarantine()}", exception);
            }
        }

        /// <summary>
        /// Decides what to restore for one role. A role that an earlier, unresolved activation left on its virtual endpoint keeps its
        /// original endpoint; otherwise that virtual endpoint would be recorded as the user's choice. This also applies when the new
        /// activation uses another virtual device.
        /// </summary>
        /// <param name="role">The role to record.</param>
        /// <param name="current">The current default outputs.</param>
        /// <param name="virtualEndpointId">The virtual endpoint of the new activation.</param>
        /// <returns>The recovery information of the role.</returns>
        private RoutingRecoveryRole RecordOriginal(RoutedRenderRole role, DefaultRenderEndpoints current, string virtualEndpointId)
        {
            string currentId = current[role] ?? throw new InvalidOperationException($"Windows has no default {role} output to restore later.");
            bool isUnresolved = _state is not null && _state[role].RestorePending && IsVirtual(currentId, _state.VirtualEndpointId);
            string originalId = isUnresolved ? _state![role].OriginalEndpointId : currentId;
            return new(originalId, RestorePending: !AudioEndpointSnapshot.IsSameEndpoint(originalId, virtualEndpointId));
        }

        /// <summary>Returns one role to its original output.</summary>
        /// <param name="role">The role to restore. It names the virtual endpoint.</param>
        /// <param name="state">The recovery state that contains the original endpoint.</param>
        /// <returns>Whether the role is resolved. False means that the output is not available, so no request was made or it had no effect.</returns>
        private async Task<bool> MoveToOriginalAsync(RoutedRenderRole role, RoutingRecoveryState state)
        {
            string originalId = state[role].OriginalEndpointId;
            // Assigning an unplugged endpoint would only store a preference and leave the role on the virtual endpoint.
            if (!_endpoints.IsActive(originalId)) return false;
            try
            {
                if (await MoveAsync(role, state.VirtualEndpointId, originalId).ConfigureAwait(false))
                {
                    log.Write(LogEvents.DefaultOutputRestored, role, FindName(originalId));
                    _confirmed[role] = (originalId, IsSwitched: true);
                }
                else KeepCurrent(role, LogEvents.DefaultOutputChangedMeanwhile);

                return true;
            }
            // A device that disappears during the request is missing again. That is no error, and it is restored when it returns.
            catch (Exception) when (!_endpoints.IsActive(originalId)) { return false; }
        }

        /// <summary>Assigns one role from the virtual endpoint to another one and confirms the change.</summary>
        /// <param name="role">The role to change. It names the virtual endpoint.</param>
        /// <param name="virtualEndpointId">The virtual endpoint.</param>
        /// <param name="targetId">The new endpoint.</param>
        /// <returns>
        /// A task that completes when the role no longer names the virtual endpoint. Its result is false for a third endpoint, which another program or the user
        /// assigned at the same moment. An exception means that the role still names the virtual endpoint.
        /// </returns>
        private async Task<bool> MoveAsync(RoutedRenderRole role, string virtualEndpointId, string targetId)
        {
            _endpoints.SetDefault(role, targetId);
            if (await WaitUntilAsync(() => IsAssigned(role, targetId)).ConfigureAwait(false)) return true;
            return IsVirtual(_endpoints.Read()[role], virtualEndpointId) ? throw new InvalidOperationException($"Windows accepted the request, but the {role} output is still the virtual device.") : false;
        }

        /// <summary>Stores which roles are still pending, or removes the state when none is.</summary>
        /// <param name="lease">The current ownership.</param>
        /// <param name="state">The state after the restoration attempt.</param>
        private static void SaveProgress(IRoutingRecoveryLease lease, RoutingRecoveryState state)
        {
            try
            {
                if (state.HasPendingRoles) lease.Write(state.Serialize());
                else lease.Clear();
            }
            catch (Exception)
            {
                // The previous state stays stored. It is safe to keep, because every recovery checks the current outputs first.
            }
        }

        /// <summary>Repeats a check until it succeeds or the verification time is over.</summary>
        /// <param name="condition">The check, which queries the system each time.</param>
        /// <returns>Whether the check succeeded.</returns>
        private static async Task<bool> WaitUntilAsync(Func<bool> condition)
        {
            long started = Environment.TickCount64;
            while (!condition())
            {
                if (Environment.TickCount64 - started >= VerificationTimeout.TotalMilliseconds) return false;
                await Task.Delay(VerificationInterval).ConfigureAwait(false);
            }

            return true;
        }

        /// <summary>Checks which endpoint a role currently has.</summary>
        /// <param name="role">The role to read.</param>
        /// <param name="endpointId">The expected endpoint.</param>
        /// <returns>Whether the role names the endpoint.</returns>
        private bool IsAssigned(RoutedRenderRole role, string endpointId) => AudioEndpointSnapshot.IsSameEndpoint(_endpoints.Read()[role], endpointId);

        /// <summary>Checks whether a default output is the recorded virtual endpoint or its replacement after a new installation.</summary>
        /// <param name="currentId">The present default output, or null.</param>
        /// <param name="virtualEndpointId">The recorded virtual endpoint.</param>
        /// <returns>Whether nothing would be heard there. An error of the query is an error of the restoration, so the role stays pending.</returns>
        private bool IsVirtual(string? currentId, string virtualEndpointId)
            => AudioEndpointSnapshot.IsSameEndpoint(currentId, virtualEndpointId) || currentId is not null && _endpoints.IsReplacement(currentId, virtualEndpointId);

        /// <summary>Checks whether applications would still play to an endpoint that nobody processes anymore.</summary>
        /// <param name="endpointId">The virtual endpoint.</param>
        /// <returns>Whether a role names the endpoint; false when the outputs cannot be read, because nothing is pending then.</returns>
        private bool IsAnyRoleAssigned(string endpointId)
        {
            try { return Roles.Any(role => IsVirtual(_endpoints.Read()[role], endpointId)); }
            catch (Exception) { return false; }
        }

        /// <summary>What a restoration left to do.</summary>
        /// <param name="Pending">The roles whose recovery state is kept, or null when none is.</param>
        /// <param name="Problem">Why sound can stay silent although nothing is pending, or null.</param>
        internal readonly record struct RestoreResult(PendingRestoration? Pending = null, AudioRoutingException? Problem = null);
    }
}
