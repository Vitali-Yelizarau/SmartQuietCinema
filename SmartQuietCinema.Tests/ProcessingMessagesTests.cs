using System.Globalization;
using System.Runtime.InteropServices;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Maui.Models;
using SmartQuietCinema.Maui.Resources.Localization;
using SmartQuietCinema.Maui.Services;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Checks which notification belongs to which situation, and the texts of the main page and of the dialog before closing for every status in every
/// supported language. The tests do not check spelling or meaning; that needs a linguistic review.
/// </summary>
public sealed class ProcessingMessagesTests
{
    private const string TechnicalText = "The previous Console output is disconnected or disabled. (HRESULT 0x88890004)";
    private static readonly AudioOutputDevice Lost = new("lost", "Speakers (MIDDLETON)", IsRouteTarget: true);
    private static readonly AudioOutputDevice Other = new("other", "Monitor (HDMI)", IsRouteTarget: true);
    private static readonly AudioProcessingStatus Reconnecting = new(AudioProcessingState.Reconnecting, Output: Lost);
    private static readonly AudioProcessingStatus TimedOut = new(AudioProcessingState.Suspended, Output: Lost);
    private static readonly AudioProcessingStatus AfterSleep = new(AudioProcessingState.WaitingAfterSleep, Output: Lost, SleepCycle: 1);
    private static readonly AudioProcessingStatus Question = new(AudioProcessingState.AwaitingConfirmation, Output: Lost, SleepCycle: 1);
    private static readonly AudioProcessingStatus RestorePending = new(AudioProcessingState.Off, Restoration: new([Lost.Name]));
    private static readonly AudioProcessingStatus RestoreFailed = new(AudioProcessingState.Off, Restoration: new([Lost.Name], IsFailed: true, new COMException(TechnicalText)));

    /// <summary>One status for every kind of notification, with the output that is selected at that moment.</summary>
    private static readonly (ProcessingNoticeKind Kind, AudioProcessingStatus Status, AudioOutputDevice? Selected)[] Notices =
    [
        (ProcessingNoticeKind.Reconnecting, Reconnecting, null),
        (ProcessingNoticeKind.Resuming, Reconnecting, Lost),
        (ProcessingNoticeKind.WaitingAfterSleep, AfterSleep, null),
        (ProcessingNoticeKind.TimedOut, TimedOut, null),
        (ProcessingNoticeKind.OutputReturned, TimedOut, Lost),
        (ProcessingNoticeKind.OtherOutputSelected, TimedOut, Other),
        (ProcessingNoticeKind.ContinueFailed, TimedOut with { Failure = AudioProcessingFailure.OutputFailed, Error = new IOException(TechnicalText) }, Lost),
        (ProcessingNoticeKind.RestorePending, RestorePending, null),
        (ProcessingNoticeKind.RestoreFailed, RestoreFailed, null),
    ];

    /// <summary>Gets the culture codes of all supported languages, so a new language is checked without changing the tests.</summary>
    public static TheoryData<string> Cultures => [.. LanguageCatalog.AvailableLanguages.Select(language => language.CultureCode)];

