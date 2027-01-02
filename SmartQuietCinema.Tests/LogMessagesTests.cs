using System.Globalization;
using System.Reflection;
using System.Resources;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Core.VirtualCable;
using SmartQuietCinema.Maui.Models;
using SmartQuietCinema.Maui.Resources.Localization;
using SmartQuietCinema.Maui.Services;
using SmartQuietCinema.Maui.WinUI;
using SmartQuietCinema.Maui.WinUI.SingleInstance;

namespace SmartQuietCinema.Tests;

/// <summary>Checks the catalog of events, its texts in every language, and its documentation. It does not check the meaning of a translation.</summary>
public sealed partial class LogMessagesTests
{
    private const string CableInput = "CABLE Input";
    private static readonly string Repository = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..");

    /// <summary>Gets the culture codes of all supported languages, so a new language is checked without changing the tests.</summary>
    public static TheoryData<string> Cultures => [.. LanguageCatalog.AvailableLanguages.Select(language => language.CultureCode)];

    /// <summary>Gets the names and values of the catalog.</summary>
    private static (string Name, LogEvent Event)[] Events => [.. typeof(LogEvents).GetFields(BindingFlags.Public | BindingFlags.Static).Where(item => item.FieldType == typeof(LogEvent)).Select(item => (item.Name, (LogEvent)item.GetValue(null)!))];

    /// <summary>
    /// Gets every code that an entry can contain and that needs an explanation. A new value of one of these types is included by itself. The excluded values describe
    /// normal situations that have events of their own, so they never are a reason. Roles are names of Windows and stay as they are.
    /// </summary>
    private static Enum[] Codes =>
    [
        .. All<PreviousSessionEnd>(PreviousSessionEnd.Completed), .. All(StartupDecision.Start, StartupDecision.ActivatedExisting), .. All<AudioProcessingFailure>(), .. All<FatalErrorSource>(),
        .. All(ApplicationRouteOutcome.Redirected, ApplicationRouteOutcome.Failed), .. All<ApplicationRestorationObstacle>(), .. All<CrashRestoration>(), .. All<LogOperation>(), .. All<VbCableState>(), .. All<VbCableConfidence>(), .. All<VbCableOperation>(), .. All<VbCableActionOutcome>(),
        AudioProcessingState.Reconnecting, AudioProcessingState.SleepSuspended, AudioProcessingState.WaitingAfterSleep,
    ];

    /// <summary>Gets the values of a type except some.</summary>
    /// <param name="excluded">The values that are never written.</param>
    /// <returns>The values.</returns>
    private static IEnumerable<Enum> All<T>(params T[] excluded) where T : struct, Enum => Enum.GetValues<T>().Except(excluded).Cast<Enum>();

    /// <summary>Matches a complete event identifier.</summary>
    /// <returns>The compiled expression.</returns>
    [GeneratedRegex(@"^(APP|CFG|AUD|DSP|RTE|APR|REC|PWR|DIA|LOG|ERR|FTL)-\d{3}$")]
    private static partial Regex Identifier();

    /// <summary>Matches one placeholder.</summary>
    /// <returns>The compiled expression.</returns>
    [GeneratedRegex(@"\{\d+[^{}]*\}")]
    private static partial Regex Placeholder();

    /// <summary>Matches one row of the catalog in the documentation.</summary>
    /// <returns>The compiled expression.</returns>
    [GeneratedRegex(@"^\| `(?<id>[A-Z]{3}-\d{3})` \| (?<severity>[A-Z]{3}) \|", RegexOptions.Multiline)]
    private static partial Regex CatalogRow();

    /// <summary>Gets the built texts of one language without a fallback.</summary>
    /// <param name="culture">The culture code.</param>
    /// <returns>The texts by identifier.</returns>
    private static Dictionary<string, string> Load(string culture)
    {
        ResourceSet? set = LogTexts.Resources.GetResourceSet(culture == "en" ? CultureInfo.InvariantCulture : CultureInfo.GetCultureInfo(culture), createIfNotExists: true, tryParents: false);
        Assert.NotNull(set);
        return set.Cast<System.Collections.DictionaryEntry>().ToDictionary(entry => (string)entry.Key, entry => (string)entry.Value!);
    }

    /// <summary>Every identifier must be unique and have the documented form, and its severity must have a name. Prevents entries that a script cannot tell apart.</summary>
    [Fact]
    public void IdentifiersAreUniqueAndWellFormed()
    {
        Assert.Equal(Events.Length, Events.Select(item => item.Event.Id).Distinct().Count());
        Assert.All(Events, item => Assert.Matches(Identifier(), item.Event.Id));
        Assert.Equal(["ERR", "FTL", "INF", "WRN"], Enum.GetValues<LogSeverity>().Select(severity => severity.GetIdentifier()).Order());
        Assert.Equal(LogSeverity.Fatal, LogEvents.FatalError.Severity);
    }

