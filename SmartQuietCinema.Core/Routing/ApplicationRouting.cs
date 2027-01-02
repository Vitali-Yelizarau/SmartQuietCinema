using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;

namespace SmartQuietCinema.Core.Routing
{
    /// <summary>What happened to one application that the user selected.</summary>
    internal enum ApplicationRouteOutcome
    {
        /// <summary>The application has the temporary output now.</summary>
        Redirected,

        /// <summary>The application has ended. Nothing was changed.</summary>
        NotRunning,

        /// <summary>Another or an unproven program has the identity now. Nothing was changed.</summary>
        IdentityChanged,

        /// <summary>The user or another program changed the output after the selection. That decision is kept.</summary>
        PreferenceChanged,

        /// <summary>The current output could not be read, so nothing was changed.</summary>
        Unreadable,

        /// <summary>The recovery information could not be stored or is owned by another instance, so nothing was changed.</summary>
        NotRecoverable,

        /// <summary>The system did not make the change. What had been changed was given back, or is still waiting for that.</summary>
        Failed,
    }

    /// <summary>Why an application did not get its output back yet.</summary>
    public enum ApplicationRestorationObstacle
    {
        /// <summary>The application does not run, and the system can only be asked through a running process.</summary>
        NotRunning,

        /// <summary>
        /// A process of the application exists, but the system does not answer for it. That is normal directly after its start, and lasts while only a background
        /// helper of the application remains. It therefore does not prove that the user sees the application as running.
        /// </summary>
        NotAnswering,

        /// <summary>The original output is not available.</summary>
        OutputUnavailable,

        /// <summary>The program changed, and nothing proves that it is the same product. Only the user can decide.</summary>
        IdentityUncertain,

        /// <summary>
        /// The application uses the default output, but an earlier run of SmartQuietCinema took its own output over. Nobody observed it since then, so the user
        /// can have chosen the default output meanwhile. Only the user can decide.
        /// </summary>
        OwnershipUncertain,

        /// <summary>Another program is installed at the same path. The entry is obsolete.</summary>
        IdentityReplaced,

        /// <summary>The system refused a query or a change.</summary>
        Failed,
    }

    /// <summary>An application that still waits for its original output.</summary>
    /// <param name="Application">The application, for <see cref="ApplicationRouting.Abandon"/>.</param>
    /// <param name="DisplayName">The name for the user.</param>
    /// <param name="Obstacle">Why it waits.</param>
    /// <param name="RecordedUtc">When its output was taken over.</param>
    /// <param name="OriginalEndpointIds">The outputs that it waits for, without repetition. Two only when the roles had different ones.</param>
    /// <param name="OriginalOutputNames">The names of these outputs as far as the system knows them.</param>
    /// <param name="Current">The output that is stored for the application now, or null when it could not be read.</param>
    public sealed record PendingApplicationRestoration(ApplicationIdentity Application, string DisplayName, ApplicationRestorationObstacle Obstacle, DateTimeOffset RecordedUtc, IReadOnlyList<string> OriginalEndpointIds, IReadOnlyList<string> OriginalOutputNames, ApplicationPreference? Current = null)
    {
        /// <summary>Gets whether nothing happens without a decision of the user, also when the application and its output are available.</summary>
        public bool IsReviewRequired => Obstacle is ApplicationRestorationObstacle.IdentityUncertain or ApplicationRestorationObstacle.OwnershipUncertain or ApplicationRestorationObstacle.IdentityReplaced;

        /// <summary>
        /// Gets whether another attempt without a decision of the user can restore the original output. Otherwise an attempt only reads the situation again, and so does every order
        /// of the user about the application before it changes anything.
        /// </summary>
        public bool CanRetry => !IsReviewRequired;

        /// <summary>Gets whether the user can order the restoration with <see cref="ApplicationRouting.RestoreReviewedAsync"/>. Never for another program at the same path.</summary>
        public bool CanRestoreAfterReview => Obstacle is ApplicationRestorationObstacle.IdentityUncertain or ApplicationRestorationObstacle.OwnershipUncertain;

        /// <summary>
        /// Checks whether the application would be heard on another device than the one the user had assigned, if it started to play now with the default
        /// output. The user must learn about that, because the sound can be private.
        /// </summary>
        /// <param name="defaultOutputId">The default output of the system, or null when there is none.</param>
        /// <returns>Whether an original output is a different one.</returns>
        public bool IsHeardElsewhere(string? defaultOutputId) => OriginalEndpointIds.Any(id => !AudioEndpointSnapshot.IsSameEndpoint(id, defaultOutputId));
    }

