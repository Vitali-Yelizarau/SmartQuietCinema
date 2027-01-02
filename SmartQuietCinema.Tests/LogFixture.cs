using System.Globalization;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Maui.Services;
using SmartQuietCinema.Platform.Windows.Diagnostics;

namespace SmartQuietCinema.Tests;

/// <summary>A log with the real texts in a temporary folder and with a simulated clock. Nothing touches the log or the settings of the installed application.</summary>
internal sealed class LogFixture : IDisposable, ILanguagePreferenceStore
{
    /// <summary>The longest time for a write in a test. Only a test that fails needs it.</summary>
    public static readonly TimeSpan FlushLimit = TimeSpan.FromSeconds(20);

    private WindowsDiagnosticLog? _log;

    /// <summary>Gets the root of the temporary folders.</summary>
    public string Root { get; } = Path.Combine(Path.GetTempPath(), $"SmartQuietCinema.Tests.{Guid.NewGuid():N}");

    /// <summary>Gets the log folder.</summary>
    public string Folder => Path.Combine(Root, "Logs");

    /// <summary>Gets the path of the active file.</summary>
    public string Active => Path.Combine(Folder, LogStorage.ActiveName);

    /// <summary>Gets the clock.</summary>
    public LogClock Clock { get; } = new();

    /// <summary>Gets the selected language.</summary>
    public LocalizationService Localization { get; }

    /// <summary>Gets or sets the source of the texts.</summary>
    public ILogTextSource Texts { get; set; }

    /// <summary>Gets or sets how the active file is opened, for the simulation of a full disk.</summary>
    public Func<string, Stream>? Open { get; set; }

    /// <summary>Gets or sets the private values of the simulated user.</summary>
    public LogPrivacy Privacy { get; set; } = new([], string.Empty);

    /// <summary>Selects English.</summary>
    public LogFixture()
    {
        Localization = new(CultureInfo.GetCultureInfo("en"), this);
        Texts = new LogTexts(Localization);
    }

    /// <summary>Gets the log. It is created at the first use, so a test can set everything before.</summary>
    public IDiagnosticLog Log => Writer;

    private WindowsDiagnosticLog Writer => _log ??= CreateLog();

    /// <summary>Creates a log on the same files, like another process.</summary>
    /// <param name="isMaintained">Whether it also removes old files.</param>
    /// <returns>The log.</returns>
    public WindowsDiagnosticLog CreateLog(bool isMaintained = true) => new(Texts, Clock, CreateStorage(), Privacy, isMaintained);

    /// <summary>Creates the access to the files.</summary>
    /// <returns>The storage.</returns>
    public LogStorage CreateStorage() => new(() => Folder, utc => TimeZoneInfo.ConvertTimeFromUtc(utc, Clock.Zone), Open);

    /// <summary>Writes everything that waits.</summary>
    /// <param name="limit">The longest time to wait, or null for the usual one.</param>
    /// <returns>Whether that succeeded.</returns>
    public bool Flush(TimeSpan? limit = null) => Writer.Flush(limit ?? FlushLimit);

    /// <summary>Ends the timer of the log.</summary>
    public void EndLog() => Writer.Dispose();

    /// <summary>Writes everything that waits and reads the active file.</summary>
    /// <returns>The lines.</returns>
    /// <remarks>
    /// The maintenance of the log can write its own entry on another thread after the flush. Windows refuses a reader that does not permit this writer, as
    /// <see cref="File.ReadAllLines(string)"/> does, so the file is opened like by every other program that follows a log.
    /// </remarks>
    public string[] ReadLines()
    {
        Assert.True(Flush());
        using var reader = new StreamReader(new FileStream(Active, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return [.. ReadAll(reader)];

        static IEnumerable<string> ReadAll(StreamReader reader)
        {
            while (reader.ReadLine() is string line) yield return line;
        }
    }

    /// <summary>Creates a file in the log folder.</summary>
    /// <param name="name">The name.</param>
    /// <param name="length">The size in bytes.</param>
    /// <returns>The path.</returns>
    public string AddFile(string name, long length = 10)
    {
        Directory.CreateDirectory(Folder);
        string path = Path.Combine(Folder, name);
        using FileStream file = File.Create(path);
        file.SetLength(length);
        return path;
    }

    /// <summary>Gets the names of the files in the log folder.</summary>
    /// <returns>The sorted names.</returns>
    public IEnumerable<string> FileNames() => Directory.GetFiles(Folder).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal);

    /// <inheritdoc />
    string? ILanguagePreferenceStore.Read() => null;

    /// <inheritdoc />
    void ILanguagePreferenceStore.Write(string cultureCode) { }

    /// <summary>Waits for a running write and removes the temporary folders.</summary>
    public void Dispose()
    {
        _log?.Flush(FlushLimit);
        _log?.Dispose();
        if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
    }
}