    /// <summary>
    /// The identifiers of important events must keep their meaning. Scripts and instructions of already delivered packages depend on them, so this list may grow but an
    /// existing line must never change.
    /// </summary>
    /// <param name="id">The identifier.</param>
    /// <param name="name">The name of the event in the catalog.</param>
    [Theory]
    [InlineData("APP-001", nameof(LogEvents.ApplicationStarted))]
    [InlineData("APP-002", nameof(LogEvents.LanguageAtStart))]
    [InlineData("APP-003", nameof(LogEvents.ApplicationClosed))]
    [InlineData("APP-009", nameof(LogEvents.PreviousSessionIncomplete))]
    [InlineData("CFG-001", nameof(LogEvents.LanguageChanged))]
    [InlineData("AUD-001", nameof(LogEvents.VirtualDeviceFound))]
    [InlineData("AUD-008", nameof(LogEvents.VbCableInspected))]
    [InlineData("DSP-002", nameof(LogEvents.ProcessingStarted))]
    [InlineData("DSP-003", nameof(LogEvents.ProcessingStopped))]
    [InlineData("RTE-001", nameof(LogEvents.OriginalOutputsRecorded))]
    [InlineData("RTE-002", nameof(LogEvents.DefaultOutputChanged))]
    [InlineData("RTE-004", nameof(LogEvents.DefaultOutputRestored))]
    [InlineData("RTE-005", nameof(LogEvents.DefaultOutputKept))]
    [InlineData("RTE-010", nameof(LogEvents.DefaultOutputAlreadyVirtual))]
    [InlineData("RTE-011", nameof(LogEvents.DefaultOutputAlreadyOriginal))]
    [InlineData("RTE-012", nameof(LogEvents.DefaultOutputChangedMeanwhile))]
    [InlineData("APR-004", nameof(LogEvents.ApplicationRedirected))]
    [InlineData("APR-007", nameof(LogEvents.ApplicationRestored))]
    [InlineData("REC-001", nameof(LogEvents.NothingToRecover))]
    [InlineData("REC-002", nameof(LogEvents.RecoveryCompleted))]
    [InlineData("REC-003", nameof(LogEvents.RecoveryIncomplete))]
    [InlineData("REC-007", nameof(LogEvents.RecoveryFinished))]
    [InlineData("REC-008", nameof(LogEvents.RecoveryEnded))]
    [InlineData("ERR-001", nameof(LogEvents.OperationFailed))]
    [InlineData("FTL-001", nameof(LogEvents.FatalError))]
    public void IdentifiersStayStable(string id, string name) => Assert.Equal(name, Assert.Single(Events, item => item.Event.Id == id).Name);

    /// <summary>
    /// Every language must contain exactly the events of the catalog and the explained codes, with the placeholders of the English text, and no text may contain a dash that the project does not
    /// allow. Prevents an English entry in a translated log, a lost value, and a text without an event.
    /// </summary>
    /// <param name="culture">The checked language.</param>
    [Theory]
    [MemberData(nameof(Cultures))]
    public void EveryLanguageDescribesEveryEvent(string culture)
    {
        Dictionary<string, string> english = Load("en"), texts = Load(culture);

        Assert.Equal(Events.Select(item => item.Event.Id).Concat(Codes.Select(LogEvents.GetTextKey)).Order(StringComparer.Ordinal), texts.Keys.Order(StringComparer.Ordinal));
        Assert.All(texts, text =>
        {
            Assert.False(string.IsNullOrWhiteSpace(text.Value), text.Key);
            Assert.Equal(Placeholder().Matches(english[text.Key]).Select(match => match.Value).Order(), Placeholder().Matches(text.Value).Select(match => match.Value).Order());
            Assert.NotEmpty(string.Format(CultureInfo.InvariantCulture, text.Value, 1, 2, 3, 4, 5));
            Assert.DoesNotContain(text.Value, character => character is '\u2013' or '\u2014');
            Assert.DoesNotContain(text.Value, char.IsControl);
            if (culture != "en") Assert.NotEqual(english[text.Key], text.Value);
        });
    }

    /// <summary>
    /// An explanation must be a part of a sentence without the name from the source code, without an end and, in Cyrillic languages, without forgotten Latin words except the
    /// names of products. Prevents entries that only repeat an internal name.
    /// </summary>
    /// <param name="culture">The checked language.</param>
    [Theory]
    [MemberData(nameof(Cultures))]
    public void CodesAreExplained(string culture)
    {
        Dictionary<string, string> texts = Load(culture);
        Assert.All(Codes, code =>
        {
            string text = texts[LogEvents.GetTextKey(code)];
            Assert.DoesNotContain(code.ToString(), text, StringComparison.Ordinal);
            Assert.DoesNotMatch(@"[.:;{}()]", text);
            if (culture is "ru" or "uk" or "be") Assert.DoesNotMatch("[A-Za-z]", text.Replace("Windows", "", StringComparison.Ordinal).Replace("Smart Quiet Cinema", "", StringComparison.Ordinal).Replace("VB-CABLE", "", StringComparison.Ordinal).Replace(CableInput, "", StringComparison.Ordinal));
            if (culture == "be-Latn") Assert.DoesNotMatch(@"\p{IsCyrillic}", text);
        });
    }

