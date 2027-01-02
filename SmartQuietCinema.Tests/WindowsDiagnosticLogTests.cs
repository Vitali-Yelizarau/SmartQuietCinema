using System.Globalization;
using System.Text.RegularExpressions;
using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Maui.Models;
using SmartQuietCinema.Platform.Windows.Diagnostics;

namespace SmartQuietCinema.Tests;

/// <summary>Checks the entries of the application log, its queue and its behavior when the disk fails. <see cref="LogStorageTests"/> checks the files.</summary>
public sealed partial class WindowsDiagnosticLogTests : IDisposable
{
    private readonly LogFixture _fixture = new();

    /// <summary>Gets the culture codes of all supported languages.</summary>
    public static TheoryData<string> Cultures => LogMessagesTests.Cultures;

    /// <summary>Matches the language-neutral beginning of an entry.</summary>
    /// <returns>The compiled expression.</returns>
    [GeneratedRegex(@"^(?<time>\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}[+-]\d\d:\d\d) \[(?<severity>INF|WRN|ERR|FTL)\] \[(?<id>[A-Z]{3}-\d{3})\] (?<text>\S.*)$")]
    private static partial Regex Entry();

    /// <summary>
    /// The same event must have a localized text and the same identifier, severity and time in every language. Prevents a log that a script can only read in one language.
    /// </summary>
    /// <param name="culture">The selected language.</param>
    [Theory]
    [MemberData(nameof(Cultures))]
    public void EntryIsLocalizedWithANeutralBeginning(string culture)
    {
        _fixture.Clock.Zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(5.5), "test", "test");
        _fixture.Localization.SetLanguage(culture);
        _fixture.Log.Write(LogEvents.ProcessingStarted, "Speaker", 48000, 2);

        Match entry = Entry().Match(Assert.Single(_fixture.ReadLines()));

