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
    /// means that the user or the operating system chose a new one, and that choice is kept. Each role is resolved independently, so one can
    /// return to its original output while the other still waits for a missing device.
    /// </para>
    /// <para>
    /// Not thread-safe: <see cref="AudioProcessingController"/> calls it while holding its lifecycle semaphore. Every wait is bounded, so
    /// a failing system call cannot block shutdown for longer than the verification of both roles.
    /// </para>
    /// </remarks>
    /// <param name="endpoints">Reads and changes the default outputs.</param>
    /// <param name="store">Keeps the recovery state and the ownership between application instances.</param>
    internal sealed class DefaultRenderRouting(IDefaultRenderEndpoints endpoints, IRoutingRecoveryStore store)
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

                foreach (RoutedRenderRole role in Roles)
                {
                    if (IsAssigned(role, virtualEndpointId)) continue;
                    cancellationToken.ThrowIfCancellationRequested();
                    _endpoints.SetDefault(role, virtualEndpointId);
                    if (!await WaitUntilAsync(() => IsAssigned(role, virtualEndpointId)).ConfigureAwait(false))
                        throw new InvalidOperationException($"Windows accepted the request, but the default {role} output did not change.");
                }

                // The second role can only be judged together with the first one: another program may have reverted it meanwhile.
                DefaultRenderEndpoints after = _endpoints.Read();
                if (Roles.Any(role => !AudioEndpointSnapshot.IsSameEndpoint(after[role], virtualEndpointId))) throw new InvalidOperationException("A default output was changed again during activation.");
                if (!AudioEndpointSnapshot.IsSameEndpoint(after.CommunicationsId, before.CommunicationsId)) throw new InvalidOperationException("The default communications output changed during activation.");
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                throw new AudioRoutingException(AudioProcessingFailure.SwitchFailed, exception.Message, exception);
            }
        }

        /// <summary>Returns the roles that still name the virtual endpoint to their original outputs and ends the ownership. Has no effect without ownership.</summary>
        /// <returns>What is left to do. The recovery state of an unrestored role stays stored for the next attempt, activation or application start.</returns>
        public Task<RestoreResult> RestoreAsync() => ResolveAsync(role => MoveToOriginalAsync(role, _state!));

        /// <summary>
        /// Assigns an output that the user selected to every role that still waits for its original output, and ends the ownership. The selection
        /// replaces the original output, so a later start cannot return the role to it. Also takes over a state that an earlier attempt left behind.
        /// </summary>
        /// <param name="outputId">The opaque ID of an active physical output.</param>
        /// <returns>What is left to do. An unassigned role keeps its recovery state.</returns>
        public async Task<RestoreResult> AssignAsync(string outputId)
        {
            if (!IsOwned && TryOpenState() is AudioRoutingException problem) return new(new([], IsFailed: true, problem));
            return await ResolveAsync(async role =>
            {
                await MoveAsync(role, _state!.VirtualEndpointId, outputId).ConfigureAwait(false);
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
            catch (AudioRoutingException exception) { return exception; }
            catch (Exception exception) { return new(AudioProcessingFailure.RecoveryStateInvalid, exception.Message, exception); }
        }

        /// <summary>Resolves every pending role, stores the progress, and ends the ownership.</summary>
        /// <param name="moveAsync">Moves one role away from the virtual endpoint. Returns false when its original output is missing.</param>
        /// <returns>What is left to do.</returns>
        private async Task<RestoreResult> ResolveAsync(Func<RoutedRenderRole, Task<bool>> moveAsync)
        {
            try
            {
                if (_lease is null || _state is null) return default;

                List<string> missing = [], failed = [];
                Exception? error = null;
                foreach (RoutedRenderRole role in Roles)
                {
                    if (!_state[role].RestorePending) continue;
                    string originalId = _state[role].OriginalEndpointId;
                    try
                    {
                        if (!IsAssigned(role, _state.VirtualEndpointId) || await moveAsync(role).ConfigureAwait(false)) _state = _state.WithResolved(role);
                        else missing.Add(originalId);
                    }
                    catch (Exception exception)
                    {
                        error ??= exception;
                        failed.Add(originalId);
                    }
                }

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

        /// <summary>Finds the original outputs of the roles that still name the virtual endpoint.</summary>
        /// <returns>The distinct opaque IDs, or nothing without a state.</returns>
        private IEnumerable<string> FindWaitingOriginals()
        {
            if (_state is not RoutingRecoveryState state) return [];
            return Roles.Where(role => state[role].RestorePending && IsAssigned(role, state.VirtualEndpointId)).Select(role => state[role].OriginalEndpointId).Distinct(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>Reads the names of original outputs for messages.</summary>
        /// <param name="endpointIds">The opaque IDs. Two roles usually have the same output.</param>
        /// <returns>The distinct known names. An unknown or unreadable name is left out, because the restoration does not depend on it.</returns>
        private string[] GetNames(IEnumerable<string> endpointIds)
        {
            string? GetName(string id)
            {
                try { return _endpoints.GetName(id); }
                catch (Exception) { return null; }
            }

            return [.. endpointIds.Distinct(StringComparer.OrdinalIgnoreCase).Select(GetName).OfType<string>().Distinct()];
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
            bool isUnresolved = _state is not null && _state[role].RestorePending && AudioEndpointSnapshot.IsSameEndpoint(currentId, _state.VirtualEndpointId);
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
                await MoveAsync(role, state.VirtualEndpointId, originalId).ConfigureAwait(false);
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
        /// A task that completes when the role no longer names the virtual endpoint. That includes a third endpoint, which another program or the user
        /// assigned at the same moment. An exception means that the role still names the virtual endpoint.
        /// </returns>
        private async Task MoveAsync(RoutedRenderRole role, string virtualEndpointId, string targetId)
        {
            _endpoints.SetDefault(role, targetId);
            if (!await WaitUntilAsync(() => IsAssigned(role, targetId)).ConfigureAwait(false) && IsAssigned(role, virtualEndpointId))
                throw new InvalidOperationException($"Windows accepted the request, but the {role} output is still the virtual device.");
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

        /// <summary>Checks whether applications would still play to an endpoint that nobody processes anymore.</summary>
        /// <param name="endpointId">The virtual endpoint.</param>
        /// <returns>Whether a role names the endpoint; false when the outputs cannot be read, because nothing is pending then.</returns>
        private bool IsAnyRoleAssigned(string endpointId)
        {
            try { return Roles.Any(role => IsAssigned(role, endpointId)); }
            catch (Exception) { return false; }
        }

        /// <summary>What a restoration left to do.</summary>
        /// <param name="Pending">The roles whose recovery state is kept, or null when none is.</param>
        /// <param name="Problem">Why sound can stay silent although nothing is pending, or null.</param>
        internal readonly record struct RestoreResult(PendingRestoration? Pending = null, AudioRoutingException? Problem = null);
    }
}