    /// <summary>
    /// Every situation must produce its own notification and the approved urgency: orange while the application waits by itself, red after a timeout or a
    /// failure, purple when a usable device waits for the user, and nothing otherwise. Package v8 kept the text of the timeout after the device had
    /// returned. Prevents a notification that contradicts the device list.
    /// </summary>
    [Fact]
    public void NotificationFollowsTheStatusAndTheDevices()
    {
        AudioProcessingStatus outputFailed = TimedOut with { Failure = AudioProcessingFailure.OutputFailed };
        AudioProcessingStatus inUse = TimedOut with { Failure = AudioProcessingFailure.VirtualEndpointInUse };
        (AudioProcessingStatus Status, AudioOutputDevice? Selected, bool HasReturned, ProcessingNoticeKind Expected)[] cases =
        [
            (Reconnecting, null, false, ProcessingNoticeKind.Reconnecting),
            (Reconnecting, Lost, false, ProcessingNoticeKind.Reconnecting), // The list is older than the loss.
            (Reconnecting, Other with { IsRouteTarget = false }, true, ProcessingNoticeKind.Reconnecting),
            (Reconnecting, Lost, true, ProcessingNoticeKind.Resuming),
            (Reconnecting, Other, true, ProcessingNoticeKind.OtherOutputSelected),
            (AfterSleep, null, false, ProcessingNoticeKind.WaitingAfterSleep),
            (AfterSleep, Lost, true, ProcessingNoticeKind.WaitingAfterSleep), // It is still being checked, and the question follows.
            (AfterSleep, Other, false, ProcessingNoticeKind.OtherOutputSelected),
            (TimedOut, null, true, ProcessingNoticeKind.TimedOut),
            (TimedOut, Lost with { IsRouteTarget = false }, true, ProcessingNoticeKind.TimedOut),
            (TimedOut, Lost with { Id = "LOST" }, true, ProcessingNoticeKind.OutputReturned),
            (TimedOut, Other, true, ProcessingNoticeKind.OtherOutputSelected),
            (outputFailed, Lost, false, ProcessingNoticeKind.ContinueFailed),
            (outputFailed, null, false, ProcessingNoticeKind.TimedOut),
            (outputFailed, Other, false, ProcessingNoticeKind.OtherOutputSelected),
            (inUse, null, false, ProcessingNoticeKind.ContinueFailed),
            (inUse, Other, false, ProcessingNoticeKind.ContinueFailed),
            (RestorePending, Other, false, ProcessingNoticeKind.RestorePending),
            (RestoreFailed, Other, false, ProcessingNoticeKind.RestoreFailed),
            (new(AudioProcessingState.Off), Other, false, ProcessingNoticeKind.None),
            (new(AudioProcessingState.Off, AudioProcessingFailure.RouteFailed), Other, false, ProcessingNoticeKind.None),
            (RestorePending with { State = AudioProcessingState.Starting }, Other, false, ProcessingNoticeKind.None),
            (RestorePending with { State = AudioProcessingState.Running }, Other, false, ProcessingNoticeKind.None),
            (new(AudioProcessingState.Stopping), Other, false, ProcessingNoticeKind.None),
            (new(AudioProcessingState.SleepSuspended, Output: Lost), Lost, true, ProcessingNoticeKind.None),
            (Question, Lost, true, ProcessingNoticeKind.None),
            (Question with { Restoration = new([Other.Name]) }, Lost, true, ProcessingNoticeKind.RestorePending),
        ];
        Assert.All(cases, item => Assert.Equal(item.Expected, ProcessingNotice.Select(item.Status, item.Selected, item.HasReturned)));
        Assert.Equal(Enum.GetValues<ProcessingNoticeKind>().Where(kind => !ProcessingNotice.IsDismissible(kind)), cases.Select(item => item.Expected).Distinct().Order());

        Dictionary<ProcessingNoticeKind, ProcessingNoticeTone> tones = Notices.ToDictionary(notice => notice.Kind, notice => ProcessingNotice.GetTone(notice.Kind));
        Assert.Equal([ProcessingNoticeKind.Reconnecting, ProcessingNoticeKind.Resuming, ProcessingNoticeKind.WaitingAfterSleep, ProcessingNoticeKind.RestorePending], tones.Where(tone => tone.Value == ProcessingNoticeTone.Warning).Select(tone => tone.Key));
        Assert.Equal([ProcessingNoticeKind.TimedOut, ProcessingNoticeKind.ContinueFailed, ProcessingNoticeKind.RestoreFailed], tones.Where(tone => tone.Value == ProcessingNoticeTone.Error).Select(tone => tone.Key));
        Assert.Equal([ProcessingNoticeKind.OutputReturned, ProcessingNoticeKind.OtherOutputSelected], tones.Where(tone => tone.Value == ProcessingNoticeTone.Action).Select(tone => tone.Key));
    }

