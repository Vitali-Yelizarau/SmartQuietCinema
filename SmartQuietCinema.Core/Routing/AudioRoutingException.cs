namespace SmartQuietCinema.Core.Routing
{
    /// <summary>
    /// Reports that the virtual audio device cannot be used, or that the default outputs of the operating system could not be taken over or restored.
    /// </summary>
    /// <param name="failure">The reason shown to the user.</param>
    /// <param name="message">Technical details for diagnostics.</param>
    /// <param name="innerException">The platform error, when one exists.</param>
    /// <param name="detail">A value the UI can insert into its localized message, or null.</param>
    public sealed class AudioRoutingException(AudioProcessingFailure failure, string message, Exception? innerException = null, string? detail = null) : InvalidOperationException(message, innerException)
    {
        /// <summary>Gets the reason in a form the UI can localize.</summary>
        public AudioProcessingFailure Failure { get; } = failure;

        /// <summary>
        /// Gets a value that reads the same in every language, for example the names of applications, or null. The exception message itself is
        /// English and belongs only into the diagnostic log.
        /// </summary>
        public string? Detail { get; } = detail;
    }
}