    /// <summary>
    /// Gives selected applications a temporary output while processing is active, and returns the original ones afterwards, after a crash, or when an application
    /// that was closed runs again.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only values that this class wrote may be replaced. A role is restored only while a confirmed query shows the temporary output; any other confirmed
    /// value is a newer decision and ends the ownership of that role. An unconfirmed answer never leads to a change. Every application and every role is
    /// independent.
    /// </para>
    /// <para>
    /// The temporary output is a parameter: null for the default output of the system (strategy A, which the project owner approved and which is the only one in
    /// use), or the virtual endpoint (strategy B). The caller must never change from one strategy to the other by itself.
    /// </para>
    /// <para>
    /// With the default output, a later choice of "Default" by the user looks exactly like the value written here. While this instance observes the application,
    /// it still returns the original output, unless <see cref="ReleaseChanged"/> or a restoration attempt saw another value in between. An entry of an earlier run
    /// of SmartQuietCinema was not observed, so the same value proves nothing, and only <see cref="RestoreReviewedAsync"/> restores it. No entry expires.
    /// </para>
    /// <para>
    /// The system offers no comparison and change in one step. The state is read directly before each change and again after it, which makes the moment in which
    /// a foreign change can be lost very short, but does not remove it.
    /// </para>
    /// <para>
    /// An ended process can neither be read nor changed, also not through an open handle (confirmed for one packaged application). Its restoration therefore waits
    /// until the application runs again with another process.
    /// </para>
    /// <para>
    /// Order for the caller: redirect after the default outputs name the virtual endpoint, and restore before they are given back. Not thread-safe: all calls must
    /// hold the lifecycle semaphore of <see cref="AudioProcessingController"/>. A failure here must never end processing.
    /// </para>
    /// </remarks>
    /// <param name="applications">Finds the running applications.</param>
    /// <param name="endpoints">Tells whether an original output is available. The default outputs are not changed here.</param>
    /// <param name="store">Keeps the recovery state and its ownership. It must not be the store of <see cref="DefaultRenderRouting"/>.</param>
    /// <param name="log">
    /// Receives every change of an application that the user selected, with its display name. Paths and other identifiers are never written, and neither are messages
    /// of the system, because they can contain them.
    /// </param>
    /// <param name="recovery">Learns how the restoration of every role ended, or null.</param>
    internal sealed class ApplicationRouting(IAudioApplicationSource applications, IDefaultRenderEndpoints endpoints, IRoutingRecoveryStore store, IDiagnosticLog log, RecoveryOperation? recovery = null) : IDisposable
    {
        /// <summary>How long the system may take to show a requested change.</summary>
        private static readonly TimeSpan VerificationTimeout = TimeSpan.FromMilliseconds(500);
        private static readonly TimeSpan VerificationInterval = TimeSpan.FromMilliseconds(25);
        private static readonly RoutedRenderRole[] Roles = [RoutedRenderRole.Console, RoutedRenderRole.Multimedia];

        // The processes whose output was changed. They stay open until their restoration: as long as one runs, it is certain to be the same program, also when its file
        // was replaced by an update meanwhile. It is useless after its end.
        private readonly Dictionary<ApplicationIdentity, IAudioApplication> _opened = [];
        // The roles that this instance took over and has observed since then, or that the user has confirmed. They survive the end of the ownership, because a closed
        // application can come back later, and are gone after a restart on purpose.
        private readonly HashSet<(ApplicationIdentity Application, RoutedRenderRole Role)> _observed = [];
        // The applications that are redirected now, with their own outputs as the user confirmed them.
        private readonly Dictionary<ApplicationIdentity, ApplicationRoute> _redirected = [];
        // What was recorded last about waiting applications. Attempts are repeated often, and only a new obstacle is worth an entry in the log.
        private readonly Dictionary<ApplicationIdentity, ApplicationRestorationObstacle> _loggedObstacles = [];
        private IRoutingRecoveryLease? _lease;
        private ApplicationRoutingState _state = ApplicationRoutingState.Empty;

        /// <summary>Gets whether this instance owns the recovery state, which is the case from a redirection until the restoration.</summary>
        public bool IsOwned => _lease is not null;

        /// <summary>Gets whether stored recovery information was unusable and had to be moved aside. The user should then check the outputs of the applications in Windows.</summary>
        public bool HasLostRecovery { get; private set; }

        /// <summary>Gets how many applications this instance switched back to an output of their own so far. An application counts when nothing is left to do for it.</summary>
        public int RestoredCount { get; private set; }

        /// <summary>Gets the applications that are redirected now, with the outputs that they will get back.</summary>
        public IReadOnlyList<ApplicationRoute> Redirected => [.. _redirected.Values];

        /// <summary>Gets the applications that the last restoration could not finish. Their recovery information stays stored.</summary>
        public IReadOnlyList<PendingApplicationRestoration> Pending { get; private set; } = [];

