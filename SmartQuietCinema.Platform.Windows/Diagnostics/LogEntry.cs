using System.Globalization;
using SmartQuietCinema.Core.Diagnostics;

namespace SmartQuietCinema.Platform.Windows.Diagnostics
{
    /// <summary>
    /// A recorded event before its text is built. The time and the language are those of the event, so a slow disk changes neither of them.
    /// </summary>
    /// <param name="Event">The event.</param>
    /// <param name="Error">The error, or null.</param>
    /// <param name="Arguments">The values for the text.</param>
    /// <param name="Time">The local time with its offset.</param>
    /// <param name="Culture">The language that was selected at that moment.</param>
    internal sealed record LogEntry(LogEvent Event, Exception? Error, object?[] Arguments, DateTimeOffset Time, CultureInfo Culture)
    {
        /// <summary>Gets the day of the entry in the local calendar. Every log file contains one day.</summary>
        public DateOnly Day => DateOnly.FromDateTime(Time.DateTime);
    }
}
