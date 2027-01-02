namespace SmartQuietCinema.Core.Interfaces
{
    /// <summary>Shows the folder of the application log in the file manager of the system.</summary>
    public interface IDiagnosticLogFolder
    {
        /// <summary>
        /// Opens the folder and creates it first if necessary. Must be called only because the user asked for it. An error is written to the log.
        /// </summary>
        /// <returns>Whether the system accepted the request.</returns>
        bool TryOpen();
    }
}