        /// <summary>
        /// Redirects the applications that the user confirmed. Can be called again during the ownership for additional applications. An error of one application
        /// does not prevent the others.
        /// </summary>
        /// <param name="routes">The confirmed applications with the outputs that the user saw. An empty list changes nothing and takes no ownership.</param>
        /// <param name="temporaryEndpointId">The temporary output, or null for the default output of the system.</param>
        /// <param name="cancellationToken">Stops before the next change. The caller must then call <see cref="RestoreAsync"/>, as after every redirection.</param>
        /// <returns>The outcome of every application in the same order.</returns>
        public async Task<IReadOnlyList<ApplicationRouteOutcome>> RedirectAsync(IReadOnlyList<ApplicationRoute> routes, string? temporaryEndpointId, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(routes);
            if (routes.Count == 0) return [];
            if (!TryOpenState()) return [.. routes.Select(_ => ApplicationRouteOutcome.NotRecoverable)];
            IReadOnlyList<IAudioApplication> running = FindRunning(routes.Select(route => route.Identity));
            try
            {
                List<ApplicationRouteOutcome> outcomes = [];
                foreach (ApplicationRoute route in routes)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ApplicationRouteOutcome outcome = await RedirectAsync(route, temporaryEndpointId, running, cancellationToken).ConfigureAwait(false);
                    // The entry about a failed change was written together with its error.
                    if (outcome is not (ApplicationRouteOutcome.Redirected or ApplicationRouteOutcome.Failed)) log.Write(LogEvents.ApplicationRedirectFailed, route.DisplayName, outcome);
                    outcomes.Add(outcome);
                }

                return outcomes;
            }
            finally { Release(running); }
        }

        /// <summary>
        /// Looks for outputs that the user changed while the applications are redirected, and ends the ownership of those roles at once. A later return to the
        /// temporary output then counts as a decision of the user as well. Changes no output. Has no effect without ownership.
        /// </summary>
        /// <returns>The applications with such a change.</returns>
        /// <remarks>
        /// The system offers no notification for a changed assignment, but the application gets a session on another output, so a changed session is a good moment
        /// for the call. Two changes between two calls stay invisible, and so does a repeated choice of the value that is stored already.
        /// </remarks>
        public IReadOnlyList<ApplicationIdentity> ReleaseChanged()
        {
            if (_lease is null || _state.Entries.Count == 0) return [];
            IReadOnlyList<IAudioApplication> running = FindRunning(_state.Entries.Select(entry => entry.Application));
            try
            {
                List<ApplicationIdentity> changed = [];
                foreach (ApplicationRecoveryEntry entry in _state.Entries)
                {
                    ApplicationAnswer answer = ApplicationAnswer.Ask(FindProven(entry, running, out _));
                    if (answer.State != ApplicationAnswerState.Confirmed) continue;
                    ApplicationRecoveryEntry remaining = entry;
                    RoutedRenderRole[] changedRoles = [.. Roles.Where(role => entry[role] is ApplicationRoleRecovery recovery && !answer[role].IsAssignment(recovery.TemporaryEndpointId))];
                    foreach (RoutedRenderRole role in changedRoles) remaining = remaining.With(role, null);
                    if (changedRoles.Length == 0 || !TrySave(_state.With(remaining))) continue;
                    foreach (RoutedRenderRole role in changedRoles)
                    {
                        bool isOriginal = answer[role].IsAssignment(entry[role]!.OriginalEndpointId);
                        LogUnchanged(entry, role, isOriginal);
                        // Otherwise it ends before any restoration begins, and the later result is not about it.
                        if (recovery?.IsOpen == true) recovery.Record(entry.Application, role, isOriginal ? RecoveryOutcome.Restored : RecoveryOutcome.Kept);
                    }

                    Forget(remaining);
                    changed.Add(entry.Application);
                }

                return changed;
            }
            finally { Release(running); }
        }

        /// <summary>
        /// Gives the owned applications their outputs back and ends the ownership. Has no effect without ownership. What could not be restored is listed in
        /// <see cref="Pending"/> and stays stored for <see cref="RecoverAsync"/>.
        /// </summary>
        /// <returns>A task that completes when every entry was tried once. It reports no error by an exception.</returns>
        public Task RestoreAsync() => RestoreAsync(CancellationToken.None);

        /// <summary>
        /// Gives some redirected applications their outputs back while the others stay redirected, because the user removed them from the selection. The ownership
        /// stays. An application that cannot be restored now is not redirected anymore, and the next restoration tries it again.
        /// </summary>
        /// <param name="selected">The applications that stay redirected.</param>
        /// <returns>A task that completes when every other application was tried once.</returns>
        public async Task RestoreUnselectedAsync(IReadOnlyCollection<ApplicationIdentity> selected)
        {
            ArgumentNullException.ThrowIfNull(selected);
            ApplicationIdentity[] removed = [.. _redirected.Keys.Where(application => !selected.Contains(application))];
            if (_lease is null || removed.Length == 0) return;
            IReadOnlyList<IAudioApplication> running = FindRunning(removed);
            try
            {
                foreach (ApplicationIdentity application in removed)
                {
                    _redirected.Remove(application);
                    if (_state.Find(application) is ApplicationRecoveryEntry entry) await RestoreAsync(entry, running, isLater: false, CancellationToken.None).ConfigureAwait(false);
                }
            }
            finally { Release(running); }
        }

