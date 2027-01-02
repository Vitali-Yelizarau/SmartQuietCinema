using System.ComponentModel;
using System.Globalization;
using SmartQuietCinema.Maui.Models;
using SmartQuietCinema.Maui.Resources.Localization;

namespace SmartQuietCinema.Maui.Services
{
    /// <summary>
    /// Provides localized application strings and supports
    /// changing the interface language at runtime.
    /// Only a language selected by the user is stored. Without one, every start follows the system interface language.
    /// </summary>
    public sealed partial class LocalizationService : INotifyPropertyChanged
    {
        /// <summary>
        /// Property name used to notify MAUI bindings
        /// that localized indexer values have changed.
        /// </summary>
        private const string IndexerPropertyName = "Item";

        private readonly ILanguagePreferenceStore _preferences;
        private CultureInfo _culture;

        /// <summary>
        /// Selects the interface language for this start of the application. An automatically selected language is not stored.
        /// </summary>
        /// <param name="systemCulture">
        /// The interface culture of the operating system, read before the application changes any culture.
        /// </param>
        /// <param name="preferences">The store of the language selected by the user.</param>
        public LocalizationService(CultureInfo systemCulture, ILanguagePreferenceStore preferences)
        {
            ArgumentNullException.ThrowIfNull(systemCulture);
            ArgumentNullException.ThrowIfNull(preferences);

            _preferences = preferences;
            _culture = CultureInfo.GetCultureInfo(LanguageCatalog.SelectInitialLanguage(ReadPreference(), systemCulture).CultureCode);
        }

        /// <summary>
        /// Occurs when a localized value or the selected
        /// culture changes.
        /// </summary>
        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>
        /// Gets the currently selected UI culture.
        /// </summary>
        public CultureInfo Culture => _culture;

        /// <summary>
        /// Gets the error of the last access to the stored language, or null. The application log is created after this service and records it.
        /// </summary>
        public Exception? StoreError { get; private set; }

        /// <summary>
        /// Gets a localized string by its resource key.
        /// </summary>
        /// <param name="key">
        /// Resource key defined in AppResources.resx.
        /// </param>
        /// <returns>
        /// The localized string, or the resource key
        /// if the requested string cannot be found.
        /// </returns>
        public string this[string key]
        {
            get
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(key);

                return AppResources.ResourceManager.GetString(key, _culture) ?? key;
            }
        }

        /// <summary>
        /// Applies and stores the interface language selected by the user
        /// and notifies registered data bindings.
        /// </summary>
        /// <param name="languageCode">
        /// Culture identifier, such as "en", "ru", or "de".
        /// </param>
        /// <exception cref="ArgumentException">
        /// Thrown when the language code is null or empty,
        /// or does not represent a valid culture.
        /// </exception>
        public void SetLanguage(string languageCode)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(languageCode);

            CultureInfo newCulture = CultureInfo.GetCultureInfo(languageCode);

            // Selecting the language that is already shown is also an explicit choice: it must survive a change of the system language.
            WritePreference(newCulture.Name);

            if (_culture.Equals(newCulture)) return;

            _culture = newCulture;

            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Culture)));

            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(IndexerPropertyName));
        }

        /// <summary>
        /// Reads the stored language. A store that cannot be read counts as empty, so it cannot prevent the application from starting.
        /// </summary>
        /// <returns>The stored culture code, or null.</returns>
        private string? ReadPreference()
        {
            StoreError = null;
            try
            {
                return _preferences.Read();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                StoreError = exception;
                return null;
            }
        }

        /// <summary>
        /// Stores the selected language. If this fails, the selection still applies until the application closes.
        /// </summary>
        /// <param name="cultureCode">The culture code of the selected language.</param>
        private void WritePreference(string cultureCode)
        {
            StoreError = null;
            try
            {
                _preferences.Write(cultureCode);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                StoreError = exception;
            }
        }
    }
}