    /// <summary>
    /// Only one notification about applications or the virtual device is shown at a time, the most important one first, and only in the state that it describes.
    /// Prevents a message about new applications that hides a failed one, and a hint about the virtual device while processing uses it.
    /// </summary>
    [Fact]
    public void ApplicationNotificationsHaveAnOrder()
    {
        AudioProcessingStatus running = new(AudioProcessingState.Running), off = new(AudioProcessingState.Off);
        var route = new ApplicationRoute(ManualApplications.Identity("new"), new("stamp"), "new", Lost.Id, Lost.Id, CommunicationEvidence.None);
        var all = new ApplicationProcessingStatus([route], ["failed"], [], HasLostRecovery: true);
        Assert.Equal(ProcessingNoticeKind.ApplicationsFailed, ProcessingNotice.SelectApplications(running, all, isVirtualOutput: true));
        Assert.Equal(ProcessingNoticeKind.ApplicationsFound, ProcessingNotice.SelectApplications(running, all with { Failed = [] }, isVirtualOutput: true));
        Assert.Equal(ProcessingNoticeKind.ApplicationRecoveryLost, ProcessingNotice.SelectApplications(off, all, isVirtualOutput: true));
        Assert.Equal(ProcessingNoticeKind.VirtualOutput, ProcessingNotice.SelectApplications(off, ApplicationProcessingStatus.Empty, isVirtualOutput: true));
        Assert.Equal(ProcessingNoticeKind.None, ProcessingNotice.SelectApplications(running, ApplicationProcessingStatus.Empty, isVirtualOutput: true));
        Assert.Equal(ProcessingNoticeKind.None, ProcessingNotice.SelectApplications(off, ApplicationProcessingStatus.Empty, isVirtualOutput: false));
    }

    /// <summary>
    /// Every notification must have its own translated text, name the device it is about and the button to press, and must be understandable without the
    /// color. A device that is available must not be called unavailable. Prevents a message that does not say which device is meant, and English texts
    /// in another language.
    /// </summary>
    /// <param name="culture">The checked language.</param>
    [Theory]
    [MemberData(nameof(Cultures))]
    public void EveryNotificationHasItsOwnText(string culture)
    {
        LocalizationService localization = CreateLocalization(culture);
        string[] details = [.. Notices.Select(notice => Details(notice.Kind, notice.Status, localization))];
        string[] titles = [.. Notices.Select(notice => Title(notice.Kind, notice.Status, notice.Selected, localization))];
        string unavailable = Title(ProcessingNoticeKind.TimedOut, TimedOut, null, localization);
        string continueButton = localization[nameof(AppResources.OutputLossContinue)];

        Assert.Equal(Notices.Length, details.Distinct().Count());
        Assert.All(Notices.Zip(titles, details), item =>
        {
            Assert.NotEmpty(item.Second);
            Assert.Contains((item.First.Selected ?? Lost).Name, item.First.Kind == ProcessingNoticeKind.ContinueFailed ? Lost.Name : item.Second + item.Third);
            Assert.Equal(item.First.Selected is null && item.First.Status.IsOutputLost, item.Second == unavailable);
            Assert.Equal(item.First.Kind is ProcessingNoticeKind.OutputReturned or ProcessingNoticeKind.OtherOutputSelected, item.Third.Contains(continueButton));
        });
        Assert.Contains("17", details[0]);
        string otherWhileWaiting = Details(ProcessingNoticeKind.OtherOutputSelected, Reconnecting, localization);
        Assert.Contains("17", otherWhileWaiting);
        Assert.Contains(continueButton, otherWhileWaiting);
        Assert.DoesNotContain(otherWhileWaiting, details);
        string otherAfterSleep = Details(ProcessingNoticeKind.OtherOutputSelected, AfterSleep, localization);
        Assert.All(["17", continueButton], part => Assert.Contains(part, otherAfterSleep));
        Assert.DoesNotContain(otherAfterSleep, details.Append(otherWhileWaiting));
        Assert.Contains("17", Details(ProcessingNoticeKind.WaitingAfterSleep, AfterSleep, localization));
        Assert.Contains(Other.Name, ProcessingMessages.GetNoticeDetails(ProcessingNoticeKind.Reconnecting, Reconnecting, TimeSpan.Zero, Other.Name, localization));
        Assert.Equal(localization[nameof(AppResources.ProcessingSuspended)], ProcessingMessages.GetStatus(Reconnecting, string.Empty, localization));

        if (culture == "en") return;
        LocalizationService english = CreateLocalization("en");
        Assert.All(typeof(AppResources).GetProperties().Select(property => property.Name).Where(name => name.StartsWith("OutputLoss") || name.StartsWith("Restore") || name.StartsWith("Exit") || name.StartsWith("Resume") || name.StartsWith("Processing") || name == nameof(AppResources.UnknownDevice)),
            key => Assert.NotEqual(english[key], localization[key]));
    }

