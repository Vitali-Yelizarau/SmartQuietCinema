using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;

namespace SmartQuietCinema.Core.Routing
{
    /// <summary>
    /// The parts of the operating system that the routing of single applications needs. Without them processing works as before and never looks at an application.
    /// </summary>
    /// <param name="Applications">Finds applications and changes their outputs.</param>
    /// <param name="RecoveryStore">Keeps the original outputs of applications. It must not be the store of the default outputs.</param>
    /// <param name="Sessions">Reports applications that begin to use audio.</param>
    /// <param name="Fullscreen">Tells whether a notification should wait.</param>
    public sealed record ApplicationRoutingPorts(IAudioApplicationSource Applications, IRoutingRecoveryStore RecoveryStore, IAudioSessionMonitor Sessions, IFullscreenState Fullscreen);

    /// <summary>Everything that the user has to know before processing starts or changes its output. Reading it changes nothing.</summary>
    /// <param name="Output">The output on which processing will play.</param>
    /// <param name="OrdinaryOutputIds">
    /// The outputs on which Windows plays without processing: one normally, two when the playback roles differ, and none when they are not known, for example because
    /// Windows uses the virtual device already.
    /// </param>
    /// <param name="Applications">The applications that bypass processing, and those that are redirected now, each with its own outputs.</param>
    /// <param name="Processed">The applications that are redirected now and would stay on the same device.</param>
    /// <param name="OutputNames">The names of all outputs mentioned here, as far as the system knows them.</param>
    /// <param name="Previous">The last choice that the user made in the dialog in this run of the application, or null.</param>
    public sealed record ApplicationSurvey(AudioOutputDevice Output, IReadOnlyList<string> OrdinaryOutputIds, ApplicationRouteSurvey Applications, IReadOnlyCollection<ApplicationIdentity> Processed, IReadOnlyDictionary<string, string> OutputNames, ConfirmedApplicationSelection? Previous)
    {
        /// <summary>Gets whether every application with the default output would be heard on another device than usual.</summary>
        public bool IsOtherDevice => ApplicationRouteRules.IsOtherDevice(OrdinaryOutputIds, Output.Id);

        /// <summary>Gets whether an application with its own output needs a decision of the user.</summary>
        public bool HasApplications => Applications.Routes.Count > 0;

        /// <summary>Gets whether the user has to be asked before an activation. The move of the default output to another device is explained only once per run.</summary>
        public bool IsQuestionRequired => HasApplications || (IsOtherDevice && Previous?.IsSameDestination(Output.Id, OrdinaryOutputIds) != true);

        /// <summary>Creates the choice for the dialog with everything preselected that the rules allow. Without a dialog its consent is the answer to an empty question.</summary>
        /// <returns>The choice.</returns>
        public ApplicationRouteSelection CreateSelection() => new(Applications.Routes, Output, OrdinaryOutputIds, Previous, Processed);
    }

    /// <summary>What the user interface has to show about single applications, independent of the state of processing.</summary>
    /// <param name="New">Applications that began to bypass processing while it is active. The user can review them.</param>
    /// <param name="Failed">The names of selected applications that could not be redirected. They keep their own output and are not processed.</param>
    /// <param name="Pending">Applications that still wait for their original output.</param>
    /// <param name="HasLostRecovery">Whether stored recovery information was damaged, so the user should check the outputs of the applications in Windows.</param>
    public sealed record ApplicationProcessingStatus(IReadOnlyList<ApplicationRoute> New, IReadOnlyList<string> Failed, IReadOnlyList<PendingApplicationRestoration> Pending, bool HasLostRecovery)
    {
        /// <summary>Nothing to show.</summary>
        public static readonly ApplicationProcessingStatus Empty = new([], [], [], HasLostRecovery: false);
    }

    /// <summary>A selected application is not the one anymore that the user confirmed. The activation must be undone and the user asked again.</summary>
    internal sealed class ApplicationConsentException() : Exception("The confirmed applications changed.");