        /// <summary>
        /// Restores one application because the user reviewed its entry and ordered it. That replaces the missing proof that the program or the ownership is still
        /// the same, and nothing else: another verified publisher, a newer output of the application and a missing device still prevent a change.
        /// </summary>
        /// <param name="application">The application.</param>
        /// <returns>A task that completes after the attempt. <see cref="Pending"/> contains the result. The confirmation of the ownership stays valid for this run.</returns>
        public async Task RestoreReviewedAsync(ApplicationIdentity application)
        {
            // While applications are redirected, a restored one would bypass processing.
            if (IsOwned || !TryOpenState()) return;
            IReadOnlyList<IAudioApplication> running = [];
            try
            {
                if (_state.Find(application) is not ApplicationRecoveryEntry entry)
                {
                    // If it still waits for this instance, the entry disappeared without it, so nobody knows how it ended. Otherwise this instance has finished it already.
                    if (Pending.Any(pending => pending.Application == application)) recovery?.MarkLost();
                    Pending = [.. Pending.Where(pending => pending.Application != application)];
                    return;
                }

                running = FindRunning([application]);
                foreach (RoutedRenderRole role in Roles.Where(role => entry[role] is not null)) _observed.Add((application, role));
                // The program that runs now is the one that the user has confirmed, so later comparisons start from it.
                if (running.FirstOrDefault(process => process.Identity == application) is IAudioApplication process && entry.Evidence.CompareTo(application.Kind, process.Evidence) == ApplicationMatch.Uncertain)
                {
                    entry = entry with { Evidence = process.Evidence };
                    if (!TrySave(_state.With(entry))) return;
                }

                PendingApplicationRestoration? remaining = Describe(entry, await RestoreAsync(entry, running, isLater: true, CancellationToken.None).ConfigureAwait(false), running);
                Pending = [.. Pending.Where(pending => pending.Application != application), .. remaining is null ? Array.Empty<PendingApplicationRestoration>() : [remaining]];
            }
            finally
            {
                Release(running);
                CloseState();
            }
        }