    /// <summary>
    /// The Belarusian text for a device that returned after the timeout must be the one the project owner specified. Prevents an unnoticed change of an
    /// approved wording.
    /// </summary>
    [Fact]
    public void ReturnedOutputUsesTheApprovedWording()
    {
        LocalizationService localization = CreateLocalization("be");
        Assert.Equal($"Прылада вываду зноў даступная: {Lost.Name}", Title(ProcessingNoticeKind.OutputReturned, TimedOut, Lost, localization));
        Assert.Equal("Апрацоўка гуку застаецца прыпыненай. Націсніце «Працягнуць на выбранай прыладзе», каб аднавіць яе.", Details(ProcessingNoticeKind.OutputReturned, TimedOut, localization));
    }

    /// <summary>
    /// The German messages must contain the device, the remaining time and the exact caption of the button in a complete sentence. The expected texts are written out, so an
    /// English fallback, a lost placeholder or a caption that differs from the button cannot pass.
    /// </summary>
    [Fact]
    public void GermanMessagesAreComplete()
    {
        LocalizationService german = CreateLocalization("de");
        var restoration = new PendingRestoration([Lost.Name]);

        Assert.Equal($"Audioverarbeitung ist aktiviert. Ausgabe: {Lost.Name}", ProcessingMessages.GetStatus(new(AudioProcessingState.Running), Lost.Name, german));
        Assert.Equal($"Ausgabegerät nicht verfügbar: {Lost.Name}", Title(ProcessingNoticeKind.Reconnecting, Reconnecting, null, german));
        Assert.Contains("sobald dieses Gerät wieder verfügbar ist. Verbleibende Zeit: 17 s.", Details(ProcessingNoticeKind.Reconnecting, Reconnecting, german));
        Assert.Equal("Die Audioverarbeitung bleibt angehalten. Klicken Sie auf „Auf ausgewähltem Gerät fortsetzen“, um sie fortzusetzen.", Details(ProcessingNoticeKind.OutputReturned, TimedOut, german));
        Assert.StartsWith("Das Gerät wurde nicht rechtzeitig wieder verbunden.", Details(ProcessingNoticeKind.TimedOut, TimedOut, german));
        Assert.Equal($"Das Ausgabegerät „{Lost.Name}“ ist verfügbar.", ProcessingMessages.GetResumeDevice(true, Lost.Name, german));
        Assert.Contains(Lost.Name, ProcessingMessages.GetExitMessage(ExitPromptState.Pending, restoration, german));
        Assert.Equal("Ursprüngliches Ausgabegerät nicht verfügbar", ProcessingMessages.GetExitTitle(ExitPromptState.Pending, restoration, german));
        Assert.Equal("Aufnahme gestartet. Abtastrate: 48.000 Hz, Kanäle: 2", string.Format(german.Culture, german[nameof(AppResources.CaptureStarted)], 48000, 2));
        Assert.Equal("Empfangene Bytes: 1.234.567", string.Format(german.Culture, german[nameof(AppResources.CapturedBytes)], 1234567));
    }

    /// <summary>
    /// The countdown must begin with the full time and must not show zero while time is left. Prevents a countdown that seems to be over although
    /// the application still reconnects.
    /// </summary>
    /// <param name="milliseconds">The remaining time.</param>
    /// <param name="expected">The visible number of seconds.</param>
    [Theory]
    [InlineData(30_000, "30")]
    [InlineData(29_001, "30")]
    [InlineData(29_000, "29")]
    [InlineData(1, "1")]
    [InlineData(0, "0")]
    public void CountdownRoundsUp(int milliseconds, string expected)
        => Assert.All([ProcessingNoticeKind.Reconnecting, ProcessingNoticeKind.OtherOutputSelected],
            kind => Assert.Contains($": {expected} s.", ProcessingMessages.GetNoticeDetails(kind, Reconnecting, TimeSpan.FromMilliseconds(milliseconds), null, CreateLocalization("en"))));