    /// <summary>
    /// Connects the routing of single applications with the life cycle of processing: finds the applications, applies the confirmed selection, gives the outputs
    /// back, continues unfinished restorations, and notices applications that appear later.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="AudioProcessingController"/> owns the only instance and decides when something happens. The order is fixed: applications are redirected after the
    /// default outputs name the virtual endpoint, and restored before they are given back. Windows offers no common step for several applications and roles, so a
    /// short time remains in which some are redirected already and others are not. Until then each of them is heard on its own output, never on a third one.
    /// </para>
    /// <para>
    /// Nothing here can end or prevent processing by an error of the system. The exception is intended: when a confirmed application has changed, the activation is
    /// undone and the user is asked again.
    /// </para>
    /// <para>
    /// Nothing is polled. New audio sessions and device changes wake one background task, which exists only while processing is active or a restoration waits. It is
    /// gone with the application. Members marked as internal must be called while the lifecycle semaphore is held.
    /// </para>
    /// </remarks>
    public sealed class ApplicationProcessing : IDisposable
    {
        /// <summary>
        /// The pauses before an application that does not answer yet is asked again for the dialog. The user waits for it, so they are short. An application that
        /// answers later is found while processing is active.
        /// </summary>
        private static readonly TimeSpan[] SurveyRetryDelays = [TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(500)];

        /// <summary>How often a waiting notification looks whether the screen is free again. Windows reports no such change.</summary>
        internal static readonly TimeSpan FullscreenInterval = TimeSpan.FromSeconds(5);

        private readonly ApplicationRoutingPorts _ports;
        private readonly IAudioOutputDeviceProvider _endpointProvider;
        private readonly IDefaultRenderEndpoints _defaultEndpoints;
        private readonly Func<IReadOnlyList<string>?> _getOriginalOutputs;
        private readonly SemaphoreSlim _lifecycle;
        private readonly TimeProvider _time;
        private readonly IDiagnosticLog _log;
        private readonly Action _settleRecovery;
        private readonly ApplicationRouting _routing;
        private readonly DeferredApplicationRecovery _recovery;
        private readonly ApplicationNotices _notices = new();
        private ApplicationProcessingStatus _status = ApplicationProcessingStatus.Empty;
        // The background task of the present phase. Written while holding _lifecycle; read without it to signal.
        private EndpointWatch? _watch;
        // Counts device changes, after which the registration for new sessions has to be repeated.
        private int _endpointVersion;

        // Guarded by _lifecycle. The virtual endpoint is set while processing owns the default outputs, also while it waits for a lost output or sleeps.
        private string? _virtualEndpointId;
        private ConfirmedApplicationSelection? _consent;
        private ConfirmedApplicationSelection? _previous;
        private IReadOnlyList<ApplicationRoute> _confirmed = [];
        private IReadOnlyList<string> _failed = [];
        private bool _isLossAcknowledged;
        private bool _isDisposed;

        /// <summary>Creates the connection. It looks at no application yet.</summary>
        /// <param name="ports">The parts of the system.</param>
        /// <param name="endpointProvider">Supplies the active endpoints.</param>
        /// <param name="defaultEndpoints">Reads the default outputs, the state and the names of endpoints. Nothing is changed through it here.</param>
        /// <param name="getOriginalOutputs">Supplies the default outputs that processing has replaced, or null while it owns none. Called with the semaphore.</param>
        /// <param name="lifecycle">The lifecycle semaphore of the controller.</param>
        /// <param name="time">The clock.</param>
        /// <param name="log">Receives the changes of selected applications. New applications are only counted, because the user did not select them.</param>
        /// <param name="recovery">Learns how the restoration of every application ended.</param>
        /// <param name="settleRecovery">Called with the semaphore after an attempt outside the operations of the controller, so it can recognize the end of a recovery.</param>
        internal ApplicationProcessing(ApplicationRoutingPorts ports, IAudioOutputDeviceProvider endpointProvider, IDefaultRenderEndpoints defaultEndpoints, Func<IReadOnlyList<string>?> getOriginalOutputs, SemaphoreSlim lifecycle, TimeProvider time, IDiagnosticLog log, RecoveryOperation recovery, Action settleRecovery)
        {
            (_ports, _endpointProvider, _defaultEndpoints, _getOriginalOutputs, _lifecycle, _time, _log, _settleRecovery) = (ports, endpointProvider, defaultEndpoints, getOriginalOutputs, lifecycle, time, log, settleRecovery);
            _routing = new(ports.Applications, defaultEndpoints, ports.RecoveryStore, log, recovery);
            _recovery = new(_routing, lifecycle, () => _virtualEndpointId is null && !_isDisposed, time);
        }

