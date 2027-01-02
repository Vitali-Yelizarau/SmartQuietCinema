using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.VirtualCable;

namespace SmartQuietCinema.Core.Routing
{
    /// <summary>
    /// Turns the processing toggle into routing sessions: discovers the endpoints, creates an <see cref="AudioRouteSession"/>,
    /// moves the default outputs to the virtual endpoint, and undoes both on stop, failure, or shutdown. When the selected output
    /// disappears, it suspends processing and continues on the same output, or on another one the user selects. After the computer has slept, it gives the
    /// default outputs back and continues only when the user confirms it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A session can be started only once, so every activation and every continuation creates a new one. Buffered audio and the DSP state
    /// end with the old session, so nothing recorded before an interruption is played after it. All transitions hold one asynchronous
    /// semaphore: overlapping requests run one after another and at most one session exists at any time.
    /// </para>
    /// <para>
    /// Device discovery, session creation, start and disposal run on thread-pool threads. They can block in Core Audio, and without a
    /// UI synchronization context the audio library reports stream failures directly instead of posting them to the UI thread. The
    /// controller itself adds no audio thread.
    /// </para>
    /// <para>
    /// The default outputs change after a session started and are restored before it stops. The order matters, because the virtual endpoint
    /// is silent without a session. A lost output is the exception: the default outputs keep naming the virtual endpoint without a session,
    /// because that silence is what prevents unexpected playback on another device. Restoring them then takes a decision of the user or the
    /// end of the application.
    /// </para>
    /// <para>
    /// The virtual endpoint is chosen once per activation. A device that appears later is considered by the next activation. A route never
    /// moves to another output by itself.
    /// </para>
    /// <para>
    /// A waiting period belongs to one <see cref="OutputReconnection"/>. Only the current one may open a route, and it checks that while it
    /// holds the semaphore. Stop, shutdown and a selection by the user cancel it before they wait for the semaphore, so a late reconnection
    /// can neither turn processing on again nor replace a newer selection.
    /// </para>
    /// <para>
    /// A sleep ends every route and every waiting period, and nothing that began before it may open a route afterwards. A power notification only begins a new
    /// sleep cycle. The audio threads notice that at their next buffer and submit silence, and <see cref="ApplySleepAsync"/> does the rest: it compares the
    /// current cycle with the last one it handled. The order, the number and the absence of notifications therefore do not matter: the audio threads and every
    /// operation that could open a route also detect a sleep themselves. The wait after a sleep only looks for the output. Opening a route then takes
    /// <see cref="ConfirmResumeAsync"/>.
    /// </para>
    /// <para>
    /// Giving the default outputs back is a separate operation with its own <see cref="EndpointWatch"/>. When processing is off but an original
    /// output is missing, the watch waits without a time limit and returns the outputs as soon as the device is back. It never starts
    /// processing. The recovery state is read again for every attempt, so roles that the user changed meanwhile are left alone.
    /// </para>
    /// <para>
    /// A request to close the application runs through <see cref="RequestExitAsync"/>. Until it is canceled or the controller is disposed, no
    /// processing can start or continue, and the same watch gives the default outputs back when that becomes possible. Processing is off
    /// afterwards, and the application stays open: only the user decides whether it closes.
    /// </para>
    /// <para>
    /// Applications with their own output are the matter of <see cref="ApplicationProcessing"/>, which shares the semaphore and is called at fixed points: after the
    /// default outputs were taken, and before they are given back. A consent of the user covers one output. It is checked before every activation, and nothing is
    /// started when it does not fit anymore. Every other problem with an application leaves processing running and is reported separately.
    /// </para>
    /// </remarks>
    public sealed class AudioProcessingController : IAsyncDisposable, IProcessingMaintenance
    {
        /// <summary>
        /// How long a reconnected route must run before another loss begins a new waiting period. An earlier loss continues the previous period,
        /// so a device that connects and fails in quick succession cannot keep the application waiting without end.
        /// </summary>
        private static readonly TimeSpan StableRunTime = TimeSpan.FromSeconds(5);

        /// <summary>
        /// How often a rejected restoration is repeated after one device change. More attempts cannot help with a permanent error; the next device
        /// change allows the same number again.
        /// </summary>
        private const int MaximumRestoreAttempts = 10;

        /// <summary>
        /// How many consecutive checks must find the output after a sleep before the default outputs return to it. Windows can list a Bluetooth device for a
        /// moment although its connection did not survive the sleep. The checks are <see cref="EndpointWatch.RetryInterval"/> apart.
        /// </summary>
        private const int RequiredOutputChecks = 2;

        /// <summary>
        /// How often a confirmed continuation tries to open the route. The audio services can need a moment after a sleep. More attempts would only delay the
        /// message about a permanent error.
        /// </summary>
        private const int MaximumResumeAttempts = 3;

        /// <summary>
        /// How long the application waits for the end of an announced sleep while the computer keeps running. Only a sleep that was given up, or notifications in
        /// the wrong order, lead to this. A computer needs less time to fall asleep, and a sleep that begins later nevertheless counts as a new one.
        /// </summary>
        private static readonly TimeSpan MissingResumeDelay = TimeSpan.FromSeconds(10);

        private readonly IAudioOutputDeviceProvider _endpointProvider;
        private readonly IAudioRouteSessionFactory _sessionFactory;
        private readonly IDefaultRenderEndpoints _defaultEndpoints;
        private readonly IAudioEndpointMonitor _endpointMonitor;
        private readonly ISystemPowerMonitor _powerMonitor;
        private readonly SleepCycleTracker _sleep;
        private readonly IDiagnosticLog _log;
        private readonly TimeProvider _time;
        private readonly SemaphoreSlim _lifecycle = new(1, 1);
        private readonly CancellationTokenSource _shutdown = new();
        private AudioProcessingStatus _status = new(AudioProcessingState.Off);
        // The number of stop requests that have not finished yet.
        private int _stopRequests;
        // Whether a check of the running output is already scheduled, so a burst of notifications causes one check.
        private int _isOutputCheckScheduled;
        // The wait for the output: an OutputReconnection during a limited period, a plain watch after such a period that followed a sleep. Written while
        // holding _lifecycle; read without it to signal or cancel the wait.
        private EndpointWatch? _outputWatch;
        // As _outputWatch, for the default outputs. Exists exactly while _restoration is set and the controller is not disposed.
        private EndpointWatch? _restorationWatch;
        // Set outside the semaphore, so an attempt that is waiting for it does not start a route anymore.
        private bool _isExitRequested;

        // Guarded by _lifecycle. The output is set from a successful activation until processing is off, also while no session exists because the output is
        // lost or the computer has slept. The virtual endpoint belongs to it as long as the default outputs are owned.
        private readonly DefaultRenderRouting _routing;
        private readonly RecoveryOperation _recovery;
        // The summary belongs to the start. A repeated attempt is not summarized again, and its end is recognized by the operation above.
        private bool _isRecoverySummarized;
        // Set while an operation changes the virtual audio device. Nothing may start then.
        private bool _isBlocked;
        private readonly ApplicationProcessing? _applications;
        private AudioRouteSession? _session;
        private AudioOutputDevice? _output;
        private string? _virtualEndpointId;
        private PendingRestoration? _restoration;
        // The last logged status, because device changes publish the same one repeatedly.
        private AudioProcessingStatus? _loggedStatus;
        // Set when the running session was opened by an automatic reconnection.
        private (long PeriodStartedAt, long ReconnectedAt)? _lastReconnection;
        // The last sleep cycles whose beginning and end were handled. Every cycle is handled once, however often it is reported.
        private int _enteredSleepCycle;
        private int _leftSleepCycle;

