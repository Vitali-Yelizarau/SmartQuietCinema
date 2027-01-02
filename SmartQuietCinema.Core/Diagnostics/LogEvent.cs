namespace SmartQuietCinema.Core.Diagnostics
{
    /// <summary>One kind of event in the application log.</summary>
    /// <param name="Id">
    /// The stable identifier, for example "APP-001". It is the same in every language and every version, and it is also the key of the localized text. An
    /// identifier is never reused for another meaning.
    /// </param>
    /// <param name="Severity">How serious the event is.</param>
    public sealed record LogEvent(string Id, LogSeverity Severity)
    {
        /// <summary>
        /// Gets the stable names of the values, in the order of the arguments. An entry of an event with names ends with its values in a form that does not depend on
        /// the language, so scripts never have to read a localized text. Empty for events that no script examines.
        /// </summary>
        public IReadOnlyList<string> Fields { get; init; } = [];
    }
}