        /// <summary>Occurs after <see cref="Status"/> changed, on a thread-pool thread. Handlers must return quickly and must not wait for an operation.</summary>
        public event Action? Changed;

        /// <summary>Gets what the user interface has to show.</summary>
        public ApplicationProcessingStatus Status => Volatile.Read(ref _status);

        /// <summary>Gets how many applications were switched back to an output of their own so far.</summary>
        internal int RestoredCount => _routing.RestoredCount;

        /// <summary>Gets the applications that still wait for their own output. In contrast to <see cref="Status"/> also current before it is published.</summary>
        internal IReadOnlyList<ApplicationIdentity> Waiting => [.. _routing.Pending.Select(pending => pending.Application)];

        /// <summary>Gets whether applications can be redirected now, so their present outputs are no result of a restoration.</summary>
        internal bool IsRedirecting => _virtualEndpointId is not null;

        /// <summary>Gets the consent of the present activation, which can be used again after a sleep. Null when the user was not asked.</summary>
        internal ConfirmedApplicationSelection? Consent => _consent;

        /// <summary>Gets the own outputs of the applications that are redirected now. They are heard there again when processing ends.</summary>
        internal IReadOnlyList<string> RedirectedOutputs => [.. _routing.Redirected.SelectMany(route => new[] { route.ConsoleEndpointId, route.MultimediaEndpointId }).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];

        /// <summary>
        /// Looks at the running applications before the user enables processing, selects another output for it, or reviews new applications. Changes nothing.
        /// </summary>
        /// <param name="outputId">The output on which processing will play.</param>
        /// <param name="cancellationToken">Ends the look, also during a pause.</param>
        /// <returns>
        /// The survey, or null when there is no usable output or virtual device. The activation then explains that. When the applications cannot be read, the
        /// survey is empty, because processing does not depend on them.
        /// </returns>
        public async Task<ApplicationSurvey?> SurveyAsync(string? outputId, CancellationToken cancellationToken = default)
        {
            string? virtualEndpointId;
            IReadOnlyList<string>? originals;
            IReadOnlyList<ApplicationRoute> redirected;
            bool isSameOutput;
            ConfirmedApplicationSelection? previous;
            await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                (virtualEndpointId, originals, redirected, previous) = (_virtualEndpointId, _getOriginalOutputs(), _routing.Redirected, _previous);
                isSameOutput = AudioEndpointSnapshot.IsSameEndpoint(_consent?.OutputId, outputId);
            }
            finally { _lifecycle.Release(); }

