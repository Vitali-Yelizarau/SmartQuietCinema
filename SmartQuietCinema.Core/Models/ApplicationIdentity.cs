namespace SmartQuietCinema.Core.Models
{
    /// <summary>How the operating system recognizes an application when it stores an output for it.</summary>
    public enum ApplicationKind
    {
        /// <summary>A desktop application, recognized by the full path of its executable.</summary>
        Desktop,

        /// <summary>A packaged application, recognized by its application user model ID.</summary>
        Packaged,
    }

    /// <summary>
    /// Identifies an application the way the operating system does. All processes of one executable share an identity and therefore one stored output, and
    /// files with the same name in different folders do not. It does not say whether the program behind it is still the same: see <see cref="ApplicationEvidence"/>.
    /// </summary>
    /// <param name="Kind">The kind of application.</param>
    /// <param name="Key">The executable path or the application user model ID. Compared without case. It can contain the name of the user, so it must not be logged.</param>
    public sealed record ApplicationIdentity(ApplicationKind Kind, string Key)
    {
        /// <summary>Compares two identities the way Windows compares paths and package names.</summary>
        /// <param name="other">The other identity, or null.</param>
        /// <returns>Whether both name the same application.</returns>
        public bool Equals(ApplicationIdentity? other) => other is not null && Kind == other.Kind && string.Equals(Key, other.Key, StringComparison.OrdinalIgnoreCase);

        /// <summary>Calculates a hash code that fits <see cref="Equals(ApplicationIdentity?)"/>.</summary>
        /// <returns>The hash code.</returns>
        public override int GetHashCode() => HashCode.Combine(Kind, StringComparer.OrdinalIgnoreCase.GetHashCode(Key));

        /// <summary>Describes the identity without its key, so that it cannot reach a log or an error message by accident.</summary>
        /// <returns>The kind of application.</returns>
        public override string ToString() => $"{Kind} application";
    }

    /// <summary>How sure it is that an identity still stands for the program that was recorded earlier.</summary>
    public enum ApplicationMatch
    {
        /// <summary>The program is the recorded one.</summary>
        Same,

        /// <summary>The file changed, but its verified publisher and its product did not: a normal update.</summary>
        Updated,

        /// <summary>The file changed, and nothing proves that it is still the same product. Only the user can decide.</summary>
        Uncertain,

        /// <summary>The file now comes from another verified publisher, so it is a different program at the same path.</summary>
        Replaced,
    }

    /// <summary>
    /// What is known about the program behind an identity. The identity of a desktop application is only a path, and another program can be installed there
    /// later. An old output must not be assigned to it.
    /// </summary>
    /// <param name="FileStamp">An opaque text that changes with the content of the executable, or null when it could not be read.</param>
    /// <param name="Publisher">The verified signer of the executable as an opaque text, or null for an unsigned or unverified file. An unverified name must not be given here.</param>
    /// <param name="Product">The product name of the executable, or null. It is not protected and counts only together with the publisher.</param>
    public sealed record ApplicationEvidence(string? FileStamp, string? Publisher = null, string? Product = null)
    {
        /// <summary>Compares recorded evidence with the current one of the same identity.</summary>
        /// <param name="kind">The kind of application. The ID of a packaged application contains its publisher, so it needs no other evidence.</param>
        /// <param name="current">The current evidence.</param>
        /// <returns>The result. Missing evidence never counts as a match.</returns>
        public ApplicationMatch CompareTo(ApplicationKind kind, ApplicationEvidence current)
        {
            ArgumentNullException.ThrowIfNull(current);
            if (kind == ApplicationKind.Packaged || (FileStamp is not null && FileStamp == current.FileStamp)) return ApplicationMatch.Same;
            if (Publisher is null || current.Publisher is null) return ApplicationMatch.Uncertain;
            if (Publisher != current.Publisher) return ApplicationMatch.Replaced;
            return Product is not null && Product == current.Product ? ApplicationMatch.Updated : ApplicationMatch.Uncertain;
        }

        /// <summary>Checks whether an earlier decision about the program may still be used without asking the user.</summary>
        /// <param name="kind">The kind of application.</param>
        /// <param name="current">The current evidence.</param>
        /// <returns>Whether the program is the same or a normal update of it.</returns>
        public bool IsReliableFor(ApplicationKind kind, ApplicationEvidence current) => CompareTo(kind, current) is ApplicationMatch.Same or ApplicationMatch.Updated;
    }

    /// <summary>
    /// Observed facts which indicate that an application is used for conversations. None of them is a program name, because names are neither complete nor
    /// reliable. The facts only prevent an automatic selection; the user can still select the application.
    /// </summary>
    [Flags]
    public enum CommunicationEvidence
    {
        /// <summary>Every fact was checked and none applies.</summary>
        None = 0,

        /// <summary>The application has an open recording stream.</summary>
        Recording = 1,

        /// <summary>A recording device is explicitly assigned to the application.</summary>
        RecordingAssignment = 2,

        /// <summary>An output is explicitly assigned to the application for the communications role.</summary>
        CommunicationsAssignment = 4,

        /// <summary>At least one fact could not be checked.</summary>
        Unknown = 8,
    }
}