    /// <summary>
    /// A status that is already shown must appear in the new language after a language change. Prevents a notification that stays in the previous
    /// language until the state changes.
    /// </summary>
    [Fact]
    public void VisibleNotificationFollowsTheLanguage()
    {
        LocalizationService localization = CreateLocalization("en");
        string before = Details(ProcessingNoticeKind.TimedOut, TimedOut, localization);
        localization.SetLanguage("be-Latn");
        Assert.NotEqual(before, Details(ProcessingNoticeKind.TimedOut, TimedOut, localization));
        Assert.StartsWith("Pryłada", Title(ProcessingNoticeKind.TimedOut, TimedOut, null, localization));
    }

    /// <summary>
    /// Every failure must have its own text, both when processing is off and when a selected output failed during the interruption. Prevents an unknown
    /// state after a new failure was added.
    /// </summary>
    /// <param name="culture">The checked language.</param>
    [Theory]
    [MemberData(nameof(Cultures))]
    public void EveryFailureHasItsOwnText(string culture)
    {
        LocalizationService localization = CreateLocalization(culture);
        AudioProcessingFailure[] failures = Enum.GetValues<AudioProcessingFailure>();
        string[] texts = [.. failures.Select(failure => ProcessingMessages.GetStatus(new(AudioProcessingState.Off, failure), string.Empty, localization))];

        Assert.Equal(failures.Length, texts.Distinct().Count());
        Assert.Equal(texts, failures.Select(failure => Details(ProcessingNoticeKind.ContinueFailed, TimedOut with { Failure = failure }, localization)));
    }

    /// <summary>
    /// No text may contain the message of an exception, a name of an internal role, or a file name of a Windows tool, whichever error occurred. Package
    /// v8 showed "The previous Console output is disconnected or disabled." in the Belarusian interface. Prevents mixed languages and technical details
    /// that ordinary users cannot understand.
    /// </summary>
    /// <param name="culture">The checked language.</param>
    [Theory]
    [MemberData(nameof(Cultures))]
    public void NoTextContainsTechnicalDetails(string culture)
    {
        LocalizationService localization = CreateLocalization(culture);
        Exception[] errors = [new IOException(TechnicalText), new COMException(TechnicalText), new AudioRoutePlaybackException(new IOException(TechnicalText)), new AudioRoutingException(AudioProcessingFailure.SwitchFailed, TechnicalText)];
        List<string> texts = [];
        foreach (Exception error in errors)
        {
            foreach (AudioProcessingFailure failure in Enum.GetValues<AudioProcessingFailure>())
            {
                texts.Add(ProcessingMessages.GetStatus(new(AudioProcessingState.Off, failure, error), Lost.Name, localization));
                texts.Add(Details(ProcessingNoticeKind.ContinueFailed, TimedOut with { Failure = failure, Error = error }, localization));
            }

            texts.AddRange(Enum.GetValues<AudioProcessingFailure>().Select(failure => ProcessingMessages.GetResumeProblem(Question with { Failure = failure, Error = error }, localization).Text));
            texts.AddRange(Enum.GetValues<ExitPromptState>().Select(state => ProcessingMessages.GetExitMessage(state, new([Lost.Name], IsFailed: true, error), localization)));
        }

        texts.AddRange(Notices.Select(notice => Details(notice.Kind, notice.Status, localization) + Title(notice.Kind, notice.Status, notice.Selected, localization)));
        texts.AddRange(typeof(AppResources).GetProperties().Where(property => property.PropertyType == typeof(string)).Select(property => localization[property.Name]));
        Assert.All(texts, text => Assert.All(["HRESULT", "disconnected", "Console", "Multimedia", "mmsys"], part => Assert.DoesNotContain(part, text, StringComparison.OrdinalIgnoreCase)));
        Assert.All(["CaptureStartError", "CaptureStartAndCleanupError", "CaptureStopError"], key => Assert.DoesNotContain("{", localization[key]));
    }

    /// <summary>
    /// The names of recording applications must still be shown, because the user has to find these programs, and they read the same in every language.
    /// </summary>
    /// <param name="culture">The checked language.</param>
    [Theory]
    [MemberData(nameof(Cultures))]
    public void RecordingApplicationsAreNamed(string culture)
    {
        var error = new AudioRoutingException(AudioProcessingFailure.VirtualEndpointInUse, "Recording applications: Discord, obs64.", detail: "Discord, obs64");
        string text = ProcessingMessages.GetStatus(new(AudioProcessingState.Off, error.Failure, error), string.Empty, CreateLocalization(culture));
        Assert.EndsWith(": Discord, obs64", text);
        Assert.DoesNotContain("Recording applications", text);
    }

