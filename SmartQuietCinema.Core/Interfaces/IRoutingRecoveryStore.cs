namespace SmartQuietCinema.Core.Interfaces
{
    /// <summary>Per-user storage of the routing recovery state, shared by all application instances of that user.</summary>
    public interface IRoutingRecoveryStore
    {
        /// <summary>Tries to become the only instance that may change the default outputs and the recovery state.</summary>
        /// <returns>The ownership, or null when another running instance holds it. The caller must dispose it.</returns>
        IRoutingRecoveryLease? TryAcquire();
    }

    /// <summary>
    /// Exclusive ownership of the recovery state. Disposing it ends the ownership and keeps the stored state. The operating system must
    /// also end the ownership when the process dies, so a crash cannot block the next start.
    /// </summary>
    public interface IRoutingRecoveryLease : IDisposable
    {
        /// <summary>Reads the stored state.</summary>
        /// <returns>The stored text, or null when nothing is stored.</returns>
        string? Read();

        /// <summary>Replaces the stored state atomically: after a crash either the previous or the new text is stored, never a part of one.</summary>
        /// <param name="content">The new text.</param>
        void Write(string content);

        /// <summary>Removes the stored state. Has no effect when nothing is stored.</summary>
        void Clear();

        /// <summary>Moves unusable content aside, so it stays available for inspection and no longer blocks a new activation.</summary>
        /// <returns>Where the content was kept.</returns>
        string Quarantine();
    }
}