            // The applications are read without the semaphore: checking the signature of a large program can take a moment, and the user can act meanwhile.
            return await Task.Run(async () =>
            {
                AudioEndpointSnapshot endpoints = _endpointProvider.GetActiveEndpoints();
                virtualEndpointId ??= endpoints.VirtualEndpointProblem is null ? endpoints.VirtualEndpointIds[0] : null;
                if (virtualEndpointId is null || endpoints.FindRouteTarget(outputId) is not AudioOutputDevice output) return null;
                IReadOnlyList<string> ordinary = originals ?? FindOrdinaryOutputs(endpoints);
                ApplicationRouteSurvey found = Look(virtualEndpointId, redirected);
                foreach (TimeSpan delay in SurveyRetryDelays)
                {
                    if (!found.IsRetryUseful) break;
                    await Task.Delay(delay, _time, cancellationToken).ConfigureAwait(false);
                    found = Look(virtualEndpointId, redirected);
                }

                ApplicationIdentity[] processed = isSameOutput ? [.. redirected.Select(route => route.Identity)] : [];
                return new ApplicationSurvey(output, ordinary, found, processed, FindNames(endpoints, output, ordinary, found.Routes), previous);
            }, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Remembers a choice of the user for the next dialog of this run. Nothing of it is stored on the disk, and it authorizes no change by itself.
        /// </summary>
        /// <param name="selection">The choice that the user confirmed in a dialog.</param>
        public void Remember(ConfirmedApplicationSelection selection) => Volatile.Write(ref _previous, selection ?? throw new ArgumentNullException(nameof(selection)));

        /// <summary>Tries every waiting restoration again that needs no decision of the user. Has no effect while processing is active.</summary>
        /// <returns>A task that completes after one attempt.</returns>
        public Task RetryRestorationsAsync() => ChangePendingAsync(() => _routing.RecoverAsync());

        /// <summary>Restores one application because the user reviewed it. Has no effect while processing is active.</summary>
        /// <param name="application">The application.</param>
        /// <returns>A task that completes after the attempt. <see cref="Status"/> contains what is left.</returns>
        public Task RestoreReviewedAsync(ApplicationIdentity application) => ChangePendingAsync(() => _routing.RestoreReviewedAsync(application));

        /// <summary>Forgets one waiting restoration because the user decided so. Changes no setting of Windows.</summary>
        /// <param name="application">The application.</param>
        /// <returns>A task that completes when the entry is removed.</returns>
        public Task AbandonAsync(ApplicationIdentity application) => ChangePendingAsync(() =>
        {
            _routing.Abandon(application);
            return Task.CompletedTask;
        });

        /// <summary>Withdraws the notification about new applications. They are not named again during this activation.</summary>
        /// <returns>A task that completes when the status is current.</returns>
        public Task AcknowledgeNewAsync() => AcknowledgeAsync(_notices.Acknowledge);

        /// <summary>Withdraws the message about applications that could not be redirected.</summary>
        /// <returns>A task that completes when the status is current.</returns>
        public Task AcknowledgeFailedAsync() => AcknowledgeAsync(() => _failed = []);

        /// <summary>Withdraws the message about damaged recovery information.</summary>
        /// <returns>A task that completes when the status is current.</returns>
        public Task AcknowledgeLostRecoveryAsync() => AcknowledgeAsync(() => _isLossAcknowledged = true);

        /// <summary>
        /// Checks directly before a change whether the consent of the user still covers the situation, and notes the applications to redirect. Changes nothing.
        /// </summary>
        /// <param name="selection">The consent, or null when the user was not asked. Null never covers an application that is redirected to another device now.</param>
        /// <param name="outputId">The output that processing will use, or null.</param>
        /// <returns>Whether processing may go on. An unusable output or virtual device is no matter of consent, so the activation itself reports it.</returns>
        internal bool Check(ConfirmedApplicationSelection? selection, string? outputId)
        {
            if (selection is null)
            {
                bool isSameOutput = AudioEndpointSnapshot.IsSameEndpoint(_consent?.OutputId, outputId);
                if (!isSameOutput && _routing.Redirected.Count > 0) return false;
                _confirmed = _routing.Redirected;
                if (!isSameOutput) _consent = null;
                return true;
            }

            AudioEndpointSnapshot endpoints = _endpointProvider.GetActiveEndpoints();
            string? virtualEndpointId = _virtualEndpointId ?? (endpoints.VirtualEndpointProblem is null ? endpoints.VirtualEndpointIds[0] : null);
            if (virtualEndpointId is null || endpoints.FindRouteTarget(outputId) is null) return true;
            ApplicationSelectionReuse reuse = selection.Reuse(Look(virtualEndpointId, _routing.Redirected), outputId!, _getOriginalOutputs() ?? FindOrdinaryOutputs(endpoints));
            if (reuse.IsConsentRequired) return false;
            (_consent, _confirmed) = (selection, reuse.Routes);
            return true;
        }

        /// <summary>
        /// Gives redirected applications their outputs back that the checked consent does not contain. Must run before processing plays on another output, so that
        /// none of them is heard there.
        /// </summary>
        /// <returns>A task that completes when they were tried.</returns>
        internal Task RestoreUnselectedAsync() => _routing.RestoreUnselectedAsync([.. _confirmed.Select(route => route.Identity)]);

        /// <summary>Redirects the applications of the checked consent and begins to notice new ones. The default outputs must name the virtual endpoint already.</summary>
        /// <param name="virtualEndpointId">The virtual endpoint.</param>
        /// <param name="cancellationToken">Stops before the next change.</param>
        /// <returns>A task that completes when every application was tried.</returns>
        /// <exception cref="ApplicationConsentException">An application changed after the check. The caller must undo the activation and ask again.</exception>
        internal async Task RedirectAsync(string virtualEndpointId, CancellationToken cancellationToken)
        {
            bool isNew = _virtualEndpointId is null;
            _virtualEndpointId = virtualEndpointId;
            HashSet<ApplicationIdentity> redirected = [.. _routing.Redirected.Select(route => route.Identity)];
            ApplicationRoute[] routes = [.. _confirmed.Where(route => !redirected.Contains(route.Identity))];
            // Null is the default output of Windows. Assigning the virtual endpoint instead (strategy B) was not approved, also not as a fallback.
            IReadOnlyList<ApplicationRouteOutcome> outcomes = await _routing.RedirectAsync(routes, temporaryEndpointId: null, cancellationToken).ConfigureAwait(false);
            if (outcomes.Any(outcome => outcome is ApplicationRouteOutcome.IdentityChanged or ApplicationRouteOutcome.PreferenceChanged)) throw new ApplicationConsentException();

            (ApplicationRoute Route, ApplicationRouteOutcome Outcome)[] results = [.. routes.Zip(outcomes)];
            _failed = [.. results.Where(result => result.Outcome is not (ApplicationRouteOutcome.Redirected or ApplicationRouteOutcome.NotRunning)).Select(result => result.Route.DisplayName)];
            // A selected application that ended meanwhile was not processed yet, so it is worth a notification when it comes back.
            HashSet<ApplicationIdentity> ended = [.. results.Where(result => result.Outcome == ApplicationRouteOutcome.NotRunning).Select(result => result.Route.Identity)];
            _notices.Begin((_consent?.Offered ?? []).Where(route => !ended.Contains(route.Identity)));
            if (isNew) StartWatch(WatchNewApplicationsAsync);
            else Volatile.Read(ref _watch)?.Signal();
            Publish();
        }

        /// <summary>
        /// Gives the redirected applications their outputs back because processing ends or pauses for a question. Must run before the default outputs are given back.
        /// </summary>
        /// <param name="isConsentKept">Whether the question after a sleep or another attempt can still use the consent.</param>
        /// <returns>A task that completes when every application was tried. What is left is continued when it becomes possible.</returns>
        internal async Task RestoreAsync(bool isConsentKept)
        {
            bool wasActive = _virtualEndpointId is not null;
            if (!isConsentKept) (_consent, _confirmed) = (null, []);
            _virtualEndpointId = null;
            _notices.End();
            _failed = [];
            await _routing.RestoreAsync().ConfigureAwait(false);
            if (wasActive) FollowPending(isTried: true);
            Publish();
        }

        /// <summary>Continues the restorations that an earlier run or an earlier attempt left behind. Has no effect while processing is active.</summary>
        /// <returns>A task that completes after one attempt.</returns>
        internal async Task RecoverAsync()
        {
            if (_virtualEndpointId is not null) return;
            await _routing.RecoverAsync().ConfigureAwait(false);
            FollowPending(isTried: true);
            Publish();
        }

        /// <summary>Notes a changed device. Runs on a system thread, so it only signals.</summary>
        internal void OnEndpointsChanged()
        {
            Interlocked.Increment(ref _endpointVersion);
            Volatile.Read(ref _watch)?.Signal();
        }

        /// <summary>Ends the background task and the ownership. Changes no output: everything unfinished stays stored.</summary>
        public void Dispose()
        {
            _isDisposed = true;
            Volatile.Read(ref _watch)?.Cancel();
            _routing.Dispose();
        }

        /// <summary>Runs an order of the user about waiting restorations.</summary>
        /// <param name="action">The order.</param>
        /// <returns>A task that completes when the status is current.</returns>
        private async Task ChangePendingAsync(Func<Task> action)
        {
            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_virtualEndpointId is not null || _isDisposed) return;
                await Task.Run(action).ConfigureAwait(false);
                FollowPending(isTried: true);
                _settleRecovery();
                Publish();
            }
            finally { _lifecycle.Release(); }
        }