        Assert.Equal(("2027-01-02T15:30:00.000+05:30", "INF", "DSP-002"), (entry.Groups["time"].Value, entry.Groups["severity"].Value, entry.Groups["id"].Value));
        string text = SmartQuietCinema.Maui.Services.LogTexts.Resources.GetString("DSP-002", CultureInfo.GetCultureInfo(culture))!;
        Assert.Equal(string.Format(CultureInfo.InvariantCulture, text, "Speaker", 48000, 2), entry.Groups["text"].Value);
    }

    /// <summary>
    /// After a change of the language new entries must use it, and older ones must stay as they are. An entry that is not written yet keeps the language of its moment.
    /// </summary>
    [Fact]
    public void LanguageChangeAppliesToLaterEntries()
    {
        _fixture.Log.Write(LogEvents.ProcessingStopped);
        string before = Assert.Single(_fixture.ReadLines());
        _fixture.Localization.SetLanguage("ru");
        _fixture.Log.Write(LogEvents.ProcessingStopped);
        _fixture.Localization.SetLanguage("de");
        _fixture.Log.Write(LogEvents.ProcessingStopped);

        Assert.Equal([before, "2027-01-02T10:00:00.000+00:00 [INF] [DSP-003] Обработка звука выключена.", "2027-01-02T10:00:00.000+00:00 [INF] [DSP-003] Die Audioverarbeitung ist deaktiviert."], _fixture.ReadLines());
        Assert.EndsWith("Audio processing is off.", before);
    }

    /// <summary>
    /// A missing or damaged translation must be replaced by the English text, and without any text the identifier and the values must remain. Prevents the loss of an
    /// entry because of a resource.
    /// </summary>
    /// <param name="translation">The translation, or null.</param>
    /// <param name="english">The English text, or null.</param>
    /// <param name="expected">The text of the entry.</param>
    [Theory]
    [InlineData(null, "Lost: {0}", "Lost: Speaker")]
    [InlineData("Verloren: {7}", "Lost: {0}", "Lost: Speaker")]
    [InlineData("Verloren: {", "Lost: {0}", "Lost: Speaker")]
    [InlineData(null, null, "Speaker")]
    [InlineData("throw", null, "Speaker")]
    public void MissingTranslationFallsBackToEnglish(string? translation, string? english, string expected)
    {
        _fixture.Texts = new Texts(CultureInfo.GetCultureInfo("de"), culture => culture.Equals(CultureInfo.InvariantCulture) ? english : translation == "throw" ? throw new InvalidOperationException() : translation);
        _fixture.Log.Write(LogEvents.OutputLost, "Speaker");

        Assert.Equal($"2027-01-02T10:00:00.000+00:00 [WRN] [AUD-005] {expected}", Assert.Single(_fixture.ReadLines()));
    }

    /// <summary>
    /// The technical details of an error must follow in the original language with the type, the code, the inner error and the stack trace. Every line must be indented, so
    /// only entries begin at the left. Prevents a translated or missing reason.
    /// </summary>
    [Fact]
    public void ErrorIsWrittenCompletelyAndUntranslated()
    {
        _fixture.Localization.SetLanguage("uk");
        try { throw new InvalidOperationException("Outer.\r\n2027-01-02T10:00:00.000+00:00 [FTL] [FTL-001] Imitation", new IOException("Inner.")); }
        catch (InvalidOperationException error) { _fixture.Log.Write(LogEvents.OperationFailed, error, LogOperation.SoundSettings); }

        string[] lines = _fixture.ReadLines();

        Assert.Contains("SoundSettings", lines[0]);
        Assert.Contains("Програма", lines[0]);
        Assert.Equal("    HRESULT: 0x80131509", lines[1]);
        Assert.All(lines[1..], line => Assert.StartsWith("    ", line));
        Assert.Contains(lines, line => line.Contains("System.InvalidOperationException: Outer."));
        Assert.Contains(lines, line => line.Contains("System.IO.IOException: Inner."));
        Assert.Contains(lines, line => line.Contains(nameof(ErrorIsWrittenCompletelyAndUntranslated)));
    }

    /// <summary>
    /// The account name, private folders and the folders of the developer must not reach the file, neither in a value nor in an error, and a name with a line break must not
    /// imitate an entry. Everything else of the error must stay.
    /// </summary>
    [Fact]
    public void PrivateInformationIsRemoved()
    {
        _fixture.Privacy = new([(@"C:\Users\Somebody", "%USERPROFILE%"), (@"C:\Users\Somebody\AppData\Local", "%LOCALAPPDATA%")], "Somebody");
        _fixture.Log.Write(LogEvents.OutputLost, "Headphones of Somebody\r\n[FTL]");
        _fixture.Log.Write(LogEvents.SettingFailed, new IOException(@"Access to 'c:\users\somebody\AppData\Local\App\x.json' and 'D:\Users\Other\y' was denied."), LogOperation.InterfaceLanguage);
        try { throw new InvalidOperationException("Traced."); }
        catch (InvalidOperationException error) { _fixture.Log.Write(LogEvents.BackgroundTaskFailed, error); }

        string text = string.Join('\n', _fixture.ReadLines());

        Assert.DoesNotContain("somebody", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Other", text);
        Assert.DoesNotContain(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..")), text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Headphones of %USERNAME%  [FTL]", text);
        Assert.Contains(@"%LOCALAPPDATA%\App\x.json", text);
        Assert.Contains($" in {nameof(WindowsDiagnosticLogTests)}.cs:line ", text);
    }

    /// <summary>
    /// A very long name and a very long error must be shortened with a mark. Prevents one entry that fills the log.
    /// </summary>
    [Fact]
    public void LongValuesAreShortened()
    {
        _fixture.Log.Write(LogEvents.SettingFailed, new IOException(new string('y', 1_000_000)), new string('x', 1_000_000));
        string[] lines = _fixture.ReadLines();
        Assert.Equal(3, lines.Length);
        Assert.InRange(new FileInfo(_fixture.Active).Length, 1, 20_000);
        Assert.Contains("[...]", lines[0]);
        Assert.EndsWith("[...]", lines[2]);
    }

    /// <summary>
    /// Entries of many threads must all be stored completely, each on its own line. Prevents lost or mixed entries when the interface and background tasks write together.
    /// </summary>
    [Fact]
    public void ConcurrentWritersLoseNothing()
    {
        const int Writers = 8, Entries = 50;
        // The fixture creates the log at its first use, which must not happen on several threads.
        IDiagnosticLog log = _fixture.Log;
        Parallel.For(0, Writers, writer => { for (int i = 0; i < Entries; i++) log.Write(LogEvents.OutputReturned, $"<{writer}.{i}>"); });

        string[] lines = _fixture.ReadLines();

        Assert.Equal(Writers * Entries, lines.Length);
        Assert.All(lines, line => Assert.Matches(Entry(), line));
        Assert.Equal(Writers * Entries, lines.Select(line => line[line.IndexOf('<')..]).Distinct().Count());
        // The entries of one thread keep their order.
        Assert.All(Enumerable.Range(0, Writers), writer => Assert.Equal(Enumerable.Range(0, Entries).Select(i => $"<{writer}.{i}>."), lines.Where(line => line.Contains($"<{writer}.")).Select(line => line[line.IndexOf('<')..])));
    }

    /// <summary>
    /// A repeated warning must be written a few times and then only counted, and the number must follow. Another warning must not be affected. Prevents an error in a loop
    /// that fills the log, and the impression that it happened only once.
    /// </summary>
    [Fact]
    public void RepeatedErrorsAreCounted()
    {
        for (int i = 0; i < 10; i++) _fixture.Log.Write(LogEvents.OperationFailed, new IOException("Same."), LogOperation.SoundSettings);
        _fixture.Log.Write(LogEvents.OperationFailed, new IOException("Other."), LogOperation.SoundSettings);
        _fixture.Clock.Advance(WindowsDiagnosticLog.RepetitionPeriod);
        for (int i = 0; i < 2; i++) _fixture.Log.Write(LogEvents.OperationFailed, new IOException("Same."), LogOperation.SoundSettings);

        string[] entries = [.. _fixture.ReadLines().Where(line => line[0] != ' ')];

        Assert.Equal(WindowsDiagnosticLog.MaximumRepetitions + 1 + 2, entries.Count(line => line.Contains("[ERR-001]")));
        Assert.EndsWith("Event: ERR-001, number: 7.", Assert.Single(entries, line => line.Contains("[LOG-003]")));
    }

    /// <summary>Information must never be counted as a repetition, because every change of the state is part of the history.</summary>
    [Fact]
    public void RepeatedInformationIsWritten()
    {
        for (int i = 0; i < 10; i++) _fixture.Log.Write(LogEvents.ProcessingStopped);
        Assert.Equal(10, _fixture.ReadLines().Length);
    }

    /// <summary>
    /// While the disk is full, the queue must stay within its limit, keep room for errors, and count what is lost. When there is space again, everything that waited and the
    /// number must be written in order. Prevents unlimited memory and a gap that nobody notices.
    /// </summary>
    [Fact]
    public void FullDiskKeepsALimitedQueue()
    {
        bool isFull = true;
        _fixture.Open = path => isFull ? throw new IOException("There is not enough space on the disk.", unchecked((int)0x80070070)) : File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        const int Information = WindowsDiagnosticLog.QueueCapacity - WindowsDiagnosticLog.ReservedCapacity, Excess = 25;
        for (int i = 0; i < Information + Excess; i++) _fixture.Log.Write(LogEvents.OutputReturned, i);
        _fixture.Log.Write(LogEvents.FatalError, new InvalidOperationException("Last."), LogOperation.ExitDialog);
        Assert.False(_fixture.Flush());
        isFull = false;

        string[] entries = [.. _fixture.ReadLines().Where(line => line[0] != ' ')];

        Assert.Equal(Information + 2, entries.Length);
        Assert.EndsWith(": 0.", entries[0]);
        Assert.Contains("[FTL-001]", entries[^2]);
        Assert.EndsWith($": {Excess}.", entries[^1]);
        Assert.Contains("[LOG-002]", entries[^1]);
    }

    /// <summary>
    /// A failed write must be repeated by itself with growing pauses and then only with the hourly check. Prevents both an endless loop and entries that are never written.
    /// </summary>
    [Fact]
    public void FailedWriteIsRepeatedALimitedNumberOfTimes()
    {
        int attempts = 0;
        _fixture.Open = _ => { attempts++; throw new UnauthorizedAccessException(); };
        _fixture.Log.Write(LogEvents.ProcessingStopped);
        Assert.False(_fixture.Flush());
        List<TimeSpan> pauses = [];
        for (int i = 0; i < 12; i++)
        {
            pauses.Add(_fixture.Clock.NextTimer!.Value);
            _fixture.Clock.Advance(pauses[^1]);
        }

        Assert.All(pauses[..6].Zip(pauses[1..7]), pair => Assert.Equal(2 * pair.First, pair.Second));
        Assert.Equal(WindowsDiagnosticLog.MaintenanceInterval, pauses[^1]);
        Assert.InRange(attempts, 13, 14); // The write of the pool can have been the first one.
    }

    /// <summary>
    /// A folder that cannot be created, and a source of texts that fails, must neither throw nor block. Prevents a log that stops audio processing or the restoration of outputs.
    /// </summary>
    [Fact]
    public void LogNeverThrows()
    {
        Directory.CreateDirectory(_fixture.Root);
        File.WriteAllText(_fixture.Folder, "A file where the folder should be.");
        _fixture.Log.Write(LogEvents.ProcessingStopped);
        Assert.False(_fixture.Flush());
        _fixture.Texts = new Texts(null!, _ => throw new InvalidOperationException());
        using WindowsDiagnosticLog broken = _fixture.CreateLog();
        broken.Write(LogEvents.ProcessingStopped, null);
        broken.Write(LogEvents.FatalError, new UnprintableException());
        Assert.Equal("A file where the folder should be.", File.ReadAllText(_fixture.Folder));
        File.Delete(_fixture.Folder);
    }

    /// <summary>An error whose own description fails must still be recorded with its type. Prevents that the worst errors are the ones without an entry.</summary>
    [Fact]
    public void UnprintableErrorIsRecorded()
    {
        _fixture.Log.Write(LogEvents.FatalError, new UnprintableException(), LogOperation.ExitDialog);
        Assert.Contains(_fixture.ReadLines(), line => line.Contains(nameof(UnprintableException)));
    }

    /// <summary>
    /// A disk that does not respond must not delay the end of the application longer than the limit, and the result must say that the entry is not stored. Prevents a window that
    /// does not close, and a message that refers to a log without the error.
    /// </summary>
    [Fact]
    public void FlushIsLimited()
    {
        using var release = new ManualResetEventSlim();
        _fixture.Open = path =>
        {
            release.Wait(LogFixture.FlushLimit);
            return File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        };
        _fixture.Log.Write(LogEvents.ProcessingStopped);
        long started = Environment.TickCount64;
        Assert.False(_fixture.Flush(TimeSpan.FromMilliseconds(50)));
        Assert.InRange(Environment.TickCount64 - started, 0, LogFixture.FlushLimit.TotalMilliseconds / 2);
        release.Set();
        Assert.Single(_fixture.ReadLines());
    }

    /// <summary>Entries after the end of the log must still be stored, because an error can occur while the process is ending.</summary>
    [Fact]
    public void DisposedLogStillWrites()
    {
        _fixture.EndLog();
        _fixture.Log.Write(LogEvents.ApplicationClosed);
        Assert.Single(_fixture.ReadLines());
        Assert.Null(_fixture.Clock.NextTimer);
    }

    /// <summary>
    /// A start that is refused adds its entry to the file of the running application and must not move or delete anything. Prevents two processes that archive the same file.
    /// </summary>
    [Fact]
    public void RefusedStartOnlyAddsItsEntry()
    {
        _fixture.Log.Write(LogEvents.ProcessingStopped);
        _fixture.ReadLines();
        string old = _fixture.AddFile("application-20200101-001.log");
        using WindowsDiagnosticLog other = _fixture.CreateLog(isMaintained: false);
        other.Write(LogEvents.StartRefused, null, LogOperation.ExitDialog);
        Assert.True(other.Flush(LogFixture.FlushLimit));
        _fixture.Log.Write(LogEvents.ProcessingStopped);

        Assert.Equal(["DSP-003", "APP-008", "DSP-003"], _fixture.ReadLines().Select(line => Entry().Match(line).Groups["id"].Value));
        Assert.True(File.Exists(old));
    }

    /// <summary>Opening the folder must create it when it is missing, and a failure must be recorded instead of thrown. Prevents a later menu command without an effect.</summary>
    [Fact]
    public void FolderIsOpenedOnlyOnRequest()
    {
        var log = new MemoryDiagnosticLog();
        string? opened = null;
        Assert.True(new WindowsDiagnosticLogFolder(log, () => _fixture.Folder, folder => opened = folder).TryOpen());
        Assert.Equal(_fixture.Folder, opened);
        Assert.True(Directory.Exists(_fixture.Folder));
        Assert.False(new WindowsDiagnosticLogFolder(log, () => _fixture.Folder, _ => throw new InvalidOperationException()).TryOpen());
        Assert.Contains(nameof(LogOperation.LogFolder), Assert.Single(log.Entries).Message);
    }

    /// <summary>Removes the temporary folders.</summary>
    public void Dispose() => _fixture.Dispose();

    /// <summary>Simulated texts.</summary>
    /// <param name="culture">The selected language.</param>
    /// <param name="find">Finds a text.</param>
    private sealed class Texts(CultureInfo culture, Func<CultureInfo, string?> find) : ILogTextSource
    {
        /// <inheritdoc />
        public CultureInfo Culture => culture;

        /// <inheritdoc />
        public string? FindText(string key, CultureInfo culture) => find(culture);
    }

    /// <summary>An error that cannot describe itself.</summary>
    private sealed class UnprintableException : Exception
    {
        /// <inheritdoc />
        public override string Message => throw new InvalidOperationException();

        /// <inheritdoc />
        public override string ToString() => throw new InvalidOperationException();
    }
}
