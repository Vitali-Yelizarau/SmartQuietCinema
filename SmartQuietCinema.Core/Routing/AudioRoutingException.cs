namespace SmartQuietCinema.Core.Routing
{
    /// <summary>
    /// Reports that the virtual audio device cannot be used, or that the default outputs of the operating system could not be taken over or restored.
    /// </summary>
    /// <param name="failure">The reason shown to the user.</param>
    /// <param name="message">Technical details for diagnostics.</param>
    /// <param name="innerException">The platform error, when one exists.</param>
    public sealed class AudioRoutingException(AudioProcessingFailure failure, string message, Exception? innerException = null) : InvalidOperationException(message, innerException)
    {
        /// <summary>Gets the reason in a form the UI can localize.</summary>
        public AudioProcessingFailure Failure { get; } = failure;
    }
}