        /// <summary>Withdraws a message.</summary>
        /// <param name="action">Changes the content.</param>
        /// <returns>A task that completes when the status is current.</returns>
        private async Task AcknowledgeAsync(Action action)
        {
            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                action();
                Publish();
            }
            finally { _lifecycle.Release(); }
        }

        /// <summary>Publishes the present situation if it changed.</summary>
        private void Publish()
        {
            ApplicationProcessingStatus status = new(_notices.Current, _failed, _routing.Pending, _routing.HasLostRecovery && !_isLossAcknowledged);
            ApplicationProcessingStatus before = Status;
            if (before.New.SequenceEqual(status.New) && before.Failed.SequenceEqual(status.Failed) && ReferenceEquals(before.Pending, status.Pending) && before.HasLostRecovery == status.HasLostRecovery) return;
            Volatile.Write(ref _status, status);
            if (status.New.Count > before.New.Count) _log.Write(LogEvents.ApplicationsFound, status.New.Count);
            Changed?.Invoke();
        }

        /// <summary>Reads the applications that bypass processing, and adds those that are redirected now.</summary>
        /// <param name="virtualEndpointId">The virtual endpoint.</param>
        /// <param name="redirected">The redirected applications with their own outputs. A newer output of such an application has priority.</param>
        /// <returns>The result. Empty after an error, because processing does not depend on single applications.</returns>
        private ApplicationRouteSurvey Look(string virtualEndpointId, IReadOnlyList<ApplicationRoute> redirected)
        {
            IReadOnlyList<IAudioApplication> running = [];
            try
            {
                running = _ports.Applications.FindApplications();
                ApplicationRouteSurvey found = ApplicationRouteRules.Evaluate(running, virtualEndpointId);
                HashSet<ApplicationIdentity> known = [.. found.Routes.Select(route => route.Identity)];
                return redirected.Count == 0 ? found : found with { Routes = [.. found.Routes, .. redirected.Where(route => !known.Contains(route.Identity))] };
            }
            catch (Exception exception)
            {
                _log.Write(LogEvents.ApplicationsUnreadable, LogOperation.AudioSessions, LogEvents.Describe(exception));
                return new(redirected, []);
            }
            finally
            {
                foreach (IAudioApplication application in running) application.Dispose();
            }
        }

        /// <summary>Finds the outputs on which Windows plays without processing.</summary>
        /// <param name="endpoints">The active endpoints.</param>
        /// <returns>The distinct outputs, or nothing when one of them is missing, virtual or unreadable. An incomplete answer would hide a difference.</returns>
        private IReadOnlyList<string> FindOrdinaryOutputs(AudioEndpointSnapshot endpoints)
        {
            try
            {
                DefaultRenderEndpoints current = _defaultEndpoints.Read();
                string[] ids = [.. new[] { current[RoutedRenderRole.Console], current[RoutedRenderRole.Multimedia] }.OfType<string>()];
                return ids.Length < 2 || ids.Any(id => endpoints.VirtualEndpointIds.Contains(id, StringComparer.OrdinalIgnoreCase)) ? [] : [.. ids.Distinct(StringComparer.OrdinalIgnoreCase)];
            }
            catch (Exception exception)
            {
                _log.Write(LogEvents.DevicesUnreadable, exception, LogOperation.DefaultOutputs);
                return [];
            }
        }

        /// <summary>Reads the names of all outputs that the dialog can mention.</summary>
        /// <param name="endpoints">The active endpoints.</param>
        /// <param name="output">The output of processing.</param>
        /// <param name="ordinary">The outputs of Windows.</param>
        /// <param name="routes">The applications.</param>
        /// <returns>The known names by opaque ID.</returns>
        private Dictionary<string, string> FindNames(AudioEndpointSnapshot endpoints, AudioOutputDevice output, IReadOnlyList<string> ordinary, IReadOnlyList<ApplicationRoute> routes)
        {
            Dictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase) { [output.Id] = output.Name };
            foreach (string id in ordinary.Concat(routes.SelectMany(route => new[] { route.ConsoleEndpointId, route.MultimediaEndpointId }).OfType<string>()))
            {
                if (names.ContainsKey(id)) continue;
                string? name = endpoints.FindOutput(id)?.Name;
                try { name ??= _defaultEndpoints.GetName(id); }
                catch (Exception) { } // An unknown name only changes the text.
                if (name is not null) names[id] = name;
            }

            return names;
        }

        /// <summary>Keeps one background task as long as restorations wait, so an application is restored when it runs again or its output returns.</summary>
        /// <param name="isTried">Whether every entry was tried just now. Then only an application that does not answer yet is worth another attempt without an event.</param>
        private void FollowPending(bool isTried)
        {
            if (_routing.Pending.Count == 0 || _isDisposed)
            {
                Volatile.Read(ref _watch)?.Cancel();
                Volatile.Write(ref _watch, null);
                return;
            }

            StartWatch(WatchPendingAsync);
            if (!isTried || _routing.Pending.Any(pending => pending.Obstacle == ApplicationRestorationObstacle.NotAnswering)) _watch!.Signal();
        }

        /// <summary>Replaces the background task.</summary>
        /// <param name="runAsync">The work of the new phase.</param>
        private void StartWatch(Func<EndpointWatch, Task> runAsync)
        {
            if (_isDisposed) return;
            Volatile.Read(ref _watch)?.Cancel();
            var watch = new EndpointWatch(_time);
            Volatile.Write(ref _watch, watch);
            _ = Task.Run(async () =>
            {
                try { await runAsync(watch).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                catch (Exception exception) { _log.Write(LogEvents.ApplicationsNotObserved, LogEvents.Describe(exception)); }
            });
        }

        /// <summary>Continues waiting restorations after a new audio session or a device change.</summary>
        /// <param name="watch">The watch that this task belongs to.</param>
        /// <returns>A task that ends when the watch is canceled or nothing waits anymore.</returns>
        private async Task WatchPendingAsync(EndpointWatch watch)
        {
            using var sessions = new SessionRegistration(this, watch);
            while (true)
            {
                sessions.Renew();
                await watch.WaitForChangeAsync().ConfigureAwait(false);
                await watch.PauseAsync().ConfigureAwait(false);
                await _recovery.RunAsync(watch.Token).ConfigureAwait(false);
                await _lifecycle.WaitAsync(watch.Token).ConfigureAwait(false);
                try
                {
                    if (!ReferenceEquals(_watch, watch)) return;
                    _settleRecovery();
                    Publish();
                    if (_routing.Pending.Count > 0) continue;
                    Volatile.Write(ref _watch, null);
                    return;
                }
                finally { _lifecycle.Release(); }
            }
        }

        /// <summary>Looks for new applications and for changes by the user while processing is active, after a new audio session or a device change.</summary>
        /// <param name="watch">The watch that this task belongs to.</param>
        /// <returns>A task that ends when the watch is canceled.</returns>
        /// <remarks>
        /// The first look follows directly after the activation, because an application can have begun between the dialog and the activation. An application that does
        /// not answer yet is asked again a limited number of times, see <see cref="DeferredApplicationRecovery.RetryDelays"/>.
        /// </remarks>
        private async Task WatchNewApplicationsAsync(EndpointWatch watch)
        {
            using var sessions = new SessionRegistration(this, watch);
            int retries = 0;
            watch.Signal();
            while (true)
            {
                sessions.Renew();
                await watch.WaitForChangeAsync().ConfigureAwait(false);
                await watch.PauseAsync().ConfigureAwait(false);
                if (Volatile.Read(ref _virtualEndpointId) is not string virtualEndpointId) return;
                ApplicationRouteSurvey found = Look(virtualEndpointId, []);
                bool isWaiting;
                await _lifecycle.WaitAsync(watch.Token).ConfigureAwait(false);
                try
                {
                    if (!ReferenceEquals(_watch, watch)) return;
                    _routing.ReleaseChanged();
                    _notices.Update(found.Routes, isFullscreen: false);
                    isWaiting = _notices.Current.Count > 0 && _ports.Fullscreen.IsFullscreen;
                    if (isWaiting) _notices.Update(found.Routes, isFullscreen: true);
                    Publish();
                }
                finally { _lifecycle.Release(); }

                // Only this one flag is read repeatedly, and only while a notification waits. The applications are read again afterwards.
                while (isWaiting && _ports.Fullscreen.IsFullscreen) await Task.Delay(FullscreenInterval, _time, watch.Token).ConfigureAwait(false);
                if (isWaiting) retries = 0;
                else if (found.IsRetryUseful && retries < DeferredApplicationRecovery.RetryDelays.Count) await Task.Delay(DeferredApplicationRecovery.RetryDelays[retries++], _time, watch.Token).ConfigureAwait(false);
                else
                {
                    retries = 0;
                    continue;
                }

                watch.Signal();
            }
        }

        /// <summary>The registration for new audio sessions of one background task. An error only means that applications are found later, by another event.</summary>
        /// <param name="owner">The owner.</param>
        /// <param name="watch">The watch to signal.</param>
        private sealed class SessionRegistration(ApplicationProcessing owner, EndpointWatch watch) : IDisposable
        {
            private IDisposable? _registration;
            private int? _version;

            /// <summary>Registers for the present devices, unless they did not change since the last time, and asks for one look afterwards.</summary>
            /// <remarks>An application that began to play after the last look and before the registration is not reported anymore, so only this look can find it.</remarks>
            public void Renew()
            {
                int version = Volatile.Read(ref owner._endpointVersion);
                if (_version == version) return;
                _version = version;
                Dispose();
                try
                {
                    _registration = owner._ports.Sessions.Watch(watch.Signal);
                    watch.Signal();
                }
                catch (Exception exception) { owner._log.Write(LogEvents.ApplicationsNotObserved, LogEvents.Describe(exception)); }
            }

            /// <summary>Ends the registration.</summary>
            public void Dispose()
            {
                try { _registration?.Dispose(); }
                catch (Exception exception) { owner._log.Write(LogEvents.OperationFailed, exception, LogOperation.SessionRegistration); }
                _registration = null;
            }
        }
    }
}
