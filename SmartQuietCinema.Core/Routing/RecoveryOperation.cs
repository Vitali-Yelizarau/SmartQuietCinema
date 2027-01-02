using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;

namespace SmartQuietCinema.Core.Routing
{
    /// <summary>How the restoration of one assignment ended.</summary>
    internal enum RecoveryOutcome
    {
        /// <summary>The original output is in use again, whoever selected it.</summary>
        Restored,

        /// <summary>Another output was found or selected, and it stays.</summary>
        Kept,

        /// <summary>The user gave the restoration up. The output did not change.</summary>
        Abandoned,
    }

    /// <summary>
    /// Recognizes the end of a recovery that could not be completed at once, and records it exactly once. An assignment is one role of Windows or of one application.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It only observes: no decision about an output depends on it, and it is not stored. After a restart the next recovery begins with the stored assignments, and its
    /// summary at the start reports the end if nothing is left then.
    /// </para>
    /// <para>Not thread-safe: <see cref="AudioProcessingController"/> and <see cref="ApplicationProcessing"/> use it while holding the lifecycle semaphore.</para>
    /// </remarks>
    /// <param name="log">Receives the end.</param>
    internal sealed class RecoveryOperation(IDiagnosticLog log)
    {
        // A null application is Windows itself.
        private readonly Dictionary<(ApplicationIdentity? Application, RoutedRenderRole Role), RecoveryOutcome> _outcomes = [];
        private readonly HashSet<RoutedRenderRole> _pendingRoles = [];
        private readonly HashSet<ApplicationIdentity> _pendingApplications = [];
        private bool _isLost;

        /// <summary>Gets how the assignments of the last attempt ended that left nothing behind: with their original output, with another one, and given up by the user.</summary>
        public (int Restored, int Kept, int Abandoned) LastResult { get; private set; }

        /// <summary>Gets whether an earlier attempt has left something behind.</summary>
        public bool IsOpen { get; private set; }

        /// <summary>
        /// Notes the end of one assignment. While the operation is open, only assignments count that it still waits for: others belong to processing that the user has
        /// started meanwhile.
        /// </summary>
        /// <param name="application">The application, or null for Windows.</param>
        /// <param name="role">The role.</param>
        /// <param name="outcome">How it ended.</param>
        public void Record(ApplicationIdentity? application, RoutedRenderRole role, RecoveryOutcome outcome)
        {
            if (IsOpen && !(application is null ? _pendingRoles.Contains(role) : _pendingApplications.Contains(application))) return;
            _outcomes[(application, role)] = outcome;
        }

        /// <summary>Notes that stored information was unusable, so it is not known whether everything was restored.</summary>
        public void MarkLost() => _isLost = true;

        /// <summary>Compares what is left after an attempt. Must only be called while no output is redirected.</summary>
        /// <param name="isPending">Whether anything is left.</param>
        /// <param name="roles">The roles of Windows that are left.</param>
        /// <param name="applications">The applications that are left.</param>
        public void Settle(bool isPending, IEnumerable<RoutedRenderRole> roles, IEnumerable<ApplicationIdentity> applications)
        {
            _pendingRoles.Clear();
            _pendingApplications.Clear();
            if (isPending)
            {
                _pendingRoles.UnionWith(roles);
                _pendingApplications.UnionWith(applications);
                IsOpen = true;
                return;
            }

            bool wasOpen = IsOpen;
            bool isComplete = !_isLost && _outcomes.Values.All(outcome => outcome == RecoveryOutcome.Restored);
            LastResult = (Count(RecoveryOutcome.Restored), Count(RecoveryOutcome.Kept), Count(RecoveryOutcome.Abandoned));
            // First, so nothing can report the same end again.
            (IsOpen, _isLost) = (false, false);
            _outcomes.Clear();
            if (!wasOpen) return;
            if (isComplete) log.Write(LogEvents.RecoveryFinished);
            else log.Write(LogEvents.RecoveryEnded, LastResult.Restored, LastResult.Kept, LastResult.Abandoned);
        }

        /// <summary>Counts the assignments with an outcome.</summary>
        /// <param name="outcome">The outcome.</param>
        /// <returns>The number.</returns>
        private int Count(RecoveryOutcome outcome) => _outcomes.Values.Count(value => value == outcome);
    }
}
