using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;

namespace SmartQuietCinema.Core.Routing
{
    /// <summary>
    /// Moves the console and multimedia default outputs to the virtual endpoint while processing runs, and returns them afterwards or
    /// after a crash.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A role is restored only while it still names the virtual endpoint. Any other endpoint means that the user or the operating
    /// system chose a new one, and that choice is kept.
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

        /// <summary>Takes the routing ownership for a new activation. The caller must end it with <see cref="RestoreAsync"/>, also after an exception.</summary>
        /// <exception cref="AudioRoutingException">Another instance owns the routing, or the stored recovery state is unusable.</exception>
        public void Acquire()
        {
            _lease = _store.TryAcquire() ?? throw new AudioRoutingException(AudioProcessingFailure.RoutingInUse, "Another application instance owns the default output routing.");
            _state = ReadState(_lease);
        }

        /// <summary>Stores the recovery state, assigns both roles to the virtual endpoint, and verifies the result.</summary>
        /// <param name="virtualEndpointId">The opaque ID of the virtual endpoint, whose audio must already be processed and played.</param>
        /// <param name="cancellationToken">Stops before the next role is changed.</param>
        /// <returns>A task that completes when both roles name the virtual endpoint.</returns>
        /// <remarks>
        /// The original endpoints are read immediately before they are stored, so a default output that the user changed while the route was
        /// starting is not lost. After any exception the caller must roll back with <see cref="RestoreAsync"/>.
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

        /// <summary>Returns the roles that still name the virtual endpoint and ends the ownership. Has no effect without ownership.</summary>
        /// <returns>
        /// Null when nothing is left to do; otherwise why sound may stay silent. After <see cref="AudioProcessingFailure.RestoreFailed"/> the
        /// recovery state stays stored for the next activation or application start.
        /// </returns>
        public async Task<AudioRoutingException?> RestoreAsync()
        {
            try
            {
                if (_lease is null || _state is null) return null;

                Exception? error = null;
                foreach (RoutedRenderRole role in Roles)
                {
                    if (!_state[role].RestorePending) continue;
                    try
                    {
                        await RestoreRoleAsync(role, _state).ConfigureAwait(false);
                        _state = _state.WithResolved(role);
                    }
                    catch (Exception exception) { error ??= exception; }
                }

                SaveProgress(_lease, _state);
                if (error is not null) return new(AudioProcessingFailure.RestoreFailed, error.Message, error);
                return IsAnyRoleAssigned(_state.VirtualEndpointId) ? new(AudioProcessingFailure.VirtualStillDefault, "A default output already named the virtual endpoint before activation.") : null;
            }
            finally
            {
                _lease?.Dispose();
                (_lease, _state) = (null, null);
            }
        }

        /// <summary>Undoes an activation whose process ended without restoring the default outputs.</summary>
        /// <returns>Null when nothing is pending, everything was restored, or another running instance owns the routing; otherwise the problem.</returns>
        public async Task<AudioRoutingException?> RecoverAsync()
        {
            AudioRoutingException? problem = null;
            try
            {
                _lease = _store.TryAcquire();
                if (_lease is not null) _state = ReadState(_lease);
            }
            catch (AudioRoutingException exception) { problem = exception; }
            catch (Exception exception) { problem = new(AudioProcessingFailure.RestoreFailed, exception.Message, exception); }

            // Without a state this only ends the ownership.
            return await RestoreAsync().ConfigureAwait(false) ?? problem;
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

        /// <summary>Restores one role if it still names the virtual endpoint, and confirms that it no longer does.</summary>
        /// <param name="role">The role to restore.</param>
        /// <param name="state">The recovery state that contains the original endpoint.</param>
        /// <returns>A task that completes when the role is resolved. An exception means that it still names the virtual endpoint.</returns>
        private async Task RestoreRoleAsync(RoutedRenderRole role, RoutingRecoveryState state)
        {
            if (!IsAssigned(role, state.VirtualEndpointId)) return;
            string originalId = state[role].OriginalEndpointId;
            // Assigning an unplugged endpoint would only store a preference and leave the role on the virtual endpoint.
            if (!_endpoints.IsActive(originalId)) throw new InvalidOperationException($"The previous {role} output is disconnected or disabled.");
            _endpoints.SetDefault(role, originalId);
            if (!await WaitUntilAsync(() => !IsAssigned(role, state.VirtualEndpointId)).ConfigureAwait(false))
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
    }
}
