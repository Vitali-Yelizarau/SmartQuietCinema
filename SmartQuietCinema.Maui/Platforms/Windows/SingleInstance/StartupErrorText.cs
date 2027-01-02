using System.Diagnostics;
using System.Globalization;
using SmartQuietCinema.Maui.Resources.Localization;
using SmartQuietCinema.Maui.Services;

namespace SmartQuietCinema.Maui.WinUI.SingleInstance;

/// <summary>Finds the text for a start that was refused, before the application and its services exist.</summary>
internal static class StartupErrorText
{
    /// <summary>Gets the resource key of the explanation.</summary>
    /// <param name="decision">The reason for the refusal.</param>
    /// <returns>The key of a message that tells the user what to do and contains no technical details.</returns>
    public static string GetMessageKey(StartupDecision decision) => decision switch
    {
        StartupDecision.Inaccessible => nameof(AppResources.StartupAccessError),
        StartupDecision.Maintenance => nameof(AppResources.StartupMaintenance),
        _ => nameof(AppResources.StartupClosingError),
    };

    /// <summary>Selects the language of the message by the same rule as the application.</summary>
    /// <param name="systemCulture">The interface culture of the operating system.</param>
    /// <param name="preferences">The store of the language selected by the user. It is only read.</param>
    /// <returns>The localized strings.</returns>
    /// <remarks>
    /// If the stored selection cannot be read for any reason, the system language is used: at this point an error message in another language is
    /// better than none.
    /// </remarks>
    public static LocalizationService SelectLanguage(CultureInfo systemCulture, ILanguagePreferenceStore preferences)
    {
        try
        {
            return new LocalizationService(systemCulture, preferences);
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"[SmartQuietCinema] Reading the language preference failed: {exception}");
            return new LocalizationService(systemCulture, new NoLanguagePreference());
        }
    }

    /// <summary>Stands for a user who selected no language.</summary>
    private sealed class NoLanguagePreference : ILanguagePreferenceStore
    {
        /// <inheritdoc/>
        public string? Read() => null;

        /// <inheritdoc/>
        public void Write(string cultureCode) { }
    }
}
