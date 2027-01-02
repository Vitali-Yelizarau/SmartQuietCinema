using System.Globalization;
using System.Text;
using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Platform.Windows.Diagnostics
{
    /// <summary>
    /// Builds the text of log entries. Every entry begins on a new line with "time [severity] [identifier] text". The details of an error follow on indented lines,
    /// so a script can tell them from the next entry. An event with named values ends with them in the form {name="value"; name="value"}, which is the same in every
    /// language.
    /// </summary>
    /// <param name="texts">The localized texts.</param>
    /// <param name="privacy">Removes private information.</param>
    internal sealed class LogEntryFormatter(ILogTextSource texts, LogPrivacy privacy)
    {
        /// <summary>ISO 8601 with milliseconds and the offset from UTC, so the time is unambiguous also when the clocks change.</summary>
        private const string TimeFormat = "yyyy-MM-ddTHH:mm:ss.fffzzz";

        /// <summary>
        /// Longest description of an error in characters. It covers long stack traces with several inner errors, and keeps every entry much smaller than a log file.
        /// </summary>
        private const int MaximumDetailsLength = 16 * 1024;

        /// <summary>Longest inserted text in characters. Names of devices and applications are much shorter.</summary>
        private const int MaximumArgumentLength = 256;

        private const string Indentation = "    ";
        private const string TruncationMark = "[...]";

        /// <summary>Builds one entry.</summary>
        /// <param name="entry">The entry.</param>
        /// <returns>One or more complete lines.</returns>
        public string Format(LogEntry entry)
        {
            var text = new StringBuilder();
            text.Append(CultureInfo.InvariantCulture, $"{entry.Time.ToString(TimeFormat, CultureInfo.InvariantCulture)} [{entry.Event.Severity.GetIdentifier()}] [{entry.Event.Id}] {FormatMessage(entry)}").Append(Environment.NewLine);
            if (entry.Error is not null) AppendDetails(text, entry.Error);
            return text.ToString();
        }

        /// <summary>Builds the localized text: in the language of the entry, otherwise in English, otherwise only the values.</summary>
        /// <param name="entry">The entry.</param>
        /// <returns>One line.</returns>
        private string FormatMessage(LogEntry entry)
        {
            string text = TryFormat(entry.Event.Id, entry.Culture, entry.Arguments) ?? TryFormat(entry.Event.Id, CultureInfo.InvariantCulture, entry.Arguments) ?? string.Join(", ", entry.Arguments.Select(argument => Clean(argument)));
            return text + FormatFields(entry);
        }

        /// <summary>Builds the values for scripts. A quotation mark or a backslash in a value gets a backslash, so a name cannot imitate another value.</summary>
        /// <param name="entry">The entry.</param>
        /// <returns>The values with a leading space, or an empty text for an event without names.</returns>
        private string FormatFields(LogEntry entry)
        {
            if (entry.Event.Fields.Count == 0) return string.Empty;
            IEnumerable<string> fields = entry.Event.Fields.Zip(entry.Arguments, (name, value) =>
                $"{name}=\"{Convert.ToString(Clean(value), CultureInfo.InvariantCulture)!.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"");
            return $" {{{string.Join("; ", fields)}}}";
        }

        /// <summary>Builds the text in one language.</summary>
        /// <param name="eventId">The identifier of the event.</param>
        /// <param name="culture">The language, which also formats the numbers.</param>
        /// <param name="values">The values.</param>
        /// <returns>The text, or null when the language has no usable one.</returns>
        private string? TryFormat(string eventId, CultureInfo culture, object?[] values)
        {
            try
            {
                object[] arguments = [.. values.Select(value => value is Enum code ? Explain(code, culture) : Clean(value))];
                return texts.FindText(eventId, culture) is string format ? ToSingleLine(string.Format(culture, format, arguments)) : null;
            }
            catch (Exception) { return null; } // A damaged translation or missing resources must not cost the entry.
        }

        /// <summary>Explains a name from the source code in one language.</summary>
        /// <param name="code">The value.</param>
        /// <param name="culture">The language.</param>
        /// <returns>The explanation with the unchanged name in parentheses, or only the name when there is no explanation, as for the roles of Windows.</returns>
        private string Explain(Enum code, CultureInfo culture)
            => (texts.FindText(LogEvents.GetTextKey(code), culture) ?? texts.FindText(LogEvents.GetTextKey(code), CultureInfo.InvariantCulture)) is string text ? $"{text} ({code})" : code.ToString();

        /// <summary>Prepares a value for the text. Numbers stay numbers, so the language formats them.</summary>
        /// <param name="argument">The value.</param>
        /// <returns>The prepared value. A missing one is a hyphen.</returns>
        private object Clean(object? argument) => argument switch
        {
            null => "-",
            string text => Truncate(privacy.Clean(ToSingleLine(text)), MaximumArgumentLength),
            Enum code => code.ToString(), // A name from the source code, which is the same in every language.
            _ => argument,
        };

        /// <summary>Adds the details of an error without a translation.</summary>
        /// <param name="text">The entry.</param>
        /// <param name="error">The error.</param>
        private void AppendDetails(StringBuilder text, Exception error)
        {
            string details;
            try { details = error.ToString(); }
            catch (Exception) { details = error.GetType().FullName ?? error.GetType().Name; } // The description of an error can fail itself.
            details = $"HRESULT: 0x{error.HResult:X8}\n{privacy.Clean(Truncate(details, MaximumDetailsLength))}";
            foreach (string line in details.Split('\n')) text.Append(Indentation).Append(ToSingleLine(line.TrimEnd())).Append(Environment.NewLine);
        }

        /// <summary>Replaces line breaks and other control characters, so a name cannot imitate an entry.</summary>
        /// <param name="text">The text.</param>
        /// <returns>The text on one line.</returns>
        private static string ToSingleLine(string text) => text.Any(char.IsControl) ? string.Concat(text.Select(character => char.IsControl(character) ? ' ' : character)) : text;

        /// <summary>Limits the length of a text.</summary>
        /// <param name="text">The text.</param>
        /// <param name="length">The limit in characters.</param>
        /// <returns>The text, with a mark when its end is missing.</returns>
        private static string Truncate(string text, int length) => text.Length <= length ? text : text[..length] + TruncationMark;
    }
}
