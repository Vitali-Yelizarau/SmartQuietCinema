using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;

namespace SmartQuietCinema.Core.Routing
{
    /// <summary>
    /// Turns the processing toggle into routing sessions: discovers the virtual endpoint, creates one <see cref="AudioRouteSession"/>
    /// per activation, and releases it on stop, failure, or shutdown.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A session can be started only once, so every activation creates a new one. All transitions hold one asynchronous semaphore:
    /// overlapping requests run one after another and at most one session exists at any time.
    /// </para>
    /// <para>
    /// Device discovery, session creation, start and disposal run on thread-pool threads. They can block in Core Audio, and without a
    /// UI synchronization context the audio library reports stream failures directly instead of posting them to the UI thread. The
    /// controller itself adds no audio thread. It never changes Windows default endpoints.
    /// </para>
    /// </remarks>
    /// <param name="endpointProvider">Supplies the active endpoints; queried again for every activation.</param>
    /// <param name="sessionFactory">Creates one session per activation.</param>
    public sealed class AudioProcessingController(IAudioOutputDeviceProvider endpointProvider, IAudioRouteSessionFactory sessionFactory) : IAsyncDisposable
    {
        private readonly IAudioOutputDeviceProvider _endpointProvider = endpointProvider ?? throw new ArgumentNullException(nameof(endpointProvider));
        private readonly IAudioRouteSessionFactory _sessionFactory = sessionFactory ?? throw new ArgumentNullException(nameof(sessionFactory));
        private readonly SemaphoreSlim _lifecycle = new(1, 1);
        private readonly CancellationTokenSource _shutdown = new();
        private AudioProcessingStatus _status = new(AudioProcessingState.Off);
        // Guarded by _lifecycle.
        private AudioRouteSession? _session;

        /// <summary>
        /// Occurs after <see cref="Status"/> changed. It is raised on a thread-pool thread while a transition is in progress, so handlers
        /// must return quickly and must not wait for a controller operation.
        /// </summary>
        public event Action? StatusChanged;

        /// <summary>Gets the current state and the last failure.</summary>
        public AudioProcessingStatus Status => Volatile.Read(ref _status);

        /// <summary>
        /// Starts processing into the selected output. Has no effect while processing is already running or after shutdown began.
        /// </summary>
        /// <param name="outputId">The opaque ID of the selected output, or null when nothing is selected.</param>
        /// <returns>A task that completes when the route runs or the failure was published in <see cref="Status"/>. Start failures are not thrown.</returns>
        public async Task StartAsync(string? outputId)
        {
            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_session is not null || _shutdown.IsCancellationRequested) return;
                await Task.Run(() => OpenSessionAsync(outputId)).ConfigureAwait(false);
            }
            finally
            {
                _lifecycle.Release();
            }
        }

        /// <summary>Stops processing and releases both devices. Has no effect when processing is off.</summary>
        /// <returns>A task that completes when the devices are released. Stop failures are published in <see cref="Status"/>, not thrown.</returns>
        public async Task StopAsync()
        {
            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_session is not null) await Task.Run(CloseSessionAsync).ConfigureAwait(false);
            }
            finally
            {
                _lifecycle.Release();
            }
        }

        /// <summary>Cancels a start in progress, releases an active route, and rejects later activations. Can be called repeatedly.</summary>
        /// <returns>A task that completes when no route remains.</returns>
        public async ValueTask DisposeAsync()
        {
            await _shutdown.CancelAsync().ConfigureAwait(false);
            await StopAsync().ConfigureAwait(false);
        }

        /// <summary>Discovers the endpoints, starts a new session, and publishes the result. The caller holds the lifecycle semaphore.</summary>
        /// <param name="outputId">The selected output ID, or null.</param>
        /// <returns>A task that completes when the outcome was published.</returns>
        private async Task OpenSessionAsync(string? outputId)
        {
            Publish(new(AudioProcessingState.Starting));
            AudioRouteSession? session = null;
            try
            {
                AudioEndpointSnapshot endpoints = _endpointProvider.GetActiveEndpoints();
                AudioOutputDevice? output = endpoints.FindRouteTarget(outputId);
                AudioProcessingFailure? problem = endpoints.VirtualEndpointProblem ?? (output is null ? AudioProcessingFailure.InvalidOutput : null);
                if (problem is not null)
                {
                    Publish(new(AudioProcessingState.Off, problem));
                    return;
                }

                session = _sessionFactory.Create(endpoints.VirtualEndpointIds[0], output!.Id);
                await session.StartAsync(_shutdown.Token).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                if (session is not null) await DisposeFailedSessionAsync(session).ConfigureAwait(false);
                bool canceled = exception is OperationCanceledException && _shutdown.IsCancellationRequested;
                AudioProcessingFailure failure = exception is AudioRoutePlaybackException ? AudioProcessingFailure.OutputFailed : AudioProcessingFailure.StartFailed;
                Publish(canceled ? new(AudioProcessingState.Off) : new(AudioProcessingState.Off, failure, exception));
                return;
            }

            _session = session;
            Publish(new(AudioProcessingState.Running));
            _ = CloseAfterFailureAsync(session);
        }

        /// <summary>Releases a session whose start failed. The start error is the one reported, so a further release error is not.</summary>
        /// <param name="session">The session that never ran.</param>
        /// <returns>A task that completes when the release attempt ends.</returns>
        private static async Task DisposeFailedSessionAsync(AudioRouteSession session)
        {
            try { await session.DisposeAsync().ConfigureAwait(false); }
            catch (Exception) { }
            // Reading the exception marks the faulted completion task as observed.
            _ = session.Completion.Exception;
        }

        /// <summary>Disposes the current session and publishes why processing is off. The caller holds the lifecycle semaphore.</summary>
        /// <returns>A task that completes when the devices are released.</returns>
        private async Task CloseSessionAsync()
        {
            AudioRouteSession session = _session!;
            Publish(new(AudioProcessingState.Stopping));
            Exception? stopError = null;
            try { await session.DisposeAsync().ConfigureAwait(false); }
            catch (Exception exception) { stopError = exception; }

            _session = null;
            // A stream failure explains more than the stop errors it usually causes, also when the user stopped at the same moment.
            if (session.Fault is Exception fault) Publish(new(AudioProcessingState.Off, AudioProcessingFailure.RouteFailed, fault));
            else if (stopError is not null) Publish(new(AudioProcessingState.Off, AudioProcessingFailure.StopFailed, stopError));
            else Publish(new(AudioProcessingState.Off));
        }

        /// <summary>Waits until a running session ends and releases it if it ended by itself, for example after device removal.</summary>
        /// <param name="session">The session to observe.</param>
        /// <returns>A task that completes when the session was released here or by a normal stop.</returns>
        private async Task CloseAfterFailureAsync(AudioRouteSession session)
        {
            try { await session.Completion.ConfigureAwait(false); }
            catch (Exception) { } // CloseSessionAsync reports the failure from the session.

            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                // After a normal stop the session was already released, and a new activation may own another session.
                if (ReferenceEquals(_session, session)) await CloseSessionAsync().ConfigureAwait(false);
            }
            finally
            {
                _lifecycle.Release();
            }
        }

        /// <summary>Stores a new status and notifies the observer.</summary>
        /// <param name="status">The new status.</param>
        private void Publish(AudioProcessingStatus status)
        {
            Volatile.Write(ref _status, status);
            StatusChanged?.Invoke();
        }
    }
}
