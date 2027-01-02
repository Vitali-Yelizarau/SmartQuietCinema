using System.Globalization;
using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Maui.Models;
using SmartQuietCinema.Maui.Resources.Localization;
using SmartQuietCinema.Maui.Services;
using SmartQuietCinema.Maui.WinUI;
using SmartQuietCinema.Platform.Windows.Diagnostics;
using static SmartQuietCinema.Tests.AudioProcessingFixture;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Checks the beginning and the end of one run, and the reaction to an error that nobody handles. The error is only reported to the object under test: no process is
/// ended, no dialog is shown, and all devices are simulated.
/// </summary>
public sealed class ApplicationRunTests : IDisposable, ILanguagePreferenceStore
{
    private static readonly TimeSpan Timeout = AudioProcessingFixture.Timeout;
    private static readonly DefaultRenderEndpoints Originals = new(OutputId, OutputId, OutputId);
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"SmartQuietCinema.Tests.{Guid.NewGuid():N}");
    private readonly MemoryDiagnosticLog _log = new();
    private readonly List<(string Title, string Message)> _messages = [];
    private readonly LocalizationService _localization;
    private bool _isLogWritten = true;
    private int _announcements;
    private Action _onMessage = () => { };

    /// <summary>Selects English.</summary>
    public ApplicationRunTests() => _localization = new(CultureInfo.GetCultureInfo("en"), this);

    /// <summary>Gets the culture codes of all supported languages.</summary>
    public static TheoryData<string> Cultures => LogMessagesTests.Cultures;

    /// <summary>A normal run must record its start with the versions and the language and its end, remove the marker, and the next start must find nothing.</summary>
    [Fact]
    public void NormalRunIsRecorded()
    {
        ApplicationRun run = Begin();
        run.BeginClosing();
        run.End(isAudioReleased: true);
        run.End(isAudioReleased: true);

        Assert.Equal([LogEvents.ApplicationStarted, LogEvents.LanguageAtStart, LogEvents.DiagnosticModeDisabled, LogEvents.ApplicationClosed], _log.Entries.Select(entry => entry.Event));
        Assert.StartsWith("Smart Quiet Cinema 1.2.3 started. Source code: 0123456-modified, build: 89abcdef. Windows 10.0.1, process ID: ", _log.Entries[0].Message);
        Assert.Contains("(en)", _log.Entries[1].Message);
        Assert.False(Begin().Previous.IsIncomplete);
        Assert.Empty(_messages);
    }

    /// <summary>A process that disappears must be recognized by the next start with one warning, which names the cause and the time without a localized format.</summary>
    [Fact]
    public void InterruptedRunIsRecorded()
    {
        Begin();
        Assert.Equal(PreviousSessionEnd.ProcessEnded, Begin().Previous.End);
        Assert.Matches(@"Probable cause: ProcessEnded\. Start of that session: \d{4}-\d\d-\d\dT\d\d:\d\d:\d\d[+-]\d\d:\d\d\.$", Assert.Single(_log.Find(LogEvents.PreviousSessionIncomplete)).Message);
    }

    /// <summary>When the audio devices were not released, the run must count as interrupted and must not be recorded as a normal end.</summary>
    [Fact]
    public void UnreleasedAudioIsNoNormalEnd()
    {
        ApplicationRun run = Begin();
        run.BeginClosing();
        run.End(isAudioReleased: false);
        Assert.Empty(_log.Find(LogEvents.ApplicationClosed));
        Assert.Equal(PreviousSessionEnd.ShutdownInterrupted, Begin().Previous.End);
    }

    /// <summary>
    /// A fatal error while processing runs: the outputs must be restored by the normal rules, the recovery state must be removed by that restoration, and the message must say so. The next
    /// start must know about the error and have nothing to restore.
    /// </summary>
    [Fact]
    public async Task FatalErrorRestoresTheOutputs()
    {
        var audio = new AudioProcessingFixture();
        Assert.True(await audio.Controller.StartAsync(OutputId).WaitAsync(Timeout));
        Assert.NotEqual(Originals, audio.Defaults.Current);
        ApplicationRun run = Begin();
        run.Attach(audio.Controller);
        var error = new InvalidOperationException("Unexpected.");

        run.ReportFatal(FatalErrorSource.UserInterface, error);

        Assert.Equal(Originals, audio.Defaults.Current);
        Assert.Null(audio.Store.Content);
        Assert.Equal(AudioProcessingState.Off, audio.Controller.Status.State);
        Assert.True(Assert.Single(audio.Routes).IsReleased);
        Assert.Same(error, Assert.Single(_log.Find(LogEvents.FatalError)).Error);
        Assert.Contains(nameof(CrashRestoration.Restored), Assert.Single(_log.Find(LogEvents.CrashRestoration)).Message);
        Assert.Equal((Text(nameof(AppResources.CrashTitle)), Join(nameof(AppResources.CrashMessage), nameof(AppResources.CrashRestored), nameof(AppResources.CrashLogged))), Assert.Single(_messages));
        Assert.Equal(1, _announcements);
        Assert.Equal(PreviousSessionEnd.FatalError, Begin().Previous.End);
    }

    /// <summary>
    /// A fatal error while the original output is missing: nothing may be guessed, the recovery state must stay for the next start, and the message must ask for that start instead of
    /// promising a restoration.
    /// </summary>
    [Fact]
    public async Task FatalErrorKeepsWhatCannotBeRestored()
    {
        var audio = new AudioProcessingFixture();
        Assert.True(await audio.Controller.StartAsync(OutputId).WaitAsync(Timeout));
        audio.Defaults.Disconnected.Add(OutputId);
        ApplicationRun run = Begin();
        run.Attach(audio.Controller);

        run.ReportFatal(FatalErrorSource.Runtime, new InvalidOperationException());

        Assert.NotNull(audio.Store.Content);
        Assert.Contains(nameof(CrashRestoration.Pending), Assert.Single(_log.Find(LogEvents.CrashRestoration)).Message);
        Assert.Equal(Join(nameof(AppResources.CrashMessage), nameof(AppResources.CrashPending), nameof(AppResources.CrashLogged)), Assert.Single(_messages).Message);

        audio.Defaults.Disconnected.Clear();
        var next = new AudioProcessingFixture(audio.Defaults, new(audio.Store.Content));
        Assert.Equal((2, 0), await next.Controller.RecoverAsync().WaitAsync(Timeout) is { IsIncomplete: false } report ? (report.RestoredOutputs, report.PendingOutputs) : default);
        Assert.Equal(Originals, next.Defaults.Current);
    }

    /// <summary>
    /// An output that the user changed during processing must stay, also after a fatal error. Prevents that an error becomes a permission to overwrite a newer choice.
    /// </summary>
    [Fact]
    public async Task FatalErrorKeepsTheChoiceOfTheUser()
    {
        var audio = new AudioProcessingFixture();
        Assert.True(await audio.Controller.StartAsync(OutputId).WaitAsync(Timeout));
        DefaultRenderEndpoints chosen = new("other", "other", OutputId);
        audio.Defaults.Current = chosen;
        ApplicationRun run = Begin();
        run.Attach(audio.Controller);
        run.ReportFatal(FatalErrorSource.Runtime, new InvalidOperationException());
        Assert.Equal(chosen, audio.Defaults.Current);
    }

    /// <summary>Without processing nothing was changed, so the message must not speak of a restoration. This also covers an error before the window exists.</summary>
    /// <param name="isAttached">Whether the audio processing exists already.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FatalErrorWithoutProcessingMentionsNoRestoration(bool isAttached)
    {
        ApplicationRun run = Begin();
        if (isAttached) run.Attach(new AudioProcessingFixture().Controller);
        run.ReportFatal(FatalErrorSource.Runtime, new InvalidOperationException());
        Assert.Equal(Join(nameof(AppResources.CrashMessage), nameof(AppResources.CrashLogged)), Assert.Single(_messages).Message);
    }

    /// <summary>
    /// Several sources can report the same error, and the handling can cause another one. Only one message may appear, and a caller that comes later must not wait for it. Prevents
    /// several dialogs and a deadlock.
    /// </summary>
    [Fact]
    public async Task OnlyTheFirstFatalErrorIsReported()
    {
        ApplicationRun run = Begin();
        _onMessage = () => run.ReportFatal(FatalErrorSource.UserInterface, new InvalidOperationException("Nested."));
        run.ReportFatal(FatalErrorSource.Runtime, new InvalidOperationException("First."));
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => run.ReportFatal(FatalErrorSource.Runtime, new InvalidOperationException("Later."))))).WaitAsync(Timeout);

        Assert.Single(_messages);
        Assert.Equal("First.", Assert.Single(_log.Find(LogEvents.FatalError)).Error!.Message);
        Assert.Equal(1, _announcements);
    }

    /// <summary>A message may refer to the log only when the error is stored there. Prevents that the user looks for details that do not exist.</summary>
    [Fact]
    public void UnwrittenLogIsNotPromised()
    {
        _isLogWritten = false;
        Begin().ReportFatal(FatalErrorSource.Runtime, new InvalidOperationException());
        Assert.Equal(Text(nameof(AppResources.CrashMessage)), Assert.Single(_messages).Message);
    }

    /// <summary>
    /// An error after the normal end must be recorded but show nothing, because the outputs are restored and the user has left. The marker must stay removed.
    /// </summary>
    [Fact]
    public void ErrorAfterTheEndShowsNothing()
    {
        ApplicationRun run = Begin();
        run.End(isAudioReleased: true);
        run.ReportFatal(FatalErrorSource.Runtime, new InvalidOperationException());
        Assert.Single(_log.Find(LogEvents.FatalError));
        Assert.Empty(_messages);
        Assert.False(Begin().Previous.IsIncomplete);
    }

    /// <summary>The window can still close while the message is open. This must not remove the knowledge about the error.</summary>
    [Fact]
    public void EndAfterAFatalErrorKeepsTheMarker()
    {
        ApplicationRun run = Begin();
        run.ReportFatal(FatalErrorSource.Runtime, new InvalidOperationException());
        run.BeginClosing();
        run.End(isAudioReleased: true);
        Assert.Empty(_log.Find(LogEvents.ApplicationClosed));
        Assert.Equal(PreviousSessionEnd.FatalError, Begin().Previous.End);
    }

    /// <summary>A message that cannot be shown, and a marker that cannot be written, must not cause another error.</summary>
    [Fact]
    public void FailuresDuringTheHandlingDoNotEscape()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_folder)!);
        File.WriteAllText(_folder, string.Empty);
        _onMessage = () => throw new InvalidOperationException();
        ApplicationRun run = Begin();
        run.ReportFatal(FatalErrorSource.Runtime, new InvalidOperationException());
        Assert.Equal(2, _log.Find(LogEvents.SessionMarkerFailed).Count);
        File.Delete(_folder);
    }

    /// <summary>An error of a forgotten background task must be recorded and must not end anything, because the runtime also continues.</summary>
    [Fact]
    public void UnobservedTaskErrorIsOnlyRecorded()
    {
        ApplicationRun run = Begin();
        run.ReportUnobserved(new AggregateException(new IOException("Lost.")));
        run.End(isAudioReleased: true);
        Assert.Single(_log.Find(LogEvents.BackgroundTaskFailed));
        Assert.Single(_log.Find(LogEvents.ApplicationClosed));
        Assert.Empty(_messages);
    }

    /// <summary>The message must be complete in every language, without a technical detail.</summary>
    /// <param name="culture">The language.</param>
    [Theory]
    [MemberData(nameof(Cultures))]
    public void MessageIsLocalized(string culture)
    {
        _localization.SetLanguage(culture);
        string message = Begin().GetMessage(CrashRestoration.Failed, isLogged: true);
        Assert.Equal(3, message.Split(Environment.NewLine + Environment.NewLine).Length);
        Assert.Contains("Smart Quiet Cinema", message);
        Assert.DoesNotContain("Exception", message);
        if (culture == "ru") Assert.StartsWith("Во время работы Smart Quiet Cinema произошла непредвиденная ошибка.", message);
    }

    /// <summary>Starts a run over the same marker, like a new process.</summary>
    /// <returns>The run.</returns>
    private ApplicationRun Begin()
    {
        var run = new ApplicationRun(_localization, _log, _ => _isLogWritten, new SessionMarker(() => _folder, TimeProvider.System, () => TimeSpan.FromDays(1)), (title, message) =>
        {
            _messages.Add((title, message));
            _onMessage();
        }, () => _announcements++);
        run.Begin(new("1.2.3", "0123456-modified", "89abcdef"), "10.0.1", isDiagnosticMode: false);
        return run;
    }

    /// <summary>Gets a text in the current language.</summary>
    /// <param name="key">The resource key.</param>
    /// <returns>The text.</returns>
    private string Text(string key) => _localization[key];

    /// <summary>Joins texts like the message.</summary>
    /// <param name="keys">The resource keys.</param>
    /// <returns>The message.</returns>
    private string Join(params string[] keys) => string.Join(Environment.NewLine + Environment.NewLine, keys.Select(Text));

    /// <inheritdoc />
    string? ILanguagePreferenceStore.Read() => null;

    /// <inheritdoc />
    void ILanguagePreferenceStore.Write(string cultureCode) { }

    /// <summary>Removes the temporary folder.</summary>
    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }
}