    /// <summary>
    /// The complete entry about a disabled CABLE Input must name exactly this device once, with the texts that the project owner approved, and keep its neutral codes. Prevents a
    /// text that sounds as if all playback of Windows was disabled.
    /// </summary>
    /// <param name="culture">The language.</param>
    /// <param name="expected">The complete text of the entry.</param>
    [Theory]
    [InlineData("en", "VB-CABLE check: CABLE Input is disabled in Windows sound settings (EndpointDisabled). Reliability: proven by the information from Windows (Confirmed). Driver version: 3.5.2.0.")]
    [InlineData("de", "Prüfung von VB-CABLE: CABLE Input ist in den Windows-Soundeinstellungen deaktiviert (EndpointDisabled). Zuverlässigkeit: durch die Angaben von Windows belegt (Confirmed). Treiberversion: 3.5.2.0.")]
    [InlineData("es", "Comprobación de VB-CABLE: CABLE Input está deshabilitado en la configuración de sonido de Windows (EndpointDisabled). Fiabilidad: confirmado por los datos de Windows (Confirmed). Versión del controlador: 3.5.2.0.")]
    [InlineData("uk", "Перевірка VB-CABLE: CABLE Input вимкнено в параметрах звуку Windows (EndpointDisabled). Достовірність: підтверджено даними Windows (Confirmed). Версія драйвера: 3.5.2.0.")]
    [InlineData("ru", "Проверка VB-CABLE: CABLE Input отключён в параметрах звука Windows (EndpointDisabled). Достоверность: подтверждено данными Windows (Confirmed). Версия драйвера: 3.5.2.0.")]
    [InlineData("be", "Праверка VB-CABLE: CABLE Input адключаны ў наладах гуку Windows (EndpointDisabled). Дакладнасць: пацверджана данымі Windows (Confirmed). Версія драйвера: 3.5.2.0.")]
    [InlineData("be-Latn", "Pravierka VB-CABLE: CABLE Input adklučany ŭ naładach huku Windows (EndpointDisabled). Dakładnaść: paćvierdžana danymi Windows (Confirmed). Viersija drajviera: 3.5.2.0.")]
    public void DisabledCableInputIsNamed(string culture, string expected)
    {
        using var fixture = new LogFixture();
        fixture.Localization.SetLanguage(culture);
        fixture.Log.Write(LogEvents.VbCableInspected, VbCableState.EndpointDisabled, VbCableConfidence.Confirmed, "3.5.2.0");
        string line = Assert.Single(fixture.ReadLines());
        Assert.EndsWith($" [INF] [AUD-008] {expected} {{state=\"EndpointDisabled\"; confidence=\"Confirmed\"; version=\"3.5.2.0\"}}", line, StringComparison.Ordinal);
        Assert.Equal(2, line.Split(CableInput).Length);
    }

    /// <summary>
    /// The names of values are an interface for scripts: they must be complete, unique and without characters that the form of an entry uses. Prevents an event whose values
    /// a script would assign to wrong names.
    /// </summary>
    [Fact]
    public void FieldsAreWellFormed() => Assert.All(Events.Where(item => item.Event.Fields.Count > 0), item =>
    {
        int values = Placeholder().Matches(Load("en")[item.Event.Id]).Select(match => match.Value).Distinct().Count();
        Assert.True(item.Event.Fields.Count >= values, item.Name);
        Assert.Equal(item.Event.Fields.Count, item.Event.Fields.Distinct().Count());
        Assert.All(item.Event.Fields, field => Assert.Matches("^[a-z]+$", field));
    });

    /// <summary>
    /// The word for the interface must have the spelling that the project owner approved for Belarusian Latin, in the log and in the interface. Prevents a generated
    /// transliteration from replacing it.
    /// </summary>
    [Fact]
    public void BelarusianLatinUsesTheApprovedSpelling()
    {
        string[] files = Directory.GetFiles(Path.Combine(Repository, "SmartQuietCinema.Maui", "Resources", "Localization"), "*.be-Latn.resx");
        Assert.Equal(2, files.Length);
        Assert.All(files, file => Assert.DoesNotContain("nterfiejs", File.ReadAllText(file), StringComparison.Ordinal));
        Assert.Equal("Mova interfejsu źmieniena: {0} ({1}).", Load("be-Latn")["CFG-001"]);
    }