        /// <summary>Creates the controller and starts listening for endpoint and power changes. It opens no device.</summary>
        /// <param name="endpointProvider">Supplies the active endpoints; queried again for every activation and reconnection attempt.</param>
        /// <param name="sessionFactory">Creates the sessions.</param>
        /// <param name="defaultEndpoints">Reads and changes the default outputs.</param>
        /// <param name="recoveryStore">Keeps the original default outputs until they are restored.</param>
        /// <param name="endpointMonitor">Reports endpoint changes. The controller does not dispose it.</param>
        /// <param name="powerMonitor">Reports sleep and resume. The controller does not dispose it.</param>
        /// <param name="time">The clock of the waiting periods.</param>
        /// <param name="log">Receives every change with its technical details.</param>
        /// <param name="applications">
        /// Allows the routing of single applications. Null when the system does not support it: processing then works the same way, but applications with their own
        /// output are not processed.
        /// </param>
        public AudioProcessingController(IAudioOutputDeviceProvider endpointProvider, IAudioRouteSessionFactory sessionFactory, IDefaultRenderEndpoints defaultEndpoints, IRoutingRecoveryStore recoveryStore, IAudioEndpointMonitor endpointMonitor, ISystemPowerMonitor powerMonitor, TimeProvider time, IDiagnosticLog log, ApplicationRoutingPorts? applications = null)
        {
            _endpointProvider = endpointProvider ?? throw new ArgumentNullException(nameof(endpointProvider));
            _sessionFactory = sessionFactory ?? throw new ArgumentNullException(nameof(sessionFactory));
            _defaultEndpoints = defaultEndpoints ?? throw new ArgumentNullException(nameof(defaultEndpoints));
            _endpointMonitor = endpointMonitor ?? throw new ArgumentNullException(nameof(endpointMonitor));
            _powerMonitor = powerMonitor ?? throw new ArgumentNullException(nameof(powerMonitor));
            _time = time ?? throw new ArgumentNullException(nameof(time));
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _recovery = new(log);
            _routing = new(defaultEndpoints, recoveryStore, log, _recovery);
            if (applications is not null) _applications = new(applications, endpointProvider, defaultEndpoints, () => _routing.OriginalOutputs, _lifecycle, time, log, _recovery, SettleRecovery);
            _sleep = new(powerMonitor);
            _endpointMonitor.Changed += OnEndpointsChanged;
            _powerMonitor.Changed += OnPowerChanged;
        }

        /// <summary>
        /// Occurs after <see cref="Status"/> changed. It is raised on a thread-pool thread while a transition is in progress, so handlers
        /// must return quickly and must not wait for a controller operation.
        /// </summary>
        public event Action? StatusChanged;

        /// <summary>Gets the current state and the last failure.</summary>
        public AudioProcessingStatus Status => Volatile.Read(ref _status);

        /// <summary>Gets the routing of single applications, or null when the system does not support it. The controller decides when it acts.</summary>
        public ApplicationProcessing? Applications => _applications;

        /// <summary>Gets how long the application still waits for the lost output, or zero when it does not wait.</summary>
        public TimeSpan ReconnectionTimeRemaining => (Volatile.Read(ref _outputWatch) as OutputReconnection)?.Remaining ?? TimeSpan.Zero;

        /// <inheritdoc />
        public VbCableConditions Conditions => new(Status, _applications?.Status ?? ApplicationProcessingStatus.Empty, Volatile.Read(ref _isRecoverySummarized), IsOperationRunning: false);

