using System.Globalization;
using SmartQuietCinema.Maui.Models;
using SmartQuietCinema.Maui.Services;

namespace SmartQuietCinema.Tests;

/// <summary>Checks the interface language chosen at startup, the stored user selection and the order of the language selector.</summary>
public sealed class LanguageSelectionTests
{
    /// <summary>Simulates the stored preference and counts writes. Can fail like an inaccessible preferences file.</summary>
    private sealed class FakePreferenceStore(string? value = null, Exception? failure = null) : ILanguagePreferenceStore
    {
        public string? Value { get; private set; } = value;
        public int Writes { get; private set; }

        /// <inheritdoc />
        public string? Read() => failure is null ? Value : throw failure;

        /// <inheritdoc />
        public void Write(string cultureCode)
        {
            if (failure is not null) throw failure;
            Value = cultureCode;
            Writes++;
        }
    }

    /// <summary>Simulates one application start.</summary>
    /// <param name="systemCulture">The name of the system interface culture.</param>
    /// <param name="store">The preference store shared by consecutive starts.</param>
    /// <returns>The localization service of this start.</returns>
    private static LocalizationService Start(string systemCulture, ILanguagePreferenceStore store) => new(CultureInfo.GetCultureInfo(systemCulture), store);

    /// <summary>
    /// Without a user selection the system interface language decides: regional variants use their language, the script separates the two
    /// Belarusian variants, and other languages use English. Nothing may be stored. Prevents a wrong start language, and an automatic
    /// choice that would stop following the system.
    /// </summary>
    [Theory]
    [InlineData("be", "be", "BY-Ў")]
    [InlineData("be-BY", "be", "BY-Ў")]
    [InlineData("be-Cyrl-BY", "be", "BY-Ў")]
    [InlineData("be-Latn", "be-Latn", "BY-Ł")]
    [InlineData("be-Latn-BY", "be-Latn", "BY-Ł")]
    [InlineData("uk-UA", "uk", "UA")]
    [InlineData("es-ES", "es", "ES")]
    [InlineData("es-MX", "es", "ES")]
    [InlineData("es-419", "es", "ES")]
    [InlineData("en-US", "en", "EN")]
    [InlineData("en-GB", "en", "EN")]
    [InlineData("ru-RU", "ru", "RU")]
    [InlineData("de", "de", "DE")]
    [InlineData("de-DE", "de", "DE")]
    [InlineData("de-AT", "de", "DE")]
    [InlineData("fr-FR", "en", "EN")]
    [InlineData("sr-Latn-RS", "en", "EN")]
    [InlineData("", "en", "EN")]
    public void SystemLanguageDecidesWithoutBeingStored(string systemCulture, string expectedCulture, string expectedCaption)
    {
        var store = new FakePreferenceStore();

        string selected = Start(systemCulture, store).Culture.Name;

        Assert.Equal(expectedCulture, selected);
        Assert.Equal(expectedCaption, LanguageCatalog.GetDisplayCode(selected));
        Assert.Equal(0, store.Writes);
    }

    /// <summary>
    /// Without a user selection, a changed system language must take effect at the next start. Prevents the first detected language from staying forever.
    /// </summary>
    [Fact]
    public void AutomaticSelectionFollowsTheSystemAtTheNextStart()
    {
        var store = new FakePreferenceStore();

        Assert.Equal("uk", Start("uk-UA", store).Culture.Name);
        Assert.Equal("es", Start("es-MX", store).Culture.Name);
    }

    /// <summary>
    /// A language selected by the user must win over the system language at the next start, also when it was already shown automatically
    /// at the moment of the selection. Prevents an explicit choice from being lost.
    /// </summary>
    [Theory]
    [InlineData("ru-RU", "be-Latn")]
    [InlineData("ru-RU", "ru")]
    [InlineData("ru-RU", "de")]
    [InlineData("de-DE", "de")]
    public void UserSelectionSurvivesRestart(string systemCulture, string selectedLanguage)
    {
        var store = new FakePreferenceStore();
        Start(systemCulture, store).SetLanguage(selectedLanguage);

        Assert.Equal(selectedLanguage, Start("en-US", store).Culture.Name);
        Assert.Equal(1, store.Writes);
    }

