namespace SmartQuietCinema.Maui.Services;

/// <summary>
/// Keeps the interface language that the user selected explicitly. An automatically selected language never reaches the store.
/// </summary>
public interface ILanguagePreferenceStore
{
    /// <summary>
    /// Reads the stored culture code without checking it.
    /// </summary>
    /// <returns>The stored text, which may be invalid or no longer supported, or null if the user has not selected a language.</returns>
    string? Read();

    /// <summary>
    /// Replaces the stored culture code.
    /// </summary>
    /// <param name="cultureCode">The culture code of the language selected by the user.</param>
    void Write(string cultureCode);
}
