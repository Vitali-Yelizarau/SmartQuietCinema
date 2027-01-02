using System.Collections.Frozen;
using System.Globalization;

namespace SmartQuietCinema.Maui.Models;

/// <summary>
/// Provides the catalog of supported application languages.
/// </summary>
public static class LanguageCatalog
{
    /// <summary>
    /// Language of the neutral resources, used when neither the user nor the system names a supported language.
    /// </summary>
    private const string FallbackCultureCode = "en";

    /// <summary>
    /// Language that always closes the selector, regardless of its caption.
    /// </summary>
    private const string LastCultureCode = "ru";

    /// <summary>
    /// Gets the languages currently available in the application, in the order shown by the language selector.
    /// </summary>
    public static IReadOnlyList<LanguageOption> AvailableLanguages { get; } =
        Array.AsReadOnly(SortForSelector((LanguageOption[])
        [
            new(FallbackCultureCode, "EN", "English"),
            new("be", "BY-Ў", "Беларуская (кірыліца)"),
            new("be-Latn", "BY-Ł", "Biełaruskaja łacinka"),
            new("uk", "UA", "Українська"),
            new("de", "DE", "Deutsch"),
            new("es", "ES", "Español"),
            new(LastCultureCode, "RU", "Русский")
        ]));

    private static readonly FrozenSet<string> SupportedCultureCodes = AvailableLanguages.Select(language => language.CultureCode)
                                                                                        .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Determines whether the specified language is supported.
    /// </summary>
    /// <param name="cultureCode">
    /// The language code to validate.
    /// </param>
    /// <returns>
    /// True if the language is supported; otherwise, false.
    /// </returns>
    public static bool IsSupported(string cultureCode)
    {
        return SupportedCultureCodes.Contains(cultureCode);
    }

    /// <summary>
    /// Sorts languages by their button captions and moves Russian to the end.
    /// A language added to the catalog needs no manual position.
    /// </summary>
    /// <param name="languages">The languages in any order.</param>
    /// <returns>The languages in the selector order.</returns>
    /// <remarks>
    /// The comparison is ordinal, so the order depends neither on the interface language nor on the system settings.
    /// </remarks>
    internal static LanguageOption[] SortForSelector(IEnumerable<LanguageOption> languages)
    {
        return [.. languages.OrderBy(language => language.CultureCode == LastCultureCode).ThenBy(language => language.DisplayCode, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Selects the interface language at startup: the language selected by the user, then the system interface language, then English.
    /// </summary>
    /// <param name="preferredCultureCode">The stored user selection, or null. An invalid or unsupported code is ignored.</param>
    /// <param name="systemCulture">The interface culture of the operating system.</param>
    /// <returns>The supported language to start with.</returns>
    public static LanguageOption SelectInitialLanguage(string? preferredCultureCode, CultureInfo systemCulture)
    {
        return FindLanguage(preferredCultureCode) ?? FindLanguage(systemCulture) ?? FallbackLanguage;
    }

    /// <summary>
    /// Gets the display code for the specified language.
    /// </summary>
    /// <param name="cultureCode">
    /// The language code used by the localization system.
    /// </param>
    /// <returns>
    /// The matching display code, or the code of the fallback language if no match exists.
    /// </returns>
    public static string GetDisplayCode(string cultureCode)
    {
        return (FindLanguage(cultureCode) ?? FallbackLanguage).DisplayCode;
    }

    /// <summary>
    /// Gets the name of a language in that language, as the selector shows it. Windows knows some of the languages only by an English name.
    /// </summary>
    /// <param name="cultureCode">The language code used by the localization system.</param>
    /// <returns>The name, or the name of the fallback language if no match exists.</returns>
    public static string GetNativeName(string cultureCode) => (FindLanguage(cultureCode) ?? FallbackLanguage).NativeName;

    /// <summary>Gets the language used when no supported language matches.</summary>
    private static LanguageOption FallbackLanguage => AvailableLanguages.First(language => language.CultureCode == FallbackCultureCode);

    /// <summary>
    /// Finds the supported language for a culture code from outside the catalog.
    /// </summary>
    /// <param name="cultureCode">The culture code, which may be missing or invalid.</param>
    /// <returns>The supported language, or null if the code is invalid or its language is not supported.</returns>
    private static LanguageOption? FindLanguage(string? cultureCode)
    {
        if (string.IsNullOrWhiteSpace(cultureCode)) return null;

        try
        {
            return FindLanguage(CultureInfo.GetCultureInfo(cultureCode));
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// Finds the supported language for a culture or for the nearest of its parents.
    /// </summary>
    /// <param name="culture">The culture to resolve, for example a regional variant.</param>
    /// <returns>The supported language, or null if neither the culture nor any parent is supported.</returns>
    /// <remarks>
    /// The parent chain drops the region before the script: be-Latn-BY, be-Latn, be. The most specific match therefore keeps Belarusian
    /// Latin apart from Belarusian Cyrillic, while be-BY and be-Cyrl-BY resolve to Cyrillic. The chain ends with the invariant culture, whose name is empty.
    /// </remarks>
    private static LanguageOption? FindLanguage(CultureInfo culture)
    {
        for (CultureInfo current = culture; current.Name.Length > 0; current = current.Parent)
        {
            LanguageOption? match = AvailableLanguages.FirstOrDefault(language => string.Equals(language.CultureCode, current.Name, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }

        return null;
    }
}