        /// <summary>
        /// Continues unfinished restorations: at the start after a crash, after processing ended, when a device returns, or when an application starts to play. Does
        /// nothing while another running instance owns the state, and nothing while this one has redirected applications, because that would undo them.
        /// </summary>
        /// <param name="cancellationToken">Stops before the next change, for example because processing starts or the application closes. Everything unfinished stays stored.</param>
        /// <returns>A task that completes when every stored entry was tried once.</returns>
        /// <remarks>The caller must not use it while processing is active: an application with its original output bypasses processing.</remarks>
        public async Task RecoverAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsOwned && TryOpenState()) await RestoreAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Forgets an unfinished restoration because the user decided so. The output of the application stays as it is.</summary>
        /// <param name="application">The application.</param>
        /// <returns>Whether nothing is stored for the application anymore.</returns>
        public bool Abandon(ApplicationIdentity application)
        {
            bool wasOwned = IsOwned;
            if (!TryOpenState()) return false;
            try
            {
                if (_state.Find(application) is ApplicationRecoveryEntry entry)
                {
                    if (!TrySave(_state.With(entry with { Console = null, Multimedia = null }))) return false;
                    log.Write(LogEvents.ApplicationAbandoned, entry.DisplayName);
                    foreach (RoutedRenderRole role in Roles.Where(role => entry[role] is not null)) recovery?.Record(application, role, RecoveryOutcome.Abandoned);
                    _loggedObstacles.Remove(application);
                }

                Close(application);
                _redirected.Remove(application);
                _observed.RemoveWhere(role => role.Application == application);
                Pending = [.. Pending.Where(pending => pending.Application != application)];
                return true;
            }
            finally { if (!wasOwned) CloseState(); }
        }

        /// <summary>Closes the processes and ends the ownership. Changes no output: the recovery information stays stored.</summary>
        public void Dispose()
        {
            Release([.. _opened.Values], keepOpened: false);
            _opened.Clear();
            CloseState();
        }

        /// <summary>Tries every stored entry once and ends the ownership.</summary>
        /// <param name="cancellationToken">Stops before the next change.</param>
        /// <returns>A task that completes after the attempt.</returns>
        private async Task RestoreAsync(CancellationToken cancellationToken)
        {
            if (_lease is null) return;
            IReadOnlyList<IAudioApplication> running = [];
            try
            {
                if (_state.Entries.Count > 0) running = FindRunning(_state.Entries.Select(entry => entry.Application));
                List<PendingApplicationRestoration> pending = [];
                foreach (ApplicationRecoveryEntry entry in _state.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // An entry that does not belong to the present redirection is from an earlier run or has waited.
                    bool isLater = !_redirected.ContainsKey(entry.Application);
                    if (Describe(entry, await RestoreAsync(entry, running, isLater, cancellationToken).ConfigureAwait(false), running) is PendingApplicationRestoration remaining) pending.Add(remaining);
                }

                Pending = pending;
            }
            catch (OperationCanceledException)
            {
                // The list still describes the attempt before. Only what this one finished must disappear from it.
                Pending = [.. Pending.Where(pending => _state.Find(pending.Application) is not null)];
                throw;
            }
            finally
            {
                _redirected.Clear();
                Release(running);
                CloseState();
            }
        }

        /// <summary>Describes an unfinished restoration for the user. Reads the present output and the names, and changes nothing.</summary>
        /// <param name="entry">The entry before the attempt.</param>
        /// <param name="obstacle">What prevented it, or null.</param>
        /// <param name="running">The running processes.</param>
        /// <returns>The description, or null when nothing is left to do.</returns>
        private PendingApplicationRestoration? Describe(ApplicationRecoveryEntry entry, ApplicationRestorationObstacle? obstacle, IReadOnlyList<IAudioApplication> running)
        {
            if (obstacle is not ApplicationRestorationObstacle found) return null;
            entry = _state.Find(entry.Application) ?? entry;
            string[] originals = [.. Roles.Select(role => entry[role]?.OriginalEndpointId).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];
            // Also read for an unproven program: the user decides about exactly this one.
            ApplicationAnswer answer = ApplicationAnswer.Ask(running.Where(process => process.Identity == entry.Application));
            ApplicationPreference? current = answer.State == ApplicationAnswerState.Confirmed ? answer[entry.Multimedia is null ? RoutedRenderRole.Console : RoutedRenderRole.Multimedia] : null;
            return new(entry.Application, entry.DisplayName, found, entry.RecordedUtc, originals, [.. originals.Select(GetName).OfType<string>().Distinct()], current);
        }

        /// <summary>Reads the name of an output for messages.</summary>
        /// <param name="endpointId">The opaque ID.</param>
        /// <returns>The name, or null when the system does not know it. The restoration does not depend on it.</returns>
        private string? GetName(string endpointId)
        {
            try { return endpoints.GetName(endpointId); }
            catch (Exception) { return null; }
        }

        /// <summary>Redirects one application, or gives back what was changed when that fails.</summary>
        /// <param name="route">The confirmed application.</param>
        /// <param name="temporaryEndpointId">The temporary output, or null for the default output.</param>
        /// <param name="running">The running processes.</param>
        /// <param name="cancellationToken">Stops before the next change.</param>
        /// <returns>The outcome.</returns>
        private async Task<ApplicationRouteOutcome> RedirectAsync(ApplicationRoute route, string? temporaryEndpointId, IReadOnlyList<IAudioApplication> running, CancellationToken cancellationToken)
        {
            RoutedRenderRole[] roles = [.. Roles.Where(role => route[role] is not null)];
            ApplicationAnswer answer = ApplicationAnswer.Ask(running.Where(process => process.Identity == route.Identity));
            if (answer.Process is not IAudioApplication application) return ApplicationRouteOutcome.NotRunning;
            if (answer.State != ApplicationAnswerState.Confirmed) return ApplicationRouteOutcome.Unreadable;
            if (!route.Evidence.IsReliableFor(route.Identity.Kind, application.Evidence)) return ApplicationRouteOutcome.IdentityChanged;
            if (CheckUnchanged(application, route, roles) is ApplicationRouteOutcome changed) return changed;

            // An older entry of the same program keeps the roles that are not redirected now. Redirected roles have a newer original output.
            ApplicationRecoveryEntry? older = _state.Find(route.Identity);
            if (older is not null && !older.Evidence.IsReliableFor(route.Identity.Kind, application.Evidence)) older = null;
            ApplicationRecoveryEntry entry = new(route.Identity, route.DisplayName, application.Evidence, DateTimeOffset.UtcNow, older?.Console, older?.Multimedia);
            foreach (RoutedRenderRole role in roles) entry = entry.With(role, new(route[role]!, temporaryEndpointId));
            // Stored before the first change: after a crash at any later moment the original outputs are known.
            if (!TrySave(_state.With(entry))) return ApplicationRouteOutcome.NotRecoverable;
            Keep(application);
            foreach (RoutedRenderRole role in roles) _observed.Add((route.Identity, role));
            log.Write(LogEvents.ApplicationRecoveryStored, route.DisplayName, string.Join(", ", roles));

            try
            {
                foreach (RoutedRenderRole role in roles)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (CheckUnchanged(application, route, [role]) is ApplicationRouteOutcome interrupted)
                    {
                        await RollBackAsync(entry, running).ConfigureAwait(false);
                        return interrupted;
                    }

                    application.Assign(role, temporaryEndpointId);
                    if (!await WaitUntilAsync(() => ApplicationAnswer.Read(application, role).IsAssignment(temporaryEndpointId)).ConfigureAwait(false)) throw new InvalidOperationException($"The {role} output of an application did not change.");
                    log.Write(LogEvents.ApplicationRedirected, route.DisplayName, role, GetName(route[role]!));
                }

                _redirected[route.Identity] = route;
                return ApplicationRouteOutcome.Redirected;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                log.Write(LogEvents.ApplicationRedirectFailed, route.DisplayName, LogEvents.Describe(exception));
                await RollBackAsync(entry, running).ConfigureAwait(false);
                return ApplicationRouteOutcome.Failed;
            }
        }

        /// <summary>Gives an application back what an unsuccessful redirection has already changed.</summary>
        /// <param name="entry">The recovery information.</param>
        /// <param name="running">The running processes.</param>
        /// <returns>A task that completes after the attempt.</returns>
        private async Task RollBackAsync(ApplicationRecoveryEntry entry, IReadOnlyList<IAudioApplication> running)
        {
            if (await RestoreAsync(entry, running, isLater: false, CancellationToken.None).ConfigureAwait(false) is null) log.Write(LogEvents.ApplicationRolledBack, entry.DisplayName);
        }

        /// <summary>Checks whether an application still has the outputs that the user saw.</summary>
        /// <param name="application">The process.</param>
        /// <param name="route">The confirmed application.</param>
        /// <param name="roles">The roles to check.</param>
        /// <returns>Null when nothing changed, otherwise why the application must be left alone.</returns>
        private static ApplicationRouteOutcome? CheckUnchanged(IAudioApplication application, ApplicationRoute route, IEnumerable<RoutedRenderRole> roles)
        {
            foreach (RoutedRenderRole role in roles)
            {
                ApplicationPreference current = ApplicationAnswer.Read(application, role);
                if (!current.IsConfirmed) return ApplicationRouteOutcome.Unreadable;
                if (!current.IsAssignment(route[role])) return ApplicationRouteOutcome.PreferenceChanged;
            }

            return null;
        }

        /// <summary>Finds the processes that are proven to be the recorded program.</summary>
        /// <param name="entry">The recovery information.</param>
        /// <param name="running">The running processes.</param>
        /// <param name="obstacle">What prevents the restoration when none is proven.</param>
        /// <returns>The processes, including the one that was redirected.</returns>
        private List<IAudioApplication> FindProven(ApplicationRecoveryEntry entry, IReadOnlyList<IAudioApplication> running, out ApplicationRestorationObstacle obstacle)
        {
            // The process that was redirected is known for certain. Every other one has to prove that it is the same program.
            List<IAudioApplication> proven = _opened.TryGetValue(entry.Application, out IAudioApplication? opened) ? [opened] : [];
            obstacle = ApplicationRestorationObstacle.NotRunning;
            foreach (IAudioApplication process in running.Where(process => process != opened && process.Identity == entry.Application))
            {
                ApplicationMatch match = entry.Evidence.CompareTo(entry.Application.Kind, process.Evidence);
                if (match is ApplicationMatch.Same or ApplicationMatch.Updated) proven.Add(process);
                else obstacle = match == ApplicationMatch.Replaced ? ApplicationRestorationObstacle.IdentityReplaced : ApplicationRestorationObstacle.IdentityUncertain;
            }

            return proven;
        }

        /// <summary>Resolves the owned roles of one application and records a new obstacle.</summary>
        /// <param name="entry">The recovery information.</param>
        /// <param name="running">The running processes.</param>
        /// <param name="isLater">Whether the output returns only after an interruption or a wait. It only selects the entry in the log.</param>
        /// <param name="cancellationToken">Stops before the next role.</param>
        /// <returns>Null when the application is resolved, otherwise what prevents it.</returns>
        private async Task<ApplicationRestorationObstacle?> RestoreAsync(ApplicationRecoveryEntry entry, IReadOnlyList<IAudioApplication> running, bool isLater, CancellationToken cancellationToken)
        {
            ApplicationRestorationObstacle? obstacle = await RestoreRolesAsync(entry, running, isLater, cancellationToken).ConfigureAwait(false);
            if (obstacle is not ApplicationRestorationObstacle found) _loggedObstacles.Remove(entry.Application);
            else if (!_loggedObstacles.TryGetValue(entry.Application, out ApplicationRestorationObstacle known) || known != found)
            {
                _loggedObstacles[entry.Application] = found;
                bool isDecisionRequired = found is ApplicationRestorationObstacle.IdentityUncertain or ApplicationRestorationObstacle.OwnershipUncertain or ApplicationRestorationObstacle.IdentityReplaced;
                log.Write(isDecisionRequired ? LogEvents.ApplicationDecisionRequired : LogEvents.ApplicationWaiting, entry.DisplayName, found);
            }

            return obstacle;
        }

        /// <summary>Resolves the owned roles of one application and stores the progress after each one.</summary>
        /// <param name="entry">The recovery information.</param>
        /// <param name="running">The running processes.</param>
        /// <param name="isLater">Whether the output returns only after an interruption or a wait.</param>
        /// <param name="cancellationToken">Stops before the next role.</param>
        /// <returns>Null when the application is resolved, otherwise what prevents it.</returns>
        private async Task<ApplicationRestorationObstacle?> RestoreRolesAsync(ApplicationRecoveryEntry entry, IReadOnlyList<IAudioApplication> running, bool isLater, CancellationToken cancellationToken)
        {
            ApplicationAnswer answer = ApplicationAnswer.Ask(FindProven(entry, running, out ApplicationRestorationObstacle unproven));
            if (answer.Process is not IAudioApplication application) return unproven;
            if (answer.State != ApplicationAnswerState.Confirmed) return answer.State == ApplicationAnswerState.NotAnswering ? ApplicationRestorationObstacle.NotAnswering : ApplicationRestorationObstacle.Failed;

            ApplicationRestorationObstacle? obstacle = null;
            bool isRestored = false;
            foreach (RoutedRenderRole role in Roles)
            {
                if (entry[role] is not ApplicationRoleRecovery stored) continue;
                cancellationToken.ThrowIfCancellationRequested();
                bool isOwnershipCertain = stored.TemporaryEndpointId is not null || _observed.Contains((entry.Application, role));
                (ApplicationRestorationObstacle? found, RoleEnd end) = await RestoreAsync(application, entry.DisplayName, role, stored, isOwnershipCertain).ConfigureAwait(false);
                if (found is not null) { obstacle = found; continue; }
                if (end == RoleEnd.Switched) log.Write(isLater ? LogEvents.ApplicationRestoredLater : LogEvents.ApplicationRestored, entry.DisplayName, role, GetName(stored.OriginalEndpointId));
                else LogUnchanged(entry, role, end == RoleEnd.AlreadyOriginal);
                recovery?.Record(entry.Application, role, end == RoleEnd.Kept ? RecoveryOutcome.Kept : RecoveryOutcome.Restored);
                isRestored |= end == RoleEnd.Switched;
                entry = entry.With(role, null);
                // When the progress cannot be stored, the older entry stays. Every later attempt checks the current outputs first.
                TrySave(_state.With(entry));
            }

            if (isRestored && obstacle is null) RestoredCount++;
            Forget(entry);
            return obstacle;
        }

        /// <summary>Records a role that does not have the temporary output anymore although nothing was requested for it.</summary>
        /// <param name="entry">The recovery information.</param>
        /// <param name="role">The role.</param>
        /// <param name="isOriginal">Whether it has the original output.</param>
        private void LogUnchanged(ApplicationRecoveryEntry entry, RoutedRenderRole role, bool isOriginal)
        {
            if (isOriginal) log.Write(LogEvents.ApplicationAlreadyOriginal, entry.DisplayName, role, GetName(entry[role]!.OriginalEndpointId));
            else log.Write(LogEvents.ApplicationOutputKept, entry.DisplayName, role);
        }

        /// <summary>Gives one role its original output back, if it still has the temporary one.</summary>
        /// <param name="application">A process of the application.</param>
        /// <param name="name">The recorded name for the log.</param>
        /// <param name="role">The role.</param>
        /// <param name="stored">The recovery information of the role.</param>
        /// <param name="isOwnershipCertain">
        /// Whether the temporary output can only come from this class. An own temporary output is certain, because nobody selects the virtual endpoint by accident.
        /// </param>
        /// <returns>
        /// Null when the role is resolved, otherwise what prevents the restoration. The second value tells how it was resolved. Another output than the temporary one
        /// resolves it as well.
        /// </returns>
        private async Task<(ApplicationRestorationObstacle? Obstacle, RoleEnd End)> RestoreAsync(IAudioApplication application, string name, RoutedRenderRole role, ApplicationRoleRecovery stored, bool isOwnershipCertain)
        {
            ApplicationPreference current = ApplicationAnswer.Read(application, role);
            if (current.State == ApplicationPreferenceState.ProcessEnded) return (ApplicationRestorationObstacle.NotRunning, default);
            if (current.State == ApplicationPreferenceState.NotAnswering) return (ApplicationRestorationObstacle.NotAnswering, default);
            if (!current.IsConfirmed) return (ApplicationRestorationObstacle.Failed, default);
            if (!current.IsAssignment(stored.TemporaryEndpointId)) return (null, current.IsAssignment(stored.OriginalEndpointId) ? RoleEnd.AlreadyOriginal : RoleEnd.Kept);
            try
            {
                // It is not proven that an application stays audible when a missing device is assigned to it, so the role waits for the device.
                if (!endpoints.IsActive(stored.OriginalEndpointId)) return (ApplicationRestorationObstacle.OutputUnavailable, default);
                // After the check of the device, because a review cannot help before the device returns.
                if (!isOwnershipCertain) return (ApplicationRestorationObstacle.OwnershipUncertain, default);
                application.Assign(role, stored.OriginalEndpointId);
                bool isOriginal = false;
                bool isResolved = await WaitUntilAsync(() =>
                {
                    if (ApplicationAnswer.Read(application, role) is not { IsConfirmed: true } now) return false;
                    isOriginal = now.IsAssignment(stored.OriginalEndpointId);
                    return !now.IsAssignment(stored.TemporaryEndpointId);
                }).ConfigureAwait(false);
                // A third output was assigned at the same moment. It stays, and it is no restoration.
                if (isResolved) return (null, isOriginal ? RoleEnd.Switched : RoleEnd.Kept);
            }
            catch (Exception exception) { log.Write(LogEvents.ApplicationRestoreFailed, name, role, LogEvents.Describe(exception)); }
            return (ApplicationRestorationObstacle.Failed, default);
        }

        /// <summary>Takes the ownership and reads the stored state, unless this instance owns it already.</summary>
        /// <returns>Whether this instance owns the state. An unusable state is moved aside and replaced by an empty one, so it is reported once and blocks nothing.</returns>
        private bool TryOpenState()
        {
            if (_lease is not null) return true;
            IRoutingRecoveryLease? lease = null;
            try
            {
                lease = store.TryAcquire();
                if (lease is null) return false;
                string? content = lease.Read();
                try { _state = content is null ? ApplicationRoutingState.Empty : ApplicationRoutingState.Parse(content); }
                catch (InvalidDataException)
                {
                    lease.Quarantine();
                    recovery?.MarkLost();
                    log.Write(LogEvents.ApplicationRecoveryLost);
                    (_state, HasLostRecovery) = (ApplicationRoutingState.Empty, true);
                }

                _lease = lease;
                return true;
            }
            catch (Exception exception)
            {
                lease?.Dispose();
                log.Write(LogEvents.ApplicationRecoveryFailed, exception);
                return false;
            }
        }

        /// <summary>Ends the ownership. The stored state stays.</summary>
        private void CloseState()
        {
            _lease?.Dispose();
            (_lease, _state) = (null, ApplicationRoutingState.Empty);
        }

        /// <summary>Stores a new state. The state in memory changes only together with the stored one.</summary>
        /// <param name="state">The new state.</param>
        /// <returns>Whether it was stored.</returns>
        private bool TrySave(ApplicationRoutingState state)
        {
            try
            {
                if (state.Entries.Count == 0) _lease!.Clear();
                else _lease!.Write(state.Serialize());
                _state = state;
                return true;
            }
            catch (Exception exception)
            {
                log.Write(LogEvents.ApplicationRecoveryFailed, exception);
                return false;
            }
        }

        /// <summary>Finds the running processes of applications without exceptions. They need no audio session, because the system can answer without one.</summary>
        /// <param name="wanted">The applications.</param>
        /// <returns>The processes, or nothing after an error.</returns>
        private IReadOnlyList<IAudioApplication> FindRunning(IEnumerable<ApplicationIdentity> wanted)
        {
            try { return applications.FindProcesses([.. wanted]); }
            catch (Exception exception)
            {
                log.Write(LogEvents.ApplicationsUnreadable, LogOperation.RunningApplications, LogEvents.Describe(exception));
                return [];
            }
        }

        /// <summary>Forgets what is known in memory about the resolved roles of an application, so a later entry of another run starts without it.</summary>
        /// <param name="entry">What is left to restore.</param>
        private void Forget(ApplicationRecoveryEntry entry)
        {
            foreach (RoutedRenderRole role in Roles.Where(role => entry[role] is null)) _observed.Remove((entry.Application, role));
            if (!entry.IsResolved) return;
            _redirected.Remove(entry.Application);
            Close(entry.Application);
        }

        /// <summary>Keeps a process open until its application is restored.</summary>
        /// <param name="application">The process.</param>
        private void Keep(IAudioApplication application)
        {
            Close(application.Identity);
            _opened[application.Identity] = application;
        }

        /// <summary>Closes the kept process of an application, if there is one.</summary>
        /// <param name="application">The application.</param>
        private void Close(ApplicationIdentity application)
        {
            if (_opened.Remove(application, out IAudioApplication? opened)) opened.Dispose();
        }

        /// <summary>Closes the processes of one enumeration.</summary>
        /// <param name="processes">The processes.</param>
        /// <param name="keepOpened">Whether to leave those open that are kept for their restoration.</param>
        private void Release(IReadOnlyList<IAudioApplication> processes, bool keepOpened = true)
        {
            foreach (IAudioApplication process in processes)
                if (!keepOpened || !_opened.ContainsValue(process)) process.Dispose();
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

        /// <summary>How a role without an obstacle was resolved.</summary>
        private enum RoleEnd
        {
            /// <summary>It has another output, which stays.</summary>
            Kept,

            /// <summary>It had the original output already.</summary>
            AlreadyOriginal,

            /// <summary>This class switched it to the original output.</summary>
            Switched,
        }
    }
}