        /// <inheritdoc />
        public async Task<IDisposable?> TryBlockAsync()
        {
            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_isBlocked || _output is not null || _session is not null || _routing.IsOwned || _shutdown.IsCancellationRequested || VbCableDecisionPolicy.FindBlockers(Conditions).Any()) return null;
                Volatile.Write(ref _isBlocked, true);
                return new MaintenanceBlock(this);
            }
            finally
            {
                _lifecycle.Release();
            }
        }

        /// <summary>Gets whether a stop or the shutdown was requested, so a lost output is not worth reporting anymore.</summary>
        private bool IsEnding => _shutdown.IsCancellationRequested || Volatile.Read(ref _stopRequests) > 0;

        /// <summary>
        /// Restores default outputs that a previous application run left on the virtual endpoint. Must run before the first activation is
        /// offered. If an original output is missing, the restoration continues by itself when the device returns. Has no effect while
        /// processing is active.
        /// </summary>
        /// <returns>What was restored by this call and what is left. An unresolved problem is also published in <see cref="Status"/>, not thrown.</returns>
        public async Task<RecoveryReport> RecoverAsync()
        {
            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                int outputs = _routing.RestoredCount, switched = _routing.SwitchedCount, kept = _routing.KeptCount, applications = _applications?.RestoredCount ?? 0;
                if (_output is null) await Task.Run(RecoverRoutingAsync).ConfigureAwait(false);
                int pendingOutputs = _restoration is null ? 0 : Math.Max(1, _routing.PendingRoles.Count);
                RecoveryReport report = new(_routing.RestoredCount - outputs, _routing.SwitchedCount - switched, (_applications?.RestoredCount ?? 0) - applications, pendingOutputs, _applications?.Status.Pending.Count ?? 0, _output is null ? Status.Failure : null, _applications?.Status.HasLostRecovery ?? false, _routing.KeptCount - kept);
                // Written before the semaphore is released: a later attempt could otherwise report the end before this summary.
                if (!_isRecoverySummarized) report.WriteTo(_log, _recovery.LastResult);
                _isRecoverySummarized = true;
                return report;
            }
            finally
            {
                _lifecycle.Release();
            }
        }

        /// <summary>
        /// Starts processing into the selected output. Has no effect while processing is already active, while the virtual device is being changed, or after shutdown began. While a confirmation after a
        /// sleep is awaited, the request replaces the answer.
        /// </summary>
        /// <param name="outputId">The opaque ID of the selected output, or null when nothing is selected.</param>
        /// <param name="selection">The applications that the user confirmed, or null when the user was not asked. Then no application is redirected.</param>
        /// <returns>
        /// A task that completes when the route runs and receives the default outputs, or when the failure was published in <see cref="Status"/>. Start failures are
        /// not thrown. Its result is false when nothing was started, because the situation is not the one anymore that the user confirmed: ask again.
        /// </returns>
        public async Task<bool> StartAsync(string? outputId, ConfirmedApplicationSelection? selection = null)
        {
            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_shutdown.IsCancellationRequested || Volatile.Read(ref _isExitRequested) || Volatile.Read(ref _isBlocked)) return true;
                return await Task.Run(async () =>
                {
                    await ApplySleepAsync().ConfigureAwait(false);
                    if (_output is not null && Status.State != AudioProcessingState.AwaitingConfirmation) return true;
                    if (!IsConsentValid(selection, outputId)) return false;
                    _output = null;
                    AttemptResult result = await ActivateAsync(outputId).ConfigureAwait(false);
                    if (result.Failure is not null || result.IsConsentRequired) Publish(new(AudioProcessingState.Off, result.Failure, result.Error));
                    return !result.IsConsentRequired;
                }).ConfigureAwait(false);
            }
            finally
            {
                _lifecycle.Release();
            }
        }

        /// <summary>
        /// Continues suspended processing on an output the user selected, which can be another one or the lost one. Ends the automatic
        /// reconnection. Has no effect when processing was turned off meanwhile.
        /// </summary>
        /// <param name="outputId">The opaque ID of the selected output, or null when nothing is selected.</param>
        /// <param name="selection">
        /// The applications that the user confirmed for this output, or null when the user was not asked. Null is enough for the output of the present consent, and
        /// for another one while no application is redirected.
        /// </param>
        /// <returns>
        /// A task that completes when the route runs, or when the failure was published in <see cref="Status"/>. Failures are not thrown and leave processing
        /// suspended. Its result is false when the user has to be asked about the applications first. Processing is suspended then as well, without a wait for the lost
        /// output, because the user has decided against it.
        /// </returns>
        /// <remarks>
        /// The selection wins over an automatic reconnection that finished just before: a route to another output is replaced. Unlike the
        /// automatic reconnection, this request takes the default outputs again if they were changed during the interruption, because the user
        /// asked for processing now. The outputs selected meanwhile are recorded and restored later.
        /// </remarks>
        public async Task<bool> ResumeAsync(string? outputId, ConfirmedApplicationSelection? selection = null)
        {
            if (Volatile.Read(ref _isExitRequested)) return true;
            Volatile.Read(ref _outputWatch)?.Cancel();
            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                return await Task.Run(async () =>
                {
                    await ApplySleepAsync().ConfigureAwait(false);
                    if (_output is null || IsEnding) return true;
                    if (_session is not null && AudioEndpointSnapshot.IsSameEndpoint(_output.Id, outputId)) return true;
                    if (IsConsentValid(selection, outputId)) return await ContinueOnSelectedOutputAsync(outputId).ConfigureAwait(false);
                    // A route that was reconnected meanwhile keeps running on the output that the user has agreed to.
                    if (_session is null) await SuspendWithoutWaitAsync(default, Status.SleepCycle).ConfigureAwait(false);
                    return false;
                }).ConfigureAwait(false);
            }
            finally
            {
                _lifecycle.Release();
            }
        }

        /// <summary>
        /// Continues processing after a sleep because the user confirmed it. Everything is checked again and the route is new. Has no effect when the question is
        /// not current anymore, for example because the computer has slept again.
        /// </summary>
        /// <param name="sleepCycle">The <see cref="AudioProcessingStatus.SleepCycle"/> of the question that the user answered.</param>
        /// <param name="selection">The applications that the user confirmed now, or null to use the consent from before the sleep again.</param>
        /// <returns>
        /// A task that completes when the route runs, or when the failure was published in <see cref="Status"/>. After a failure the default outputs are
        /// given back again and the question stays open. Its result is false when the earlier consent does not cover the present situation. Nothing was changed
        /// then, and the question stays open until the user has confirmed the applications again.
        /// </returns>
        public async Task<bool> ConfirmResumeAsync(int sleepCycle, ConfirmedApplicationSelection? selection = null)
        {
            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                if (IsEnding || Volatile.Read(ref _isExitRequested)) return true;
                return await Task.Run(async () =>
                {
                    await ApplySleepAsync().ConfigureAwait(false);
                    if (!IsQuestionOpen(sleepCycle)) return true;
                    return IsConsentValid(selection ?? _applications?.Consent, _output!.Id) && await ContinueAfterSleepAsync(sleepCycle).ConfigureAwait(false);
                }).ConfigureAwait(false);
            }
            finally
            {
                _lifecycle.Release();
            }
        }

        /// <summary>
        /// Applies a changed selection of applications while processing is active, because the user reviewed them. Applications that are not selected anymore get their
        /// outputs back. Has no effect without a running route.
        /// </summary>
        /// <param name="selection">The applications that the user confirmed for the output in use.</param>
        /// <returns>A task whose result is false when an application has changed since the dialog, so the user has to be asked again. Processing continues in any case.</returns>
        public async Task<bool> ApplySelectionAsync(ConfirmedApplicationSelection selection)
        {
            ArgumentNullException.ThrowIfNull(selection);
            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_applications is null || IsEnding || Volatile.Read(ref _isExitRequested)) return true;
                return await Task.Run(async () =>
                {
                    await ApplySleepAsync().ConfigureAwait(false);
                    if (_session is null) return true;
                    if (!IsConsentValid(selection, _output!.Id)) return false;
                    try
                    {
                        await _applications.RestoreUnselectedAsync().ConfigureAwait(false);
                        await _applications.RedirectAsync(_virtualEndpointId!, _shutdown.Token).ConfigureAwait(false);
                        return true;
                    }
                    catch (ApplicationConsentException) { return false; }
                    catch (OperationCanceledException) { return true; } // The shutdown that follows gives everything back.
                }).ConfigureAwait(false);
            }
            finally
            {
                _lifecycle.Release();
            }
        }

        /// <summary>Keeps processing off after a sleep because the user refused to continue. Has no effect when the question is not current anymore.</summary>
        /// <param name="sleepCycle">The <see cref="AudioProcessingStatus.SleepCycle"/> of the question that the user answered.</param>
        /// <returns>A task that completes when processing is off. Default outputs that still wait for a missing device are restored later as usual.</returns>
        public async Task DeclineResumeAsync(int sleepCycle)
        {
            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!_shutdown.IsCancellationRequested && IsQuestionOpen(sleepCycle)) await Task.Run(DeactivateAsync).ConfigureAwait(false);
            }
            finally
            {
                _lifecycle.Release();
            }
        }

        /// <summary>
        /// Finds other devices that would play sound again if suspended processing were turned off now, because they were the default outputs
        /// before. Lets the UI warn the user before that happens. Changes nothing.
        /// </summary>
        /// <returns>The display names, without the lost output itself. Empty when processing is not suspended or when the devices cannot be read.</returns>
        public async Task<IReadOnlyList<string>> FindOutputsRestoredByStopAsync()
        {
            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_session is not null || _output is not AudioOutputDevice lost) return [];
                return await Task.Run(() =>
                {
                    // Applications with an own output are heard there again as well.
                    IReadOnlyList<string> restorable = [.. _routing.FindRestorableOutputs(), .. _applications?.RedirectedOutputs ?? []];
                    return restorable.Count == 0 ? [] : _endpointProvider.GetActiveEndpoints().OutputDevices
                        .Where(device => restorable.Contains(device.Id, StringComparer.OrdinalIgnoreCase) && !AudioEndpointSnapshot.IsSameEndpoint(device.Id, lost.Id))
                        .Select(device => device.Name).ToArray();
                }).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The restoration needs the same queries, so it would not reach another device either.
                return [];
            }
            finally
            {
                _lifecycle.Release();
            }
        }

        /// <summary>Restores the default outputs, stops processing, and releases both devices, also while processing is suspended. Has no effect when processing is off.</summary>
        /// <returns>A task that completes when the devices are released. Stop failures are published in <see cref="Status"/>, not thrown.</returns>
        public async Task StopAsync()
        {
            Interlocked.Increment(ref _stopRequests);
            Volatile.Read(ref _outputWatch)?.Cancel();
            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_output is not null) await Task.Run(DeactivateAsync).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref _stopRequests);
                _lifecycle.Release();
            }
        }

        /// <summary>
        /// Prepares closing the application: gives the default outputs back, or finds out why that is not possible now. Can be called repeatedly.
        /// </summary>
        /// <returns>
        /// Null when the application can close with <see cref="DisposeAsync"/>. Otherwise what prevents it. <see cref="Status"/> then contains the same
        /// information. Its restoration becomes null as soon as the obstacle is gone, for example because the device returned; processing is off then.
        /// </returns>
        /// <remarks>
        /// Active processing is not touched while an original output is missing, so the user can still cancel. From this call on nothing starts or
        /// continues processing until <see cref="CancelExitAsync"/>. The waiting period of a lost output keeps running.
        /// </remarks>
        public async Task<PendingRestoration?> RequestExitAsync()
        {
            Volatile.Write(ref _isExitRequested, true);
            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_shutdown.IsCancellationRequested) return null;
                await Task.Run(ReleaseRoutingAsync).ConfigureAwait(false);
                return _restoration;
            }
            finally
            {
                _lifecycle.Release();
            }
        }

        /// <summary>
        /// Gives the default outputs to an output that the user selected and confirmed for the time after closing. Only roles that this application
        /// still has to return are changed. Processing ends, because its default outputs are gone.
        /// </summary>
        /// <param name="outputId">The opaque ID of the selected output, or null.</param>
        /// <returns>Whether the selected output was assigned, so the application can close now.</returns>
        public async Task<ExitOutputResult> AssignExitOutputAsync(string? outputId)
        {
            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_restoration is null) return ExitOutputResult.NotNeeded;
                return await Task.Run(async () =>
                {
                    // Checked again, because the device can have disappeared since it was displayed.
                    if (_endpointProvider.GetActiveEndpoints().FindRouteTarget(outputId) is not AudioOutputDevice output) return ExitOutputResult.OutputUnavailable;
                    await RestoreApplicationsAsync().ConfigureAwait(false);
                    DefaultRenderRouting.RestoreResult result = await _routing.AssignAsync(output.Id).ConfigureAwait(false);
                    await EndProcessingAsync(result).ConfigureAwait(false);
                    return _restoration is null ? ExitOutputResult.Applied : ExitOutputResult.Failed;
                }).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                _log.Write(LogEvents.OperationFailed, exception, LogOperation.ExitOutput);
                return ExitOutputResult.Failed;
            }
            finally
            {
                _lifecycle.Release();
            }
        }

        /// <summary>
        /// Checks whether Windows uses the original outputs now, after a pending restoration has ended. It can also have ended because the user selected
        /// another output, and a restored device can disappear again. Changes nothing and does not take the outputs back.
        /// </summary>
        /// <returns>Whether every restored role names its original output and that output is available.</returns>
        public async Task<bool> IsRestorationInEffectAsync()
        {
            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                return _restoration is null && await Task.Run(_routing.IsRestorationInEffect).ConfigureAwait(false);
            }
            finally
            {
                _lifecycle.Release();
            }
        }

        /// <summary>
        /// Withdraws <see cref="RequestExitAsync"/>. A lost output is reconnected again if its waiting period is not over, and a pending restoration goes
        /// on. Changes no default output.
        /// </summary>
        /// <returns>A task that completes when the application can be used again.</returns>
        public async Task CancelExitAsync()
        {
            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                Volatile.Write(ref _isExitRequested, false);
                if (_output is null || _shutdown.IsCancellationRequested) return;
                if (_routing.IsOwned || Status.SleepCycle != 0)
                {
                    // Owned outputs are restored when processing ends. After a sleep they can already have been given back, and a missing rest is still awaited.
                    if (_routing.IsOwned) TrackRestoration(null);
                    Publish(Status);
                    OnEndpointsChanged(); // Checks what the request to close has postponed.
                }
                // The outputs were given back at the same moment, so processing would run without receiving any sound.
                else await Task.Run(() => EndProcessingAsync(default)).ConfigureAwait(false);
            }
            finally
            {
                _lifecycle.Release();
            }
        }

        /// <summary>
        /// Cancels a start, a reconnection or a restoration in progress, restores the default outputs, releases an active route, and rejects later
        /// activations. Can be called repeatedly. Without active processing it retries a restoration that failed earlier.
        /// </summary>
        /// <returns>A task that completes when no route remains. An unrestored output stays in the recovery state for the next application start.</returns>
        public async ValueTask DisposeAsync()
        {
            _endpointMonitor.Changed -= OnEndpointsChanged;
            _powerMonitor.Changed -= OnPowerChanged;
            await _shutdown.CancelAsync().ConfigureAwait(false);
            Volatile.Read(ref _outputWatch)?.Cancel();
            Volatile.Read(ref _restorationWatch)?.Cancel();
            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                await Task.Run(_output is null ? RecoverRoutingAsync : DeactivateAsync).ConfigureAwait(false);
            }
            finally
            {
                _applications?.Dispose();
                _lifecycle.Release();
            }
        }

        /// <summary>
        /// Restores what an interrupted activation or an incomplete restoration left behind, and publishes the result. The caller holds the
        /// lifecycle semaphore and has checked that no route uses the default outputs.
        /// </summary>
        /// <returns>A task that completes when the outcome was published.</returns>
        private async Task RecoverRoutingAsync()
        {
            // First, as at a normal end: the default outputs can still be silent, and then nothing is heard on a wrong device in between.
            if (_applications is not null) await _applications.RecoverAsync().ConfigureAwait(false);
            PendingRestoration? before = _restoration;
            DefaultRenderRouting.RestoreResult result = before is null ? await _routing.RecoverAsync().ConfigureAwait(false) : await GiveRoutingBackAsync().ConfigureAwait(false);
            TrackRestoration(result.Pending);
            if (result.Problem is AudioRoutingException problem) Publish(Status with { Failure = problem.Failure, Error = problem });
            else if (before is not null || result.Pending is not null) Publish(Status);
        }

        /// <summary>
        /// Gives the default outputs back, whether they are still owned or an earlier attempt has left some of them behind. Does nothing when nothing is left to
        /// do, so outputs that the user or Windows has selected meanwhile are not touched. The caller holds the lifecycle semaphore.
        /// </summary>
        /// <returns>What is left to do.</returns>
        private async Task<DefaultRenderRouting.RestoreResult> GiveRoutingBackAsync()
        {
            if (_routing.IsOwned) return await _routing.RestoreAsync().ConfigureAwait(false);
            if (_restoration is not PendingRestoration before) return default;
            DefaultRenderRouting.RestoreResult result = await _routing.RecoverAsync().ConfigureAwait(false);
            if (result.Problem?.Failure != AudioProcessingFailure.RecoveryStateInvalid) return result;
            // The state was readable before, so another program probably uses the file at this moment. Giving up would leave the computer silent.
            return new(before with { IsFailed = true, Error = result.Problem });
        }

        /// <summary>
        /// Gives the default outputs back for an application that is about to close. The caller holds the lifecycle semaphore.
        /// </summary>
        /// <returns>A task that completes when the outcome was published. <see cref="_restoration"/> contains what is left to do.</returns>
        /// <remarks>
        /// While processing is active, nothing is changed as long as an original output is missing, because the user can still cancel. After a
        /// success at the first attempt a running route is left to <see cref="DisposeAsync"/>, so the application announces its end before the slow release
        /// of the devices. If the user was asked meanwhile, the application may stay open, so processing ends here together with its default outputs.
        /// </remarks>
        private async Task ReleaseRoutingAsync()
        {
            if (_output is null || !_routing.IsOwned)
            {
                await RecoverRoutingAsync().ConfigureAwait(false);
                return;
            }

            PendingRestoration? pending = _routing.FindMissingOutputs();
            if (pending is null)
            {
                await RestoreApplicationsAsync().ConfigureAwait(false);
                DefaultRenderRouting.RestoreResult result = await _routing.RestoreAsync().ConfigureAwait(false);
                bool wasUserAsked = _restoration is not null;
                if (result.Pending is not null || wasUserAsked)
                {
                    // The ownership has ended with at least one role possibly restored already, so processing cannot simply continue.
                    await EndProcessingAsync(result).ConfigureAwait(false);
                    return;
                }
            }

            TrackRestoration(pending);
            Publish(Status);
        }

        /// <summary>
        /// Remembers which default outputs are left to restore, starts or ends the watch for them, and recognizes the end of a recovery. The caller holds the lifecycle semaphore and
        /// publishes the status afterwards.
        /// </summary>
        /// <param name="restoration">What is left to do, or null.</param>
        private void TrackRestoration(PendingRestoration? restoration)
        {
            _restoration = restoration;
            if (restoration is null)
            {
                _restorationWatch?.Cancel();
                Volatile.Write(ref _restorationWatch, null);
            }
            else if (_restorationWatch is null && !_shutdown.IsCancellationRequested)
            {
                var watch = new EndpointWatch(_time);
                Volatile.Write(ref _restorationWatch, watch);
                _ = Task.Run(() => RestoreWhenPossibleAsync(watch));
            }

            SettleRecovery();
        }

        /// <summary>
        /// Checks after an attempt whether a recovery has ended that could not be completed before. Considers Windows and single applications together. It only records the
        /// end. Has no effect while processing owns an output. The caller holds the lifecycle semaphore.
        /// </summary>
        private void SettleRecovery()
        {
            if (_routing.IsOwned || _applications?.IsRedirecting == true) return;
            IReadOnlyList<ApplicationIdentity> waiting = _applications?.Waiting ?? [];
            _recovery.Settle(_restoration is not null || waiting.Count > 0, _routing.PendingRoles, waiting);
        }

        /// <summary>
        /// Tries to give the default outputs back after every device change until nothing is left to do or the watch is canceled. The lifecycle
        /// semaphore is held only during an attempt.
        /// </summary>
        /// <param name="watch">The watch that this task belongs to.</param>
        /// <returns>A task that completes when this watch has nothing left to do.</returns>
        /// <remarks>
        /// There is no time limit and no periodic check: while the device is missing, the task sleeps until a notification arrives. The first attempt
        /// covers a device that returned while the previous attempt was ending. Only a rejected request is repeated without a notification, a
        /// limited number of times, because a device can be listed before Windows accepts it.
        /// </remarks>
        private async Task RestoreWhenPossibleAsync(EndpointWatch watch)
        {
            int failures = 0;
            try
            {
                while (true)
                {
                    await watch.PauseAsync().ConfigureAwait(false);
                    await _lifecycle.WaitAsync(watch.Token).ConfigureAwait(false);
                    bool isRejected;
                    try
                    {
                        if (!ReferenceEquals(_restorationWatch, watch)) return;
                        await ReleaseRoutingAsync().ConfigureAwait(false);
                        if (_restoration is null) return;
                        isRejected = _restoration.IsFailed;
                    }
                    finally
                    {
                        _lifecycle.Release();
                    }

                    if (isRejected && ++failures < MaximumRestoreAttempts) continue;
                    await watch.WaitForChangeAsync().ConfigureAwait(false);
                    failures = 0;
                }
            }
            catch (OperationCanceledException) { } // Whoever canceled the watch is responsible for the outputs now.
        }

        /// <summary>
        /// Discovers the endpoints, starts a new session, and moves the default outputs to it. A failure at any step undoes the previous ones. The caller
        /// holds the lifecycle semaphore and does not own the default outputs.
        /// </summary>
        /// <param name="outputId">The selected output ID, or null.</param>
        /// <returns>
        /// The result. The caller publishes a failure. Success is already published, and so is an end that is no failure: the application shuts down, or the
        /// computer goes to sleep. In the last case the request is kept, and the user is asked after the sleep.
        /// </returns>
        private async Task<AttemptResult> ActivateAsync(string? outputId)
        {
            Publish(new(AudioProcessingState.Starting));
            AudioRouteSession? session = null;
            AudioOutputDevice? output = null;
            string virtualEndpointId;
            bool isPresent = false;
            try
            {
                AudioEndpointSnapshot endpoints = _endpointProvider.GetActiveEndpoints();
                isPresent = endpoints.FindOutput(outputId) is not null;
                output = endpoints.FindRouteTarget(outputId);
                _log.Write(LogEvents.ProcessingRequested, endpoints.FindOutput(outputId)?.Name);
                if (_output is not null && output is not null) _output = output;
                AudioProcessingFailure? problem = endpoints.VirtualEndpointProblem ?? (output is null ? AudioProcessingFailure.InvalidOutput : null);
                if (problem is not null) return new(isPresent, problem, endpoints.VirtualEndpointError);

                virtualEndpointId = endpoints.VirtualEndpointIds[0];
                ThrowIfSleepPending();
                _routing.Acquire();
                session = _sessionFactory.Create(virtualEndpointId, output!.Id);
                await session.StartAsync(_shutdown.Token, _sleep.CreateGuard(_enteredSleepCycle)).ConfigureAwait(false);
                await _routing.SwitchAsync(virtualEndpointId, _shutdown.Token).ConfigureAwait(false);
                // Last, because an application that is redirected earlier would be heard without processing on the default output of Windows.
                if (_applications is not null) await _applications.RedirectAsync(virtualEndpointId, _shutdown.Token).ConfigureAwait(false);
                ThrowIfSleepPending();
            }
            catch (Exception exception)
            {
                // Asked again, because the streams can also have failed because of the sleep.
                bool isSleep = output is not null && !_shutdown.IsCancellationRequested && IsSleepPending();
                await RestoreApplicationsAsync(isConsentKept: true).ConfigureAwait(false);
                // Without the ownership nothing was changed, and an earlier restoration can still be pending.
                if (_routing.IsOwned) TrackRestoration((await _routing.RestoreAsync().ConfigureAwait(false)).Pending);
                if (session is not null) await ReleaseAsync(session).ConfigureAwait(false);
                if (isSleep)
                {
                    _output = output;
                    await SuspendForSleepAsync().ConfigureAwait(false);
                    return new(isPresent);
                }

                if (exception is ApplicationConsentException) return new(isPresent, IsConsentRequired: true);
                if (exception is not OperationCanceledException || !_shutdown.IsCancellationRequested) return new(isPresent, Classify(exception), exception);
                Publish(new(AudioProcessingState.Off));
                return new(isPresent);
            }

            // The new activation has recorded the original outputs of an unfinished restoration and returns them when it ends.
            TrackRestoration(null);
            _virtualEndpointId = virtualEndpointId;
            Run(session, output);
            return new(isPresent);
        }

        /// <summary>
        /// Gives the applications their own outputs back. Must run before the default outputs are given back, because an application with the default output would be
        /// heard on the device of Windows in between. The caller holds the lifecycle semaphore.
        /// </summary>
        /// <param name="isConsentKept">Whether another attempt or the question after a sleep can use the consent of the user again.</param>
        /// <returns>A task that completes when every application was tried.</returns>
        private Task RestoreApplicationsAsync(bool isConsentKept = false) => _applications?.RestoreAsync(isConsentKept) ?? Task.CompletedTask;

        /// <summary>Checks whether the consent of the user covers the present situation. The caller holds the lifecycle semaphore.</summary>
        /// <param name="selection">The consent, or null when the user was not asked.</param>
        /// <param name="outputId">The output that processing will use.</param>
        /// <returns>Whether processing may go on.</returns>
        private bool IsConsentValid(ConfirmedApplicationSelection? selection, string? outputId)
        {
            try { return _applications?.Check(selection, outputId) ?? true; }
            catch (Exception exception)
            {
                // The endpoints cannot be read. The activation reads them again and reports the error.
                _log.Write(LogEvents.OperationFailed, exception, LogOperation.ConfirmedApplications);
                return true;
            }
        }

        /// <summary>Checks whether the computer is about to sleep, or has slept since the last <see cref="ApplySleepAsync"/>.</summary>
        /// <returns>Whether a decision to open a route is obsolete.</returns>
        private bool IsSleepPending()
        {
            _sleep.DetectSleep();
            (int cycle, bool isAsleep) = _sleep.Current;
            return isAsleep || cycle != _enteredSleepCycle;
        }

        /// <summary>
        /// Ends an attempt to open a route when a sleep has made it obsolete. The attempt began after <see cref="ApplySleepAsync"/>, so everything since then
        /// counts.
        /// </summary>
        /// <exception cref="AudioRouteInterruptedException">Thrown when the route must not be opened.</exception>
        private void ThrowIfSleepPending()
        {
            if (IsSleepPending()) throw new AudioRouteInterruptedException();
        }

        /// <summary>Makes a started session the current one, publishes it, and observes it. The caller holds the lifecycle semaphore.</summary>
        /// <param name="session">The running session.</param>
        /// <param name="output">Its output.</param>
        private void Run(AudioRouteSession session, AudioOutputDevice output)
        {
            (_session, _output) = (session, output);
            Volatile.Write(ref _outputWatch, null);
            Publish(new(AudioProcessingState.Running));
            _ = HandleFailureAsync(session);
        }

        /// <summary>Tells the UI which part of the route could not be opened.</summary>
        /// <param name="exception">The error of the attempt.</param>
        /// <returns>The failure to report.</returns>
        private static AudioProcessingFailure Classify(Exception exception) => exception switch
        {
            AudioRoutingException routing => routing.Failure,
            AudioRoutePlaybackException => AudioProcessingFailure.OutputFailed,
            _ => AudioProcessingFailure.StartFailed,
        };

        /// <summary>
        /// Opens a new route for processing that is already active but has no output. The default outputs already name the virtual endpoint, or
        /// were changed by the user, and stay unchanged unless requested. The caller holds the lifecycle semaphore and still owns the default outputs.
        /// </summary>
        /// <param name="outputId">The output to use, or null.</param>
        /// <param name="takesDefaultOutputs">Whether default outputs that no longer name the virtual endpoint are assigned to it again.</param>
        /// <param name="cancellationToken">Ends the attempt between its steps and before the route is published.</param>
        /// <returns>The result. After a failure, which includes the beginning of a sleep, no session exists and the caller decides what to publish.</returns>
        /// <remarks>
        /// The attempt checks everything an activation checks, because the device, its format and the use of the virtual device can have changed.
        /// Another virtual device that has become preferred meanwhile is ignored, because the default outputs do not name it. The only exception is the same
        /// device after a new installation: its former endpoint does not exist anymore, so its replacement continues the processing.
        /// </remarks>
        private async Task<AttemptResult> ReopenAsync(string? outputId, bool takesDefaultOutputs, CancellationToken cancellationToken)
        {
            AudioRouteSession? session = null;
            bool isPresent = false;
            try
            {
                AudioEndpointSnapshot endpoints = _endpointProvider.GetActiveEndpoints();
                isPresent = endpoints.FindOutput(outputId) is not null;
                if (takesDefaultOutputs) _log.Write(LogEvents.ProcessingRequested, endpoints.FindOutput(outputId)?.Name);
                if (endpoints.FindRouteTarget(outputId) is not AudioOutputDevice output) return new(isPresent, AudioProcessingFailure.InvalidOutput);
                // From here on this is the user's output, also if it cannot be opened: messages and the next attempt refer to it.
                _output = output;

                bool isOtherDevicePreferred = endpoints.VirtualEndpointIds.Count > 0 && !endpoints.VirtualEndpointIds.Contains(_virtualEndpointId, StringComparer.OrdinalIgnoreCase);
                bool isReplaced = endpoints is { VirtualEndpointProblem: null, VirtualEndpointIds: [string replacement] } && _defaultEndpoints.IsReplacement(replacement, _virtualEndpointId!);
                if (isReplaced)
                {
                    _virtualEndpointId = endpoints.VirtualEndpointIds[0];
                    _routing.AdoptVirtualEndpoint(_virtualEndpointId);
                }
                else if (!isOtherDevicePreferred && endpoints.VirtualEndpointProblem is AudioProcessingFailure problem) return new(isPresent, problem, endpoints.VirtualEndpointError);

                ThrowIfSleepPending();
                session = _sessionFactory.Create(_virtualEndpointId!, output.Id);
                await session.StartAsync(cancellationToken, _sleep.CreateGuard(_enteredSleepCycle)).ConfigureAwait(false);
                if (!takesDefaultOutputs) _log.Write(LogEvents.OutputReturned, output.Name);
                else
                {
                    await _routing.SwitchAsync(_virtualEndpointId!, cancellationToken).ConfigureAwait(false);
                    if (_applications is not null) await _applications.RedirectAsync(_virtualEndpointId!, cancellationToken).ConfigureAwait(false);
                }

                cancellationToken.ThrowIfCancellationRequested();
                ThrowIfSleepPending();
                Run(session, output);
                return new(isPresent);
            }
            catch (Exception exception)
            {
                if (session is not null) await ReleaseAsync(session).ConfigureAwait(false);
                return exception is ApplicationConsentException ? new(isPresent, IsConsentRequired: true) : new(isPresent, Classify(exception), exception);
            }
        }

        /// <summary>Replaces the lost output, or a route that was reconnected meanwhile, by the output the user selected. The caller holds the lifecycle semaphore.</summary>
        /// <param name="outputId">The selected output ID, or null. The consent for it was checked.</param>
        /// <returns>A task that completes when the outcome was published. Its result is false when an application changed meanwhile, so the user has to be asked again.</returns>
        private async Task<bool> ContinueOnSelectedOutputAsync(string? outputId)
        {
            int sleepCycle = Status.SleepCycle;
            Volatile.Write(ref _outputWatch, null);
            _lastReconnection = null;
            Publish(new(AudioProcessingState.Starting));
            if (_session is AudioRouteSession reconnected)
            {
                _session = null;
                await ReleaseAsync(reconnected).ConfigureAwait(false);
            }

            // Before the new output plays, so an application that the user left out is not heard there.
            if (_applications is not null) await _applications.RestoreUnselectedAsync().ConfigureAwait(false);
            // After a sleep the default outputs can already have been given back. Taking them again is a complete activation.
            AttemptResult result = _routing.IsOwned ? await ReopenAsync(outputId, takesDefaultOutputs: true, _shutdown.Token).ConfigureAwait(false) : await ActivateAsync(outputId).ConfigureAwait(false);
            // A stop or shutdown that was requested meanwhile publishes the final state itself.
            if (!result.IsConsentRequired && result.Failure is null || IsEnding) return true;
            await SuspendWithoutWaitAsync(result, sleepCycle).ConfigureAwait(false);
            return !result.IsConsentRequired;
        }

        /// <summary>
        /// Keeps processing suspended after an unsuccessful request of the user, which has ended the wait for the lost output. The caller holds the lifecycle
        /// semaphore.
        /// </summary>
        /// <param name="result">The result of the attempt.</param>
        /// <param name="sleepCycle">The sleep that interrupted processing, or zero.</param>
        /// <returns>A task that completes when the state was published.</returns>
        private Task SuspendWithoutWaitAsync(AttemptResult result, int sleepCycle)
        {
            if (IsSleepPending()) return SuspendForSleepAsync();
            Volatile.Write(ref _outputWatch, null);
            Publish(new(AudioProcessingState.Suspended, result.Failure, result.Error, _output, SleepCycle: sleepCycle));
            return Task.CompletedTask;
        }

        /// <summary>
        /// Opens a new route after the user confirmed it. Errors that can be temporary after a sleep are tried again a few times. The caller holds the
        /// lifecycle semaphore and has checked that the question is open.
        /// </summary>
        /// <param name="sleepCycle">The cycle of the question. It stays the same after a failure, because the user can answer it again.</param>
        /// <returns>A task that completes when the outcome was published. Its result is false when an application changed meanwhile, so the user has to be asked again.</returns>
        private async Task<bool> ContinueAfterSleepAsync(int sleepCycle)
        {
            AudioOutputDevice output = _output!;
            AttemptResult result = await ActivateAsync(output.Id).ConfigureAwait(false);
            for (int attempts = 1; attempts < MaximumResumeAttempts && !IsEnding && result.Failure is AudioProcessingFailure.OutputFailed or AudioProcessingFailure.StartFailed; attempts++)
            {
                await Task.Delay(EndpointWatch.RetryInterval, _time).ConfigureAwait(false);
                result = await ActivateAsync(output.Id).ConfigureAwait(false);
            }

            if (result.Failure is not null || result.IsConsentRequired) Publish(new(AudioProcessingState.AwaitingConfirmation, result.Failure, result.Error, _output, SleepCycle: sleepCycle));
            return !result.IsConsentRequired;
        }

        /// <summary>Checks whether a question after a sleep still waits for its answer. The caller holds the lifecycle semaphore.</summary>
        /// <param name="sleepCycle">The cycle of the question.</param>
        /// <returns>Whether an answer has an effect.</returns>
        private bool IsQuestionOpen(int sleepCycle) => Status is { State: AudioProcessingState.AwaitingConfirmation } status && status.SleepCycle == sleepCycle;

        /// <summary>
        /// Reacts to a power notification. Runs on a system thread that delays the sleep, so it only counts the cycle, which also silences the route, and
        /// schedules the rest. It does not rely on the rest being done before the computer sleeps.
        /// </summary>
        /// <param name="change">The reported change.</param>
        private void OnPowerChanged(SystemPowerEvent change)
        {
            if (change == SystemPowerEvent.Suspending) _sleep.OnSuspending();
            else _sleep.OnResumed();
            // Also after a repeated notification, which then finds nothing left to do.
            _ = Task.Run(HandlePowerChangeAsync);
        }

        /// <summary>Applies a reported sleep or resume.</summary>
        /// <returns>A task that completes when the change was handled.</returns>
        private async Task HandlePowerChangeAsync()
        {
            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                await ApplySleepAsync().ConfigureAwait(false);
            }
            finally
            {
                _lifecycle.Release();
            }
        }

        /// <summary>
        /// Brings processing in line with the current sleep cycle, also when no notification has announced it. Handles the beginning and the end of every cycle
        /// once and does nothing otherwise. The caller holds the lifecycle semaphore and must check its own conditions again afterwards.
        /// </summary>
        /// <returns>A task that completes when the route of the time before the sleep is released.</returns>
        private async Task ApplySleepAsync()
        {
            while (!_shutdown.IsCancellationRequested)
            {
                _sleep.DetectSleep();
                (int cycle, bool isAsleep) = _sleep.Current;
                if (cycle != _enteredSleepCycle)
                {
                    _enteredSleepCycle = cycle;
                    if (isAsleep) _ = Task.Run(() => AssumeResumedAsync(cycle));
                    await EnterSleepAsync(cycle).ConfigureAwait(false);
                    // The computer can have slept during the release, so the state is read again.
                }
                else if (!isAsleep && cycle != _leftSleepCycle)
                {
                    _leftSleepCycle = cycle;
                    LeaveSleep();
                }
                else return;
            }
        }

        /// <summary>
        /// Ends the route or the wait of the time before the sleep and keeps the default outputs as they are, so no other device plays in the meantime. Processing
        /// that is off stays off. Processing that already waits for a decision about a missing output keeps waiting. The caller holds the lifecycle semaphore.
        /// </summary>
        /// <param name="cycle">The cycle that begins.</param>
        /// <returns>A task that completes when the devices are released.</returns>
        private async Task EnterSleepAsync(int cycle)
        {
            if (_output is null || Status.State == AudioProcessingState.Suspended || Status is { State: AudioProcessingState.SleepSuspended } status && status.SleepCycle == cycle) return;
            AudioRouteSession? session = _session;
            _session = null;
            PublishSleepSuspended();
            if (session is not null) await ReleaseAsync(session).ConfigureAwait(false);
        }

        /// <summary>
        /// Keeps the request for processing after a sleep has ended an attempt to open a route, and continues with that sleep. The caller holds the lifecycle
        /// semaphore, has set the output, and has released the attempt.
        /// </summary>
        /// <returns>A task that completes when the sleep was handled as far as possible now.</returns>
        private Task SuspendForSleepAsync()
        {
            PublishSleepSuspended();
            // The attempt can have been the first to notice the sleep, so nobody else would continue afterwards.
            return ApplySleepAsync();
        }

        /// <summary>
        /// Announces that processing is suspended by the current sleep and ends every wait for the output. The caller holds the lifecycle semaphore and has set
        /// the output.
        /// </summary>
        private void PublishSleepSuspended()
        {
            Volatile.Read(ref _outputWatch)?.Cancel();
            Volatile.Write(ref _outputWatch, null);
            _lastReconnection = null;
            Publish(new(AudioProcessingState.SleepSuspended, Output: _output, SleepCycle: _sleep.Current.Cycle));
        }

        /// <summary>Ends a sleep whose resume is never reported. A single timer, so nothing is polled.</summary>
        /// <param name="cycle">The announced cycle.</param>
        /// <returns>A task that completes when the cycle has ended.</returns>
        private async Task AssumeResumedAsync(int cycle)
        {
            try { await Task.Delay(MissingResumeDelay, _time, _shutdown.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            if (_sleep.AssumeResumed(cycle)) await HandlePowerChangeAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Continues after a sleep: checks missing devices again and begins to look for the output of interrupted processing. The caller holds the lifecycle
        /// semaphore.
        /// </summary>
        private void LeaveSleep()
        {
            TimeSpan slept = _sleep.LastSleep;
            if (slept == TimeSpan.Zero) _log.Write(LogEvents.SleepDidNotHappen);
            else _log.Write(LogEvents.SleepEnded, Math.Round(slept.TotalSeconds));
            // Device changes during the sleep may not have been reported.
            Volatile.Read(ref _restorationWatch)?.Signal();
            Volatile.Read(ref _outputWatch)?.Signal();
            if (Status.State != AudioProcessingState.SleepSuspended) return;
            var watch = new OutputReconnection(_output!, _time.GetTimestamp(), _time);
            Volatile.Write(ref _outputWatch, watch);
            _ = Task.Run(() => AwaitOutputAfterSleepAsync(watch));
        }

        /// <summary>
        /// Looks for the output after a sleep, then gives the default outputs back and asks the user whether processing should continue. It never opens a route.
        /// </summary>
        /// <param name="watch">The new waiting period. After it a watch without a limit takes its place.</param>
        /// <returns>A task that completes when the question is open or somebody else is responsible for the output.</returns>
        /// <remarks>
        /// The default outputs return only together with the output: an original output that is another device would otherwise play the sound that the user
        /// expects on the missing one. After the waiting period the user can select another output, and the return of the missing one still leads to the
        /// question. While the application is asked to close, that request gives the default outputs back instead.
        /// </remarks>
        private async Task AwaitOutputAfterSleepAsync(EndpointWatch watch)
        {
            int checks = 0, checkedCycle = 0;
            try
            {
                while (true)
                {
                    await watch.PauseAsync().ConfigureAwait(false);
                    await _lifecycle.WaitAsync(watch.Token).ConfigureAwait(false);
                    bool isAvailable;
                    try
                    {
                        await ApplySleepAsync().ConfigureAwait(false);
                        if (!ReferenceEquals(_outputWatch, watch) || IsEnding) return;
                        // A list from before a further sleep says nothing about the time after it.
                        if (checkedCycle != _leftSleepCycle) (checks, checkedCycle) = (0, _leftSleepCycle);
                        isAvailable = !Volatile.Read(ref _isExitRequested) && !_sleep.Current.IsAsleep && IsOutputAvailable();
                        checks = isAvailable ? checks + 1 : 0;
                        if (checks >= RequiredOutputChecks)
                        {
                            await AskAsync().ConfigureAwait(false);
                            return;
                        }

                        if (watch is OutputReconnection { Remaining.Ticks: 0 })
                        {
                            Volatile.Write(ref _outputWatch, watch = new(_time));
                            watch.Signal(); // A change that was reported to the previous watch during this check must not be lost.
                        }

                        AudioProcessingState waiting = watch is OutputReconnection ? AudioProcessingState.WaitingAfterSleep : AudioProcessingState.Suspended;
                        if (!isAvailable && Status.State != waiting) Publish(new(waiting, Output: _output, SleepCycle: _enteredSleepCycle));
                    }
                    finally
                    {
                        _lifecycle.Release();
                    }

                    if (!isAvailable) await watch.WaitForChangeAsync().ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { } // Whoever canceled the wait publishes the next state.
        }

        /// <summary>
        /// Checks whether the output of interrupted processing is active, physical, and answers audio queries. A failing query counts as unavailable, because
        /// the audio services can need some time after a sleep.
        /// </summary>
        /// <returns>Whether the output can be offered to the user.</returns>
        private bool IsOutputAvailable()
        {
            try { return _endpointProvider.GetActiveEndpoints().FindRouteTarget(_output!.Id) is not null; }
            catch (Exception exception)
            {
                _log.Write(LogEvents.DevicesUnreadable, exception, LogOperation.OutputAfterSleep);
                return false;
            }
        }

        /// <summary>
        /// Gives the default outputs back and waits for the decision of the user. Outputs that cannot be given back now are watched as after a normal stop. The
        /// caller holds the lifecycle semaphore.
        /// </summary>
        /// <returns>A task that completes when the question was published.</returns>
        private async Task AskAsync()
        {
            await RestoreApplicationsAsync(isConsentKept: true).ConfigureAwait(false);
            DefaultRenderRouting.RestoreResult result = await GiveRoutingBackAsync().ConfigureAwait(false);
            Volatile.Write(ref _outputWatch, null);
            _virtualEndpointId = null;
            TrackRestoration(result.Pending);
            Publish(new(AudioProcessingState.AwaitingConfirmation, result.Problem?.Failure, result.Problem, _output, SleepCycle: _enteredSleepCycle));
        }

        /// <summary>
        /// Ends the current session because its output is gone, keeps the default outputs on the silent virtual endpoint, and starts waiting for the
        /// output. The caller holds the lifecycle semaphore.
        /// </summary>
        /// <param name="session">The session whose output is gone.</param>
        /// <returns>A task that completes when the devices are released.</returns>
        private async Task SuspendAsync(AudioRouteSession session)
        {
            long now = _time.GetTimestamp();
            long startedAt = _lastReconnection is { } last && _time.GetElapsedTime(last.ReconnectedAt, now) < StableRunTime ? last.PeriodStartedAt : now;
            var reconnection = new OutputReconnection(_output!, startedAt, _time);
            (_session, _lastReconnection) = (null, null);
            Volatile.Write(ref _outputWatch, reconnection);
            _log.Write(LogEvents.OutputLost, session.Fault, _output!.Name);
            // Published first, because releasing a device that is gone can take a moment.
            Publish(new(AudioProcessingState.Reconnecting, Output: _output));
            await ReleaseAsync(session).ConfigureAwait(false);
            _ = Task.Run(() => ReconnectAsync(reconnection));
        }

        /// <summary>
        /// Looks for the lost output until it plays again, the waiting period ends, or the wait is canceled. The lifecycle semaphore is held only
        /// during an attempt, so the user can act at any time.
        /// </summary>
        /// <param name="reconnection">The waiting period.</param>
        /// <returns>A task that completes when this waiting period has nothing left to do.</returns>
        /// <remarks>
        /// While the output is absent, the loop sleeps until a notification arrives. While it is present but does not accept the route, the loop
        /// tries again after <see cref="OutputReconnection.RetryInterval"/>. An output that is present exactly when the period ends gets one last
        /// attempt, and an attempt that began in time may finish. While the application is asked to close, the time goes on without attempts.
        /// </remarks>
        private async Task ReconnectAsync(OutputReconnection reconnection)
        {
            try
            {
                while (true)
                {
                    await reconnection.PauseAsync().ConfigureAwait(false);
                    await _lifecycle.WaitAsync(reconnection.Token).ConfigureAwait(false);
                    AttemptResult result;
                    try
                    {
                        await ApplySleepAsync().ConfigureAwait(false);
                        if (!ReferenceEquals(_outputWatch, reconnection) || IsEnding) return;
                        bool isLastAttempt = reconnection.Remaining == TimeSpan.Zero;
                        result = Volatile.Read(ref _isExitRequested)
                            ? new(IsOutputPresent: false, AudioProcessingFailure.InvalidOutput)
                            : await ReopenAsync(reconnection.Output.Id, takesDefaultOutputs: false, reconnection.Token).ConfigureAwait(false);
                        if (result.Failure is null)
                        {
                            _lastReconnection = (reconnection.StartedAt, _time.GetTimestamp());
                            return;
                        }

                        reconnection.Token.ThrowIfCancellationRequested();
                        await ApplySleepAsync().ConfigureAwait(false);
                        if (!ReferenceEquals(_outputWatch, reconnection)) return;
                        if (isLastAttempt)
                        {
                            Volatile.Write(ref _outputWatch, null);
                            // An output that is missing or not usable yet has no error of its own: it did not return in time.
                            bool isTimeout = result.Failure == AudioProcessingFailure.InvalidOutput;
                            Publish(new(AudioProcessingState.Suspended, isTimeout ? null : result.Failure, result.Error, reconnection.Output));
                            return;
                        }
                    }
                    finally
                    {
                        _lifecycle.Release();
                    }

                    if (!result.IsOutputPresent) await reconnection.WaitForChangeAsync().ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { } // Whoever canceled the wait publishes the next state.
        }

        /// <summary>Passes an endpoint change on. Runs on a system notification thread, so it only signals and schedules.</summary>
        private void OnEndpointsChanged()
        {
            Volatile.Read(ref _outputWatch)?.Signal();
            Volatile.Read(ref _restorationWatch)?.Signal();
            _applications?.OnEndpointsChanged();
            if (Status.State is AudioProcessingState.Starting or AudioProcessingState.Running && Interlocked.Exchange(ref _isOutputCheckScheduled, 1) == 0) _ = Task.Run(SuspendIfOutputIsGoneAsync);
        }

        /// <summary>
        /// Suspends processing when the output is no longer active although its stream reported no error. Disabling a device in the Windows sound
        /// settings does not necessarily end its streams.
        /// </summary>
        /// <returns>A task that completes when the check ends.</returns>
        private async Task SuspendIfOutputIsGoneAsync()
        {
            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                // Reset before the query, so a later change causes another check.
                Volatile.Write(ref _isOutputCheckScheduled, 0);
                await ApplySleepAsync().ConfigureAwait(false);
                if (_session is AudioRouteSession session && !IsEnding && IsOutputGone()) await SuspendAsync(session).ConfigureAwait(false);
            }
            finally
            {
                _lifecycle.Release();
            }
        }

        /// <summary>Checks whether the output of the current activation is no longer an active endpoint.</summary>
        /// <returns>Whether it is certainly gone; false when the system cannot be queried.</returns>
        private bool IsOutputGone()
        {
            try { return !_defaultEndpoints.IsActive(_output!.Id); }
            catch (Exception) { return false; }
        }

        /// <summary>Releases a session that failed or lost its output. The first error is the one that matters, so a further release error is not reported.</summary>
        /// <param name="session">The session to release.</param>
        /// <returns>A task that completes when the release attempt ends.</returns>
        private static async Task ReleaseAsync(AudioRouteSession session)
        {
            try { await session.DisposeAsync().ConfigureAwait(false); }
            catch (Exception) { }
            // Reading the exception marks the faulted completion task as observed.
            _ = session.Completion.Exception;
        }

        /// <summary>
        /// Restores the default outputs, disposes the current session if there is one, and publishes why processing is off. The caller holds the
        /// lifecycle semaphore.
        /// </summary>
        /// <returns>A task that completes when the devices are released.</returns>
        private async Task DeactivateAsync()
        {
            Volatile.Read(ref _outputWatch)?.Cancel();
            // After a sleep there can be nothing to stop: the route is gone and the outputs were given back.
            if (_session is not null || _routing.IsOwned) Publish(new(AudioProcessingState.Stopping));
            await RestoreApplicationsAsync().ConfigureAwait(false);
            await EndProcessingAsync(await GiveRoutingBackAsync().ConfigureAwait(false)).ConfigureAwait(false);
        }

        /// <summary>
        /// Disposes the current session if there is one, forgets the activation, and publishes the final state. Outputs that could not be given back
        /// are watched from here on. The caller holds the lifecycle semaphore and has already given up the default outputs.
        /// </summary>
        /// <param name="routing">What the restoration left to do.</param>
        /// <returns>A task that completes when the devices are released.</returns>
        private async Task EndProcessingAsync(DefaultRenderRouting.RestoreResult routing)
        {
            AudioRouteSession? session = _session;
            Volatile.Read(ref _outputWatch)?.Cancel();
            Volatile.Write(ref _outputWatch, null);
            Exception? stopError = null;
            try { if (session is not null) await session.DisposeAsync().ConfigureAwait(false); }
            catch (Exception exception) { stopError = exception; }

            (_session, _output, _virtualEndpointId, _lastReconnection) = (null, null, null, null);
            TrackRestoration(routing.Pending);
            // A stream failure explains more than the stop errors it usually causes, also when the user stopped at the same moment.
            // A route that a sleep has ended at that moment did not fail.
            if (session?.Fault is Exception fault and not AudioRouteInterruptedException) Publish(new(AudioProcessingState.Off, AudioProcessingFailure.RouteFailed, fault));
            else if (stopError is not null) Publish(new(AudioProcessingState.Off, AudioProcessingFailure.StopFailed, stopError));
            else Publish(new(AudioProcessingState.Off, routing.Problem?.Failure, routing.Problem));
        }

        /// <summary>
        /// Waits until a running session ends. If it ended by itself, processing is suspended when the output was the cause, and turned off
        /// after every other failure.
        /// </summary>
        /// <param name="session">The session to observe.</param>
        /// <returns>A task that completes when the session was released here or by another operation.</returns>
        /// <remarks>
        /// A playback error counts as a lost output even if the device is still listed: the notification can arrive later than the error, and a
        /// reconfigured device only needs a new stream. Waiting for the virtual endpoint or repeating a processing error would not help.
        /// </remarks>
        private async Task HandleFailureAsync(AudioRouteSession session)
        {
            try { await session.Completion.ConfigureAwait(false); }
            catch (Exception) { } // The failure is read from the session.

            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                // A stream often fails because of a sleep, before anything else has reported it. That is no lost output.
                await ApplySleepAsync().ConfigureAwait(false);
                // After a normal stop the session was already released, and a newer session may be the current one. A stop or shutdown that is
                // waiting for the semaphore releases the failed session itself, without announcing a lost output first.
                if (!ReferenceEquals(_session, session) || IsEnding) return;
                if (session.Fault is AudioRoutePlaybackException || IsOutputGone()) await SuspendAsync(session).ConfigureAwait(false);
                else await DeactivateAsync().ConfigureAwait(false);
            }
            finally
            {
                _lifecycle.Release();
            }
        }

        /// <summary>Completes a new status with the pending restoration, stores it, and notifies the observer.</summary>
        /// <param name="status">The new status.</param>
        private void Publish(AudioProcessingStatus status)
        {
            status = status with { Restoration = _restoration };
            Volatile.Write(ref _status, status);
            Log(status);
            StatusChanged?.Invoke();
        }

        /// <summary>Records what a new status means, with the technical details that the user interface leaves out.</summary>
        /// <param name="status">The published status.</param>
        private void Log(AudioProcessingStatus status)
        {
            AudioProcessingStatus? last = _loggedStatus;
            _loggedStatus = status;
            if (last is null || (last.State, last.Failure, last.Error, last.SleepCycle) != (status.State, status.Failure, status.Error, status.SleepCycle)) LogState(status, last?.State ?? AudioProcessingState.Off);
            if (status.Restoration is not PendingRestoration waiting || last?.Restoration is PendingRestoration known && known.IsFailed == waiting.IsFailed && known.OutputNames.SequenceEqual(waiting.OutputNames)) return;
            _log.Write(waiting.IsFailed ? LogEvents.DefaultOutputsRejected : LogEvents.DefaultOutputsWaiting, waiting.Error, string.Join(", ", waiting.OutputNames));
        }

        /// <summary>Records a changed state or failure. Transitions that only announce the next state are left out.</summary>
        /// <param name="status">The new status.</param>
        /// <param name="before">The state before. It tells whether a failure belongs to an attempt to start or to something else.</param>
        private void LogState(AudioProcessingStatus status, AudioProcessingState before)
        {
            bool isStart = before == AudioProcessingState.Starting;
            switch (status.State)
            {
                case AudioProcessingState.Running:
                    _log.Write(LogEvents.ProcessingStarted, _output?.Name, AudioStreamFormat.RouteFormat.SampleRate, AudioStreamFormat.RouteFormat.Channels);
                    break;
                case AudioProcessingState.Reconnecting or AudioProcessingState.SleepSuspended or AudioProcessingState.WaitingAfterSleep:
                    _log.Write(LogEvents.ProcessingSuspended, status.State);
                    break;
                case AudioProcessingState.Suspended when status.Failure is not null:
                    _log.Write(LogEvents.ProcessingContinueFailed, status.Error, status.Failure);
                    break;
                case AudioProcessingState.Suspended:
                    _log.Write(LogEvents.OutputTimedOut, status.Output?.Name);
                    break;
                case AudioProcessingState.AwaitingConfirmation when isStart && status.Failure is not null:
                    _log.Write(LogEvents.ProcessingContinueFailed, status.Error, status.Failure);
                    break;
                case AudioProcessingState.AwaitingConfirmation:
                    LogRoutingProblem(status);
                    _log.Write(LogEvents.ResumeQuestion, status.Output?.Name);
                    break;
                case AudioProcessingState.Off:
                    if (isStart && status.Failure is not null) _log.Write(LogEvents.ProcessingStartFailed, status.Error, status.Failure);
                    else if (!LogRoutingProblem(status) && status.Failure is not null) _log.Write(LogEvents.ProcessingFailed, status.Error, status.Failure);
                    if (!isStart && before != AudioProcessingState.Off || isStart && status.Failure is null) _log.Write(LogEvents.ProcessingStopped);
                    break;
            }
        }

        /// <summary>Records a problem with the default outputs that is no failure of the processing itself.</summary>
        /// <param name="status">The new status.</param>
        /// <returns>Whether there was such a problem.</returns>
        private bool LogRoutingProblem(AudioProcessingStatus status)
        {
            if (status.Failure == AudioProcessingFailure.VirtualStillDefault) _log.Write(LogEvents.VirtualDeviceWasDefault);
            else if (status.Failure == AudioProcessingFailure.RecoveryStateInvalid) _log.Write(LogEvents.RecoveryFailed, status.Error, status.Failure);
            else return false;
            return true;
        }

        /// <summary>The outcome of an attempt to open a route.</summary>
        /// <param name="IsOutputPresent">Whether the requested output was an active endpoint, so another attempt can succeed without a device change.</param>
        /// <param name="Failure">Why no route runs, or null after a success and after an end that is no failure.</param>
        /// <param name="Error">The exception behind the failure, when one exists.</param>
        /// <param name="IsConsentRequired">Whether no route runs because a confirmed application has changed. Everything was undone, and nothing failed.</param>
        private readonly record struct AttemptResult(bool IsOutputPresent, AudioProcessingFailure? Failure = null, Exception? Error = null, bool IsConsentRequired = false);

        /// <summary>Ends the block of <see cref="TryBlockAsync"/>.</summary>
        /// <param name="controller">The blocked controller.</param>
        private sealed class MaintenanceBlock(AudioProcessingController controller) : IDisposable
        {
            private int _isDisposed;

            /// <inheritdoc />
            public void Dispose() { if (Interlocked.Exchange(ref _isDisposed, 1) == 0) Volatile.Write(ref controller._isBlocked, false); }
        }
    }
}