    /// <summary>
    /// The dialog before closing must name the original device, distinguish a missing device from a rejected one, and use a translated replacement for an
    /// unknown name. Prevents an empty place in the most important sentence of the dialog.
    /// </summary>
    /// <param name="culture">The checked language.</param>
    [Theory]
    [MemberData(nameof(Cultures))]
    public void DialogBeforeClosingNamesTheDevice(string culture)
    {
        LocalizationService localization = CreateLocalization(culture);
        PendingRestoration missing = new([Lost.Name, Other.Name]), rejected = missing with { IsFailed = true }, unknown = new([]);
        Assert.All([missing, rejected], restoration => Assert.Contains($"{Lost.Name}, {Other.Name}", ProcessingMessages.GetExitMessage(ExitPromptState.Pending, restoration, localization)));
        Assert.NotEqual(ProcessingMessages.GetExitMessage(ExitPromptState.Pending, missing, localization), ProcessingMessages.GetExitMessage(ExitPromptState.Pending, rejected, localization));
        Assert.NotEqual(ProcessingMessages.GetExitTitle(ExitPromptState.Pending, missing, localization), ProcessingMessages.GetExitTitle(ExitPromptState.Pending, rejected, localization));
        Assert.Contains(localization[nameof(AppResources.UnknownDevice)], ProcessingMessages.GetExitMessage(ExitPromptState.Pending, unknown, localization));
        Assert.Contains(localization[nameof(AppResources.UnknownDevice)], Title(ProcessingNoticeKind.RestorePending, new(AudioProcessingState.Off, Restoration: unknown), null, localization));
    }

    /// <summary>
    /// After the restoration the dialog must have its own title, name the device, say that processing is off with the usual term, and must not repeat the
    /// warnings of its first form. The two buttons and the unconfirmed result must be distinguishable too. Prevents a dialog that still calls the device
    /// unavailable, or two situations that read the same.
    /// </summary>
    /// <param name="culture">The checked language.</param>
    [Theory]
    [MemberData(nameof(Cultures))]
    public void DialogAfterTheRestorationHasItsOwnTexts(string culture)
    {
        LocalizationService localization = CreateLocalization(culture);
        PendingRestoration restoration = new([Lost.Name]);
        ExitPromptState[] states = Enum.GetValues<ExitPromptState>();
        Assert.Equal(states.Length, states.Select(state => ProcessingMessages.GetExitTitle(state, restoration, localization)).Distinct().Count());
        Assert.Equal(states.Length, states.Select(state => ProcessingMessages.GetExitMessage(state, restoration, localization)).Distinct().Count());
        Assert.Equal(states.Length, states.Select(state => ProcessingMessages.GetExitDetails(state, localization)).Distinct().Count());
        Assert.All(states, state => Assert.Contains(Lost.Name, ProcessingMessages.GetExitMessage(state, restoration, localization)));
        Assert.Equal(5, new[] { nameof(AppResources.ExitApply), nameof(AppResources.ExitWithoutRestoring), nameof(AppResources.OutputLossCancel), nameof(AppResources.ExitClose), nameof(AppResources.ExitStay) }.Select(key => localization[key]).Distinct().Count());

        // The project owner suggested "disabled" for the English dialog; every other language uses the term of the main page.
        string off = culture == "en" ? "Audio processing is disabled" : localization[nameof(AppResources.ProcessingOff)];
        Assert.All([ExitPromptState.Restored, ExitPromptState.Changed], state => Assert.Contains(off, ProcessingMessages.GetExitDetails(state, localization)));
    }

