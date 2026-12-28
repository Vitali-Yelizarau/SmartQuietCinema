namespace SmartQuietCinema.Maui.Services;

/// <summary>
/// Keeps the language selected by the user in the application preferences of MAUI.
/// </summary>
/// <remarks>
/// On Windows the unpackaged application stores them in a preferences.dat file in the local application data of the current user.
/// </remarks>
public sealed class LanguagePreferenceStore : ILanguagePreferenceStore
{
    /// <summary>
    /// Preference key. Renaming it discards the language selected by existing users.
    /// </summary>
    private const string LanguageKey = "InterfaceLanguage";

    /// <inheritdoc />
    public string? Read() => Preferences.Default.Get<string?>(LanguageKey, null);

    /// <inheritdoc />
    public void Write(string cultureCode) => Preferences.Default.Set(LanguageKey, cultureCode);
}
