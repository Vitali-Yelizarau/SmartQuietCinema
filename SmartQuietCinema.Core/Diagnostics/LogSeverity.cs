namespace SmartQuietCinema.Core.Diagnostics
{
    /// <summary>How serious a log entry is. The log writes the identifier of <see cref="LogSeverityNames"/>, which is the same in every language.</summary>
    public enum LogSeverity
    {
        /// <summary>A normal event.</summary>
        Information,

        /// <summary>Something did not work as intended, but the application handles it, or waits for a device or for the user.</summary>
        Warning,

        /// <summary>An operation failed.</summary>
        Error,

        /// <summary>The application ends because of an error that nobody handled.</summary>
        Fatal,
    }

    /// <summary>The identifiers of the severities in the log file. Scripts search for them, so they must not change.</summary>
    public static class LogSeverityNames
    {
        /// <summary>Gets the identifier of a severity.</summary>
        /// <param name="severity">The severity.</param>
        /// <returns>Three letters.</returns>
        public static string GetIdentifier(this LogSeverity severity) => severity switch
        {
            LogSeverity.Information => "INF",
            LogSeverity.Warning => "WRN",
            LogSeverity.Error => "ERR",
            _ => "FTL",
        };
    }
}