    /// <summary>
    /// The button captions for viewing must use the verb that the project owner approved, in both Belarusian variants, and no other form of it may exist. The approved spelling of the
    /// computer stays as it is. Prevents a later correction or a transliteration from bringing the replaced forms back.
    /// </summary>
    /// <param name="culture">The variant.</param>
    /// <param name="verb">The approved verb.</param>
    /// <param name="applications">The approved caption with its object.</param>
    /// <param name="replaced">The replaced forms, as a regular expression.</param>
    /// <param name="resumed">The title with the word for the computer.</param>
    [Theory]
    [InlineData("be", "Праглядзець", "Праглядзець праграмы", "(?i)прагледз", "Камп’ютар выйшаў з рэжыму сну")]
    [InlineData("be-Latn", "Prahliadzieć", "Prahliadzieć prahramy", "(?i)prahledz|prahladz", "Kampjutar vyjšaŭ z režymu snu")]
    public void BelarusianUsesTheApprovedVerb(string culture, string verb, string applications, string replaced, string resumed)
    {
        ResourceSet texts = AppResources.ResourceManager.GetResourceSet(CultureInfo.GetCultureInfo(culture), createIfNotExists: true, tryParents: false)!;
        Assert.Equal((verb, applications, resumed), (texts.GetString(nameof(AppResources.ApplicationsReview)), texts.GetString(nameof(AppResources.SessionRecoveryReview)), texts.GetString(nameof(AppResources.ResumeTitle))));
        string[] files = Directory.GetFiles(Path.Combine(Repository, "SmartQuietCinema.Maui", "Resources", "Localization"), $"*.{culture}.resx");
        Assert.Equal(2, files.Length);
        Assert.All(files, file => Assert.DoesNotMatch(replaced, File.ReadAllText(file)));
    }

    /// <summary>
    /// The settings of the application and of the sound must have the word that the project owner approved, in the interface and in the log. Prevents the word for a technical
    /// parameter from returning to a text about settings.
    /// </summary>
    /// <param name="culture">The variant.</param>
    /// <param name="caption">The approved caption that opens the sound settings.</param>
    /// <param name="replaced">The replaced forms, as a regular expression.</param>
    [Theory]
    [InlineData("be", "Адкрыць налады гуку", "(?i)параметр")]
    [InlineData("be-Latn", "Adkryć nałady huku", "(?i)paramietr")]
    public void BelarusianUsesTheApprovedWordForSettings(string culture, string caption, string replaced)
    {
        ResourceSet texts = AppResources.ResourceManager.GetResourceSet(CultureInfo.GetCultureInfo(culture), createIfNotExists: true, tryParents: false)!;
        Assert.Equal(caption, texts.GetString(nameof(AppResources.VirtualOutputSettings)));
        string[] files = Directory.GetFiles(Path.Combine(Repository, "SmartQuietCinema.Maui", "Resources", "Localization"), $"*.{culture}.resx");
        Assert.Equal(2, files.Length);
        Assert.All(files, file => Assert.DoesNotMatch(replaced, File.ReadAllText(file)));
    }

    /// <summary>The files must be sorted, one per language, and contain the built texts. Prevents a wrong culture of a file and files that are hard to compare.</summary>
    [Fact]
    public void FilesMatchTheSupportedLanguages()
    {
        const string Name = "LogMessages";
        string[] files = Directory.GetFiles(Path.Combine(Repository, "SmartQuietCinema.Maui", "Resources", "Localization"), $"{Name}*.resx");

        Assert.Equal(LanguageCatalog.AvailableLanguages.Count, files.Length);
        Assert.All(files, file =>
        {
            string code = Path.GetFileNameWithoutExtension(file)[Name.Length..].TrimStart('.');
            string[] keys = [.. XDocument.Load(file).Root!.Elements("data").Select(data => (string)data.Attribute("name")!)];
            Assert.Equal(keys.Order(StringComparer.OrdinalIgnoreCase), keys);
            Assert.Equal(XDocument.Load(file).Root!.Elements("data").Select(data => (string)data.Element("value")!), keys.Select(key => Load(code.Length == 0 ? "en" : code)[key]));
        });
    }

    /// <summary>The catalog in LOGGING.md must contain every event with its severity and nothing else. Prevents an identifier that nobody can look up.</summary>
    [Fact]
    public void DocumentationListsEveryEvent()
    {
        string document = File.ReadAllText(Path.Combine(Repository, "LOGGING.md"));

        Assert.Equal(Events.Select(item => (item.Event.Id, item.Event.Severity.GetIdentifier())).Order(), CatalogRow().Matches(document).Select(match => (match.Groups["id"].Value, match.Groups["severity"].Value)).Order());
    }
}
