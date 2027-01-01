using SmartQuietCinema.Core.Models;

namespace SmartQuietCinema.Core.Interfaces
{
    /// <summary>Finds the applications that play audio, without exposing a platform audio API.</summary>
    public interface IAudioApplicationSource
    {
        /// <summary>
        /// Finds the processes that have a playback stream now. System sounds and SmartQuietCinema itself are left out. Opens no audio stream and changes nothing.
        /// </summary>
        /// <returns>The processes, several for an application with several processes. The caller must dispose every one of them.</returns>
        IReadOnlyList<IAudioApplication> FindApplications();

        /// <summary>
        /// Finds all running processes of certain applications, whether or not they have a playback stream. A restoration uses it, because the stored output can
        /// be readable before the first sound. Opens no audio stream and changes nothing.
        /// </summary>
        /// <param name="applications">The applications. Processes of others are neither returned nor examined further.</param>
        /// <returns>The processes. Most helpers of an application cannot answer for it. The caller must dispose every one of them.</returns>
        IReadOnlyList<IAudioApplication> FindProcesses(IReadOnlyCollection<ApplicationIdentity> applications);
    }

    /// <summary>
    /// One running process of an application. While the object exists, the system must not give its process ID to another program, so every call concerns
    /// the process that was identified.
    /// </summary>
    public interface IAudioApplication : IDisposable
    {
        /// <summary>Gets the identity under which the system stores the output.</summary>
        ApplicationIdentity Identity { get; }

        /// <summary>Gets what is known about the program. It is read once, when it is needed for the first time.</summary>
        ApplicationEvidence Evidence { get; }

        /// <summary>Gets the name for the user interface. It must not be used to recognize an application.</summary>
        string DisplayName { get; }

        /// <summary>Gets the audio sessions of the process at the time of the search, on all outputs. Empty when it has none.</summary>
        IReadOnlyList<ApplicationSession> Sessions { get; }

        /// <summary>Gets the observed signs of a conversation.</summary>
        CommunicationEvidence Communication { get; }

        /// <summary>Reads the stored output. Every call queries the system again.</summary>
        /// <param name="role">The role.</param>
        /// <returns>The result. Every failure is reported as its own state; an empty answer may count as the default output only when the call succeeded and that meaning is verified.</returns>
        ApplicationPreference Read(RoutedRenderRole role);

        /// <summary>Asks the system to store another output for the application, which applies to all of its processes.</summary>
        /// <param name="role">The role. The communications role cannot be requested.</param>
        /// <param name="endpointId">The opaque ID of a render endpoint, or null for the default output of the system.</param>
        /// <remarks>
        /// Returning without an exception means only that the system accepted the request. Callers must confirm the result with <see cref="Read"/>. The
        /// system has no operation that compares and writes at once, so a change by another program directly before the call can be overwritten.
        /// </remarks>
        void Assign(RoutedRenderRole role, string? endpointId);
    }
}
