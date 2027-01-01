using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;

namespace SmartQuietCinema.Platform.Windows.Applications
{
    /// <summary>
    /// Finds applications with audio through the audio sessions of Windows and opens their processes. It opens no audio stream and needs no administrator
    /// rights. Nothing about the applications is stored or logged here.
    /// </summary>
    /// <remarks>Not intended for an audio thread: it opens processes and can take some milliseconds.</remarks>
    public sealed class WindowsAudioApplicationSource : IAudioApplicationSource
    {
        private readonly IWindowsAudioSessions _sessions;
        private readonly IWindowsProcesses _processes;
        private readonly IAudioPolicyConfig _policy;
        private readonly IDefaultRenderEndpoints _endpoints;
        private readonly IDiagnosticLog _log;
        private readonly uint _ownProcessId;

        /// <summary>Combines the sources. The public way is <c>WindowsAudioApplications.Create</c>; tests supply simulated parts.</summary>
        /// <param name="sessions">The audio sessions.</param>
        /// <param name="processes">The processes.</param>
        /// <param name="policy">The stored outputs.</param>
        /// <param name="endpoints">Tells whether an endpoint is active. Nothing is changed through it.</param>
        /// <param name="ownProcessId">The process of SmartQuietCinema, which is never listed.</param>
        /// <param name="log">Receives failures without names of applications.</param>
        internal WindowsAudioApplicationSource(IWindowsAudioSessions sessions, IWindowsProcesses processes, IAudioPolicyConfig policy, IDefaultRenderEndpoints endpoints, uint ownProcessId, IDiagnosticLog log)
            => (_sessions, _processes, _policy, _endpoints, _ownProcessId, _log) = (sessions, processes, policy, endpoints, ownProcessId, log);

        /// <inheritdoc />
        public IReadOnlyList<IAudioApplication> FindApplications()
        {
            uint[] ids = [.. _sessions.Read(isRecording: false).Select(session => session.ProcessId).Distinct()];
            List<IWindowsProcess> opened = Open(ids, _ => true);
            if (opened.Count < ids.Count(IsForeign)) _log.Write($"{ids.Count(IsForeign) - opened.Count} processes with audio ended or could not be recognized.");
            return Build(opened, requireSession: true);
        }

        /// <inheritdoc />
        public IReadOnlyList<IAudioApplication> FindProcesses(IReadOnlyCollection<ApplicationIdentity> applications)
        {
            ArgumentNullException.ThrowIfNull(applications);
            if (applications.Count == 0) return [];
            HashSet<ApplicationIdentity> wanted = [.. applications];
            return Build(Open(_processes.FindIds(), process => wanted.Contains(process.Identity)), requireSession: false);
        }

        /// <summary>Adds the sessions to open processes.</summary>
        /// <param name="opened">The processes. This method takes the responsibility for all of them.</param>
        /// <param name="requireSession">Whether a process without a playback session is left out.</param>
        /// <returns>The applications.</returns>
        private IReadOnlyList<IAudioApplication> Build(List<IWindowsProcess> opened, bool requireSession)
        {
            if (opened.Count == 0) return [];
            try
            {
                // Read while the processes are open: only now a process ID is certain to stand for the opened program, and not for one that ended before.
                ILookup<uint, ApplicationSession> sessions = ReadSessions(isRequired: requireSession);
                var recording = new Lazy<Func<ApplicationIdentity, CommunicationEvidence>>(FindRecording);
                List<IAudioApplication> result = [];
                foreach (IWindowsProcess process in opened)
                {
                    if (requireSession && !sessions.Contains(process.Id)) { process.Dispose(); continue; }
                    result.Add(new WindowsAudioApplication(process, [.. sessions[process.Id]], () => recording.Value(process.Identity), _policy, _endpoints.IsActive));
                }

                return result;
            }
            catch
            {
                foreach (IWindowsProcess process in opened) process.Dispose();
                throw;
            }
        }

        /// <summary>Reads the playback sessions.</summary>
        /// <param name="isRequired">Whether an error is passed on. A restoration does not depend on sessions, so it continues without them.</param>
        /// <returns>The sessions of every process.</returns>
        private ILookup<uint, ApplicationSession> ReadSessions(bool isRequired)
        {
            IReadOnlyList<ProcessSession> sessions = [];
            try { sessions = _sessions.Read(isRecording: false); }
            catch (Exception exception) when (!isRequired) { _log.Write($"The audio sessions could not be read: {exception.GetType().Name} 0x{exception.HResult:X8}."); }
            return sessions.ToLookup(session => session.ProcessId, session => new ApplicationSession(session.EndpointId, session.IsActive));
        }

        /// <summary>Finds the applications with a recording session. Any process of an application counts, because a browser records and plays in different ones.</summary>
        /// <returns>The sign for an application. It is unknown for all of them when the sessions could not be read.</returns>
        private Func<ApplicationIdentity, CommunicationEvidence> FindRecording()
        {
            try
            {
                List<IWindowsProcess> recording = Open([.. _sessions.Read(isRecording: true).Select(session => session.ProcessId).Distinct()], _ => true);
                HashSet<ApplicationIdentity> applications = [.. recording.Select(process => process.Identity)];
                foreach (IWindowsProcess process in recording) process.Dispose();
                return identity => applications.Contains(identity) ? CommunicationEvidence.Recording : CommunicationEvidence.None;
            }
            catch (Exception exception)
            {
                _log.Write($"The recording sessions could not be read: {exception.GetType().Name} 0x{exception.HResult:X8}.");
                return _ => CommunicationEvidence.Unknown;
            }
        }

        /// <summary>Opens the wanted processes and closes the others again.</summary>
        /// <param name="ids">The process IDs.</param>
        /// <param name="isWanted">Decides after the identity is known.</param>
        /// <returns>The open processes.</returns>
        private List<IWindowsProcess> Open(IReadOnlyList<uint> ids, Func<IWindowsProcess, bool> isWanted)
        {
            List<IWindowsProcess> opened = [];
            try
            {
                foreach (uint id in ids.Where(IsForeign))
                {
                    if (_processes.TryOpen(id) is not IWindowsProcess process) continue;
                    if (isWanted(process)) opened.Add(process);
                    else process.Dispose();
                }

                return opened;
            }
            catch
            {
                foreach (IWindowsProcess process in opened) process.Dispose();
                throw;
            }
        }

        /// <summary>Checks for a process that may be examined. Zero belongs to no application.</summary>
        private bool IsForeign(uint processId) => processId != 0 && processId != _ownProcessId;
    }
}