    /// <summary>
    /// The question after a sleep must name the device in both situations, and every failure of a confirmed start must have its own text that does not ask
    /// to select a device, because the dialog has no device list. A missing device needs no second explanation. Prevents a dialog that does not say what
    /// went wrong, or that asks for something impossible.
    /// </summary>
    /// <param name="culture">The checked language.</param>
    [Theory]
    [MemberData(nameof(Cultures))]
    public void QuestionAfterASleepExplainsEverySituation(string culture)
    {
        LocalizationService localization = CreateLocalization(culture);
        string available = ProcessingMessages.GetResumeDevice(true, Lost.Name, localization), missing = ProcessingMessages.GetResumeDevice(false, Lost.Name, localization);
        Assert.NotEqual(available, missing);
        Assert.All([available, missing], text => Assert.Contains(Lost.Name, text));
        Assert.Equal((string.Empty, string.Empty), ProcessingMessages.GetResumeProblem(Question, localization));
        Assert.Equal((string.Empty, string.Empty), ProcessingMessages.GetResumeProblem(Question with { Failure = AudioProcessingFailure.InvalidOutput }, localization));

        AudioProcessingFailure[] failures = [.. Enum.GetValues<AudioProcessingFailure>().Where(failure => failure != AudioProcessingFailure.InvalidOutput)];
        string[] texts = [.. failures.Select(failure => ProcessingMessages.GetResumeProblem(Question with { Failure = failure }, localization).Text)];
        Assert.Equal(failures.Length, texts.Distinct().Count());
        Assert.All(texts, Assert.NotEmpty);
        Assert.DoesNotContain(localization[nameof(AppResources.ProcessingOutputError)], texts);

        (string title, string text) = ProcessingMessages.GetResumeProblem(Question with { Restoration = new([Other.Name]) }, localization);
        Assert.Contains(Other.Name, title);
        Assert.NotEmpty(text);
    }

    /// <summary>
    /// Every state must have its own status text, and without a notification its texts must be empty. Prevents a notification that stays visible after
    /// processing continued or was turned off.
    /// </summary>
    [Fact]
    public void EveryStateHasItsOwnText()
    {
        LocalizationService localization = CreateLocalization("en");
        AudioProcessingState[] states = [AudioProcessingState.Off, AudioProcessingState.Starting, AudioProcessingState.Running, AudioProcessingState.Stopping, AudioProcessingState.Suspended];
        Assert.Equal(ProcessingMessages.GetStatus(TimedOut, Lost.Name, localization), ProcessingMessages.GetStatus(new(AudioProcessingState.SleepSuspended), Lost.Name, localization));
        Assert.Equal(ProcessingMessages.GetStatus(AfterSleep, Lost.Name, localization), ProcessingMessages.GetStatus(TimedOut, Lost.Name, localization));
        Assert.Equal(ProcessingMessages.GetStatus(new(AudioProcessingState.Off), Lost.Name, localization), ProcessingMessages.GetStatus(Question, Lost.Name, localization));
        string[] texts = [.. states.Select(state => ProcessingMessages.GetStatus(new(state), Lost.Name, localization))];

        Assert.Equal(texts.Length, texts.Distinct().Count());
        Assert.Contains(Lost.Name, texts[2]);
        Assert.Empty(Title(ProcessingNoticeKind.None, new(AudioProcessingState.Running), Lost, localization));
        Assert.Empty(Details(ProcessingNoticeKind.None, new(AudioProcessingState.Running), localization));
    }

    /// <summary>Gets a notification title.</summary>
    private static string Title(ProcessingNoticeKind kind, AudioProcessingStatus status, AudioOutputDevice? selected, LocalizationService localization) => ProcessingMessages.GetNoticeTitle(kind, status, selected?.Name, localization);

    /// <summary>Gets a notification text with 17 remaining seconds and without a question.</summary>
    private static string Details(ProcessingNoticeKind kind, AudioProcessingStatus status, LocalizationService localization) => ProcessingMessages.GetNoticeDetails(kind, status, TimeSpan.FromSeconds(17), null, localization);

    /// <summary>Creates a localization service that starts in a given language and stores nothing.</summary>
    /// <param name="culture">The language.</param>
    /// <returns>The service.</returns>
    internal static LocalizationService CreateLocalization(string culture) => new(CultureInfo.GetCultureInfo(culture), new EmptyLanguageStore());

    /// <summary>A store without a saved language.</summary>
    private sealed class EmptyLanguageStore : ILanguagePreferenceStore
    {
        /// <summary>Returns no language.</summary>
        public string? Read() => null;

        /// <summary>Ignores the language.</summary>
        public void Write(string cultureCode) { }
    }
}
