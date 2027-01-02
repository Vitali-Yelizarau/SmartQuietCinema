using System.Globalization;
using System.Reflection;
using System.Resources;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using SmartQuietCinema.Maui.Models;
using SmartQuietCinema.Maui.Resources.Localization;
using SmartQuietCinema.Maui.WinUI.SingleInstance;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Checks that the RESX files of all supported languages are complete and technically consistent.
/// These tests do not check spelling, grammar or meaning; that needs a linguistic review.
/// </summary>
public sealed partial class LocalizationResourceTests
{
    private const string NeutralCulture = "en";
    private static readonly string ResourceDirectory = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "SmartQuietCinema.Maui", "Resources", "Localization");

    /// <summary>Gets the culture codes of all supported languages, so a new language is checked without changing the tests.</summary>
    public static TheoryData<string> Cultures => [.. LanguageCatalog.AvailableLanguages.Select(language => language.CultureCode)];

    /// <summary>Matches one composite format item, including its index, alignment and format string.</summary>
    /// <returns>The compiled expression.</returns>
    [GeneratedRegex(@"\{\d+[^{}]*\}")]
    private static partial Regex FormatItem();

    /// <summary>Matches Cyrillic letters.</summary>
    /// <returns>The compiled expression.</returns>
    [GeneratedRegex(@"\p{IsCyrillic}")]
    private static partial Regex CyrillicLetter();

    /// <summary>Matches the informal German address.</summary>
    /// <returns>The compiled expression.</returns>
    [GeneratedRegex(@"\b(du|dich|dir|dein\w*|euch|euer|eure\w*)\b", RegexOptions.IgnoreCase)]
    private static partial Regex InformalAddress();

    /// <summary>Gets the path of the resource file of one language.</summary>
    /// <param name="culture">The culture code. English is stored in the neutral file.</param>
    /// <returns>The path.</returns>
    private static string GetFile(string culture) => Path.Combine(ResourceDirectory, culture == NeutralCulture ? "AppResources.resx" : $"AppResources.{culture}.resx");

    /// <summary>Reads the strings of one language in file order.</summary>
    /// <param name="culture">The culture code. English is stored in the neutral file.</param>
    /// <returns>The keys and values.</returns>
    private static List<KeyValuePair<string, string>> Load(string culture)
        => [.. XDocument.Load(GetFile(culture)).Root!.Elements("data").Select(data => KeyValuePair.Create((string)data.Attribute("name")!, (string?)data.Element("value") ?? ""))];

    /// <summary>Gets the format items of a string in a comparable order. Escaped braces are not format items.</summary>
    /// <param name="value">The resource string.</param>
    /// <returns>The format items sorted ordinally, because a translation may change their position.</returns>
    private static IEnumerable<string> FormatItems(string value) => FormatItem().Matches(value.Replace("{{", "").Replace("}}", "")).Select(match => match.Value).Order(StringComparer.Ordinal);

    /// <summary>
    /// The selector and the resource files must name the same languages. Prevents a language without translations and a translation that cannot be selected.
    /// </summary>
    [Fact]
    public void EverySupportedLanguageHasOneResourceFile()
    {
        IEnumerable<string> files = Directory.GetFiles(ResourceDirectory, "AppResources*.resx").Select(file => Path.GetFileNameWithoutExtension(file)["AppResources".Length..].TrimStart('.'));

        Assert.Equal(LanguageCatalog.AvailableLanguages.Select(language => language.CultureCode).Order(StringComparer.Ordinal), files.Select(code => code.Length == 0 ? NeutralCulture : code).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// Each language must contain exactly the keys of the generated resource class, in alphabetical order and without empty values.
    /// Prevents an English or empty text in a translated interface, and files that are hard to compare.
    /// </summary>
    /// <param name="culture">The checked language.</param>
    [Theory]
    [MemberData(nameof(Cultures))]
    public void EveryLanguageIsCompleteAndSorted(string culture)
    {
        List<KeyValuePair<string, string>> strings = Load(culture);
        IEnumerable<string> expectedKeys = typeof(AppResources).GetProperties(BindingFlags.Public | BindingFlags.Static).Where(property => property.PropertyType == typeof(string)).Select(property => property.Name).Order(StringComparer.OrdinalIgnoreCase);

        Assert.Equal(expectedKeys, strings.Select(item => item.Key));
        Assert.DoesNotContain(strings, item => string.IsNullOrWhiteSpace(item.Value));
    }

    /// <summary>
    /// Each translation must use the placeholders of the English text with the same indexes and format strings, and must be a valid format
    /// string. Prevents missing details, wrongly formatted numbers and exceptions while a message is shown.
    /// </summary>
    /// <param name="culture">The checked language.</param>
    [Theory]
    [MemberData(nameof(Cultures))]
    public void PlaceholdersMatchTheEnglishText(string culture)
    {
        Dictionary<string, string> english = new(Load(NeutralCulture));
        object[] arguments = [1, 2, 3];

        foreach ((string key, string value) in Load(culture))
        {
            Assert.True(FormatItems(english[key]).SequenceEqual(FormatItems(value)), $"{culture}/{key}: {value}");
            Assert.NotEmpty(string.Format(CultureInfo.InvariantCulture, value, arguments));
        }
    }

    /// <summary>
    /// The built resources of each language must contain every text of its file. The parent languages are not searched, so a missing satellite assembly or a wrong
    /// culture of the file cannot hide behind the English text.
    /// </summary>
    /// <param name="culture">The checked language.</param>
    [Theory]
    [MemberData(nameof(Cultures))]
    public void BuiltResourcesContainTheTextsWithoutFallback(string culture)
    {
        CultureInfo resourceCulture = culture == NeutralCulture ? CultureInfo.InvariantCulture : CultureInfo.GetCultureInfo(culture);
        ResourceSet? built = AppResources.ResourceManager.GetResourceSet(resourceCulture, createIfNotExists: true, tryParents: false);

        Assert.NotNull(built);
        Assert.All(Load(culture), item => Assert.Equal(item.Value, built.GetString(item.Key)));
    }

    /// <summary>
    /// Every German text must differ from the English one, except the application name, and must use neither the informal address nor Cyrillic letters. Prevents an
    /// untranslated text and a mixed form of address. It does not prove linguistic correctness.
    /// </summary>
    [Fact]
    public void GermanTextsAreTranslatedAndFormal()
    {
        Dictionary<string, string> english = new(Load(NeutralCulture));

        Assert.All(Load("de"), item =>
        {
            Assert.Equal(item.Key == nameof(AppResources.AppTitle), item.Value == english[item.Key]);
            Assert.DoesNotMatch(InformalAddress(), item.Value);
            Assert.DoesNotMatch(CyrillicLetter(), item.Value);
        });
    }

    /// <summary>
    /// Every message that asks the user to look for the virtual device must name all supported devices in every language. Prevents telling a
    /// VB-CABLE user to look for the SmartQuietCinema device in the Windows settings. The message about a failed restoration names the original
    /// output instead, because that is the device the user needs.
    /// </summary>
    /// <param name="culture">The checked language.</param>
    [Theory]
    [MemberData(nameof(Cultures))]
    public void VirtualDeviceMessagesNameEverySupportedDevice(string culture)
    {
        Dictionary<string, string> strings = new(Load(culture));

        Assert.All([nameof(AppResources.ProcessingSwitchError), nameof(AppResources.ProcessingVirtualStillDefault)], key => Assert.Matches(@"\(SmartQuietCinema \S+ CABLE Input\)", strings[key]));
        Assert.All(["SmartQuietCinema", "VB-CABLE"], device => Assert.Contains(device, strings[nameof(AppResources.ProcessingNoVirtualDevice)]));
        Assert.DoesNotContain("SmartQuietCinema", strings[nameof(AppResources.ProcessingMultipleVirtualDevices)]);
        Assert.Contains("CABLE Output", strings[nameof(AppResources.ProcessingVirtualDeviceInUse)]);
        Assert.Contains(": {0}", strings[nameof(AppResources.ProcessingRestoreError)]);
    }

    /// <summary>
    /// The three reasons for a refused start must have different texts in every language, because the user has to act differently. The texts must not
    /// contain names of internal objects, which start with the technical name of the application.
    /// </summary>
    /// <param name="culture">The checked language.</param>
    [Theory]
    [MemberData(nameof(Cultures))]
    public void StartupErrorsAreDistinctAndPlain(string culture)
    {
        Dictionary<string, string> strings = new(Load(culture));
        string timedOut = strings[StartupErrorText.GetMessageKey(StartupDecision.TimedOut)];
        string inaccessible = strings[StartupErrorText.GetMessageKey(StartupDecision.Inaccessible)];

        string maintenance = strings[StartupErrorText.GetMessageKey(StartupDecision.Maintenance)];

        Assert.Equal(3, new[] { timedOut, inaccessible, maintenance }.Distinct().Count());
        Assert.All([timedOut, inaccessible, maintenance], message => Assert.DoesNotContain("SmartQuietCinema", message));
    }

    /// <summary>
    /// No text may contain an en dash or an em dash, because the project owner requires the ordinary hyphen in every language. Both the file and the decoded values
    /// are checked, so a character reference of XML cannot hide one.
    /// </summary>
    /// <param name="culture">The checked language.</param>
    [Theory]
    [MemberData(nameof(Cultures))]
    public void TextsContainOnlyOrdinaryHyphens(string culture)
    {
        char[] prohibited = ['\u2013', '\u2014'];

        Assert.Equal(-1, File.ReadAllText(GetFile(culture)).IndexOfAny(prohibited));
        Assert.All(Load(culture), item => Assert.True(item.Value.IndexOfAny(prohibited) < 0, $"{culture}/{item.Key}: {item.Value}"));
    }

    /// <summary>
    /// Every reason for a waiting restoration must have its own text, because the user has to act differently. When the system does not answer, the text must not
    /// claim that the application is running: a background helper can remain after the user has closed the application.
    /// </summary>
    /// <param name="culture">The checked language.</param>
    /// <param name="running">The word for a running application, which the text about an application that is not running must contain.</param>
    [Theory]
    [InlineData("be-Latn", "zapuščana")]
    [InlineData("be", "запушчана")]
    [InlineData("de", "ausgeführt")]
    [InlineData("en", "running")]
    [InlineData("es", "ejecutando")]
    [InlineData("uk", "запущено")]
    [InlineData("ru", "запущено")]
    public void WaitingReasonsAreDistinctAndClaimNoUncertainState(string culture, string running)
    {
        Dictionary<string, string> strings = new(Load(culture));
        string[] reasons = [nameof(AppResources.RecoveryNotRunning), nameof(AppResources.RecoveryNotAnswering), nameof(AppResources.RecoveryOutputUnavailable), nameof(AppResources.RecoveryIdentityUncertain), nameof(AppResources.RecoveryIdentityReplaced), nameof(AppResources.RecoveryOwnershipUncertain), nameof(AppResources.RecoveryFailed)];

        Assert.Equal(reasons.Length, reasons.Select(key => strings[key]).Distinct().Count());
        Assert.Contains(running, strings[nameof(AppResources.RecoveryNotRunning)]);
        Assert.DoesNotContain(running, strings[nameof(AppResources.RecoveryNotAnswering)]);
    }

    /// <summary>
    /// The Belarusian Latin file must not contain Cyrillic letters, and the Cyrillic file must not repeat a Latin text except the
    /// application name. Prevents mixing the two variants, which look alike in several letters.
    /// </summary>
    [Fact]
    public void BelarusianScriptsAreNotMixed()
    {
        Dictionary<string, string> cyrillic = new(Load("be"));

        foreach ((string key, string value) in Load("be-Latn"))
        {
            Assert.False(CyrillicLetter().IsMatch(value), $"{key}: {value}");
            if (key != nameof(AppResources.AppTitle)) Assert.True(CyrillicLetter().IsMatch(cyrillic[key]), $"{key}: {cyrillic[key]}");
        }
    }
}
