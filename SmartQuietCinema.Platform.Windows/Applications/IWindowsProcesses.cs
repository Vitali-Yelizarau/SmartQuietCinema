using SmartQuietCinema.Core.Models;

namespace SmartQuietCinema.Platform.Windows.Applications
{
    /// <summary>One audio session of Windows.</summary>
    /// <param name="ProcessId">The process that owns it.</param>
    /// <param name="EndpointId">The ID of its endpoint.</param>
    /// <param name="IsActive">Whether a stream runs.</param>
    internal readonly record struct ProcessSession(uint ProcessId, string EndpointId, bool IsActive);

    /// <summary>Lists audio sessions without opening a stream.</summary>
    internal interface IWindowsAudioSessions
    {
        /// <summary>Lists the sessions on all active endpoints. The system sounds and expired sessions are left out.</summary>
        /// <param name="isRecording">Whether to list recording sessions instead of playback sessions.</param>
        /// <returns>The sessions, several for one process when it uses several endpoints.</returns>
        IReadOnlyList<ProcessSession> Read(bool isRecording);
    }

    /// <summary>Finds and opens processes.</summary>
    internal interface IWindowsProcesses
    {
        /// <summary>Lists the IDs of all running processes. An ID can belong to another program as soon as its process ends.</summary>
        /// <returns>The IDs.</returns>
        IReadOnlyList<uint> FindIds();

        /// <summary>Opens a process. Until it is disposed, Windows gives its ID to no other one.</summary>
        /// <param name="processId">The ID.</param>
        /// <returns>The process, or null when it ended, is not accessible or belongs to no clearly recognizable application.</returns>
        IWindowsProcess? TryOpen(uint processId);
    }

    /// <summary>An open process. All properties were or are read through the open handle, never through the ID alone.</summary>
    internal interface IWindowsProcess : IDisposable
    {
        /// <summary>Gets the ID.</summary>
        uint Id { get; }

        /// <summary>Gets the application under which Windows stores the output.</summary>
        ApplicationIdentity Identity { get; }

        /// <summary>Gets whether the process has ended.</summary>
        bool HasExited { get; }

        /// <summary>Reads the name for the user.</summary>
        /// <returns>The name.</returns>
        string ReadDisplayName();

        /// <summary>Reads what is known about the program file. This can take a noticeable time, because a signature is checked.</summary>
        /// <returns>The evidence. Unreadable parts are null.</returns>
        ApplicationEvidence ReadEvidence();
    }
}
