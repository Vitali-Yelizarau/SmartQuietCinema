using System.Globalization;
using System.Resources;
using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Maui.Services;

/// <summary>
/// Supplies the texts of the application log from the LogMessages resources. They are separate from the texts of the interface, because their keys are the
/// identifiers of the events. A new language needs only another resource file and no change of the log.
/// </summary>
/// <param name="localization">The selected language. A change applies to the next entry.</param>
public sealed class LogTexts(LocalizationService localization) : ILogTextSource
{
    /// <summary>Gets the resources of all languages.</summary>
    internal static ResourceManager Resources { get; } = new("SmartQuietCinema.Maui.Resources.Localization.LogMessages", typeof(LogTexts).Assembly);

    /// <inheritdoc />
    public CultureInfo Culture => localization.Culture;

    /// <inheritdoc />
    /// <remarks>English is the neutral language, so it is stored for the invariant culture.</remarks>
    public string? FindText(string key, CultureInfo culture) => Resources.GetResourceSet(culture, createIfNotExists: true, tryParents: false)?.GetString(key);
}
