namespace SmartQuietCinema.Core.Interfaces
{
    /// <summary>
    /// Keeps technical details that the user interface does not show. The interface explains a problem in the language of the user; the original
    /// error text, which is often English, goes here.
    /// </summary>
    public interface IDiagnosticLog
    {
        /// <summary>Adds an entry. Never throws, but can write to a file, so it must not be called from an audio callback.</summary>
        /// <param name="message">What happened, in English.</param>
        /// <param name="error">The error with its technical details, when one exists.</param>
        void Write(string message, Exception? error = null);
    }
}
