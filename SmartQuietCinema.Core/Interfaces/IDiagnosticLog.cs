using SmartQuietCinema.Core.Diagnostics;

namespace SmartQuietCinema.Core.Interfaces
{
    /// <summary>
    /// Records what the application did and the technical details that the user interface does not show. The text of an entry is localized; its identifier, its
    /// severity and the details of an error are not.
    /// </summary>
    /// <remarks>
    /// Neither method waits for a file or throws. They allocate memory, so they must nevertheless not be called from an audio callback. Arguments must not contain
    /// audio content, paths, window titles or the names of applications that the user did not select.
    /// </remarks>
    public interface IDiagnosticLog
    {
        /// <summary>Adds an entry about an error.</summary>
        /// <param name="logEvent">The event from <see cref="LogEvents"/>.</param>
        /// <param name="error">The error, or null when none exists. Its type, code, message and stack trace are written without a translation.</param>
        /// <param name="arguments">The values for the text, in the order that <see cref="LogEvents"/> describes.</param>
        void Write(LogEvent logEvent, Exception? error, params object?[] arguments);

        /// <summary>Adds an entry.</summary>
        /// <param name="logEvent">The event from <see cref="LogEvents"/>.</param>
        /// <param name="arguments">The values for the text, in the order that <see cref="LogEvents"/> describes.</param>
        void Write(LogEvent logEvent, params object?[] arguments) => Write(logEvent, error: null, arguments);
    }
}
