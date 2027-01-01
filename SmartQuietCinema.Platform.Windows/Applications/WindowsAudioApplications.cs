using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Platform.Windows.Applications
{
    /// <summary>Creates the application search for the real computer.</summary>
    public static class WindowsAudioApplications
    {
        /// <summary>
        /// Creates the search. Without a supported Windows interface it still works, and every output is reported as unsupported, so nothing is offered or changed.
        /// </summary>
        /// <param name="endpoints">Tells whether an endpoint is active.</param>
        /// <param name="log">Receives failures without names of applications.</param>
        /// <returns>The search.</returns>
        public static WindowsAudioApplicationSource Create(IDefaultRenderEndpoints endpoints, IDiagnosticLog log)
            => new(new WindowsAudioSessions(), new WindowsProcesses(), new AudioPolicyConfigClient(), endpoints, (uint)Environment.ProcessId, log);
    }
}