    /// <summary>
    /// A damaged, empty, unknown or unsupported stored code must be ignored, not replaced by the automatic choice. A regional variant of
    /// a supported language stays usable. Prevents a startup failure after a manual edit or after a language was removed.
    /// </summary>
    [Theory]
    [InlineData("not a culture", "uk")]
    [InlineData("!!", "uk")]
    [InlineData("", "uk")]
    [InlineData("  ", "uk")]
    [InlineData("fr", "uk")]
    [InlineData("de-DE", "de")]
    [InlineData("es-MX", "es")]
    [InlineData("be-Latn-BY", "be-Latn")]
    public void UnusableStoredLanguageFollowsTheSystem(string stored, string expectedCulture)
    {
        var store = new FakePreferenceStore(stored);

        Assert.Equal(expectedCulture, Start("uk-UA", store).Culture.Name);
        Assert.Equal(stored, store.Value);
    }

    /// <summary>
    /// An inaccessible preferences file must prevent neither the start nor a language change during the session. Prevents a crash over an optional setting.
    /// </summary>
    [Fact]
    public void InaccessibleStoreDoesNotBlockTheInterface()
    {
        foreach (Exception failure in new Exception[] { new IOException(), new UnauthorizedAccessException() })
        {
            LocalizationService service = Start("uk-UA", new FakePreferenceStore(failure: failure));
            Assert.Equal("uk", service.Culture.Name);

            service.SetLanguage("es");
            Assert.Equal("es", service.Culture.Name);
        }
    }

    /// <summary>
    /// Switching the language while the application runs must refresh the bindings once, and selecting the shown language must not.
    /// Prevents storing the selection from breaking the existing runtime switch.
    /// </summary>
    [Fact]
    public void RuntimeSwitchStillNotifiesTheBindings()
    {
        LocalizationService service = Start("en-US", new FakePreferenceStore());
        var changes = new List<string?>();
        service.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        service.SetLanguage("uk");
        service.SetLanguage("uk");

        Assert.Equal([nameof(LocalizationService.Culture), "Item"], changes);
    }

    /// <summary>
    /// The selector must list the languages by caption in ordinal order with Russian last, whatever the declaration order and for
    /// languages added later. Prevents a manually maintained or culture-dependent order.
    /// </summary>
    [Fact]
    public void SelectorOrderIsOrdinalWithRussianLast()
    {
        LanguageOption[] languages = [.. LanguageCatalog.AvailableLanguages, new("zu", "ZU", "isiZulu"), new("sv", "SV", "Svenska"), new("ar", "AR", "Arabic")];
        string[] expected = ["AR", "BY-Ł", "BY-Ў", "DE", "EN", "ES", "SV", "UA", "ZU", "RU"];

        Assert.Equal(expected, LanguageCatalog.SortForSelector(languages).Select(language => language.DisplayCode));
        Assert.Equal(expected, LanguageCatalog.SortForSelector(languages.Reverse()).Select(language => language.DisplayCode));
        Assert.Equal(LanguageCatalog.SortForSelector(LanguageCatalog.AvailableLanguages), LanguageCatalog.AvailableLanguages);
        Assert.Equal("ru", LanguageCatalog.AvailableLanguages[^1].CultureCode);
    }

    /// <summary>
    /// The selector must offer exactly these languages with their captions and names. Prevents that a new language changes, replaces or removes an existing one, which
    /// would also make stored selections unusable.
    /// </summary>
    [Fact]
    public void CatalogContainsTheApprovedLanguages()
    {
        (string, string, string)[] expected =
        [
            ("be-Latn", "BY-Ł", "Biełaruskaja łacinka"), ("be", "BY-Ў", "Беларуская (кірыліца)"), ("de", "DE", "Deutsch"), ("en", "EN", "English"), ("es", "ES", "Español"),
            ("uk", "UA", "Українська"), ("ru", "RU", "Русский"),
        ];

        Assert.Equal(expected, LanguageCatalog.AvailableLanguages.Select(language => (language.CultureCode, language.DisplayCode, language.NativeName)));
    }

    /// <summary>Switching to German and back must show the texts of the selected language at once and store the last choice.</summary>
    [Fact]
    public void GermanCanBeSelectedAndLeftAtRuntime()
    {
        var store = new FakePreferenceStore();
        LocalizationService service = Start("ru-RU", store);
        string russian = service["StopCapture"];

        service.SetLanguage("de");
        Assert.Equal("Aufnahme beenden", service["StopCapture"]);
        Assert.Equal("de", store.Value);

        service.SetLanguage("ru");
        Assert.Equal(russian, service["StopCapture"]);
        Assert.Equal("ru", store.Value);
    }

    /// <summary>Two languages must not share a caption. Prevents an ambiguous button and an order that depends on the declaration.</summary>
    [Fact]
    public void SelectorCaptionsAreUnique()
    {
        Assert.Distinct(LanguageCatalog.AvailableLanguages.Select(language => language.DisplayCode));
    }
}
