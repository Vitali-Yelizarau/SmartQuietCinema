using System.Globalization;

namespace SmartQuietCinema.Core.Interfaces
{
    /// <summary>Supplies the localized texts of log entries, so the log does not depend on the resources and the supported languages of the user interface.</summary>
    public interface ILogTextSource
    {
        /// <summary>Gets the language selected at this moment. It is read for every entry, so a change applies to the next one.</summary>
        CultureInfo Culture { get; }

        /// <summary>Gets the text of an event or of a code in exactly one language, without a fallback.</summary>
        /// <param name="key">The identifier of the event, or the result of <see cref="Diagnostics.LogEvents.GetTextKey"/>.</param>
        /// <param name="culture">The language, or the invariant culture for English.</param>
        /// <returns>The composite format string, or null when this language does not have it.</returns>
        string? FindText(string key, CultureInfo culture);
    }
}
