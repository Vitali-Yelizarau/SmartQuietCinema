using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Core.Routing
{
    /// <summary>The result of looking for outputs that an earlier run of the application left changed.</summary>
    /// <param name="RestoredOutputs">How many roles of Windows have their original device again, whether this application switched them or they had it already.</param>
    /// <param name="SwitchedOutputs">How many of these roles this application switched itself just now.</param>
    /// <param name="RestoredApplications">How many applications this application switched back to an output of their own just now, with nothing left to do for them.</param>
    /// <param name="PendingOutputs">How many roles of Windows still wait for their original device or were rejected.</param>
    /// <param name="PendingApplications">How many applications still wait for their own output.</param>
    /// <param name="Failure">Why stored information could not be used, or null.</param>
    /// <param name="HasLostApplications">Whether stored information about applications was damaged.</param>
    /// <param name="KeptOutputs">How many roles of Windows keep another device than the original one, which the user or anything else has selected. Nothing waits for them.</param>
    /// <remarks>An application with another output than the original one is neither restored nor pending, because that output stays.</remarks>
    public sealed record RecoveryReport(int RestoredOutputs, int SwitchedOutputs, int RestoredApplications, int PendingOutputs, int PendingApplications, AudioProcessingFailure? Failure = null, bool HasLostApplications = false, int KeptOutputs = 0)
    {
        /// <summary>Gets whether this application gave something its original output back.</summary>
        public bool IsAnythingRestored => SwitchedOutputs + RestoredApplications > 0;

        /// <summary>Gets whether something is left to do, or whether it is not known what is left.</summary>
        public bool IsIncomplete => PendingOutputs + PendingApplications > 0 || Failure is not null || HasLostApplications;

        /// <summary>
        /// Gets whether the recovery has ended, but only a part of the roles of Windows has its original device. Not when nothing was restored: then somebody had selected every output
        /// before, and there was nothing to do.
        /// </summary>
        public bool IsPartial => !IsIncomplete && IsAnythingRestored && KeptOutputs > 0;

        /// <summary>
        /// Records the summary. It never calls an incomplete or a partial recovery complete, and it names own changes separately from roles that had their original output already.
        /// </summary>
        /// <param name="log">The log.</param>
        /// <param name="result">The ended assignments, for a partial recovery.</param>
        internal void WriteTo(IDiagnosticLog log, (int Restored, int Kept, int Abandoned) result)
        {
            if (IsIncomplete) log.Write(LogEvents.RecoveryIncomplete, PendingOutputs, PendingApplications);
            else if (IsPartial) log.Write(LogEvents.RecoveryEnded, result.Restored, result.Kept, result.Abandoned);
            else if (IsAnythingRestored) log.Write(LogEvents.RecoveryCompleted, RestoredOutputs, RestoredApplications, SwitchedOutputs);
            else log.Write(LogEvents.NothingToRecover);
        }
    }
}
