using SmartQuietCinema.Platform.Windows.Diagnostics;

namespace SmartQuietCinema.Tests;

/// <summary>Checks the log file in a temporary folder. No test touches the log of the installed application.</summary>
public sealed class WindowsDiagnosticLogTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"SmartQuietCinema.Tests.{Guid.NewGuid():N}");

    /// <summary>
    /// Entries of several writers must all be stored with the complete error, including inner errors. Prevents a log that lacks the reason the interface
    /// no longer shows.
    /// </summary>
    [Fact]
    public void EntriesContainTheCompleteError()
    {
        const int Writers = 16;
        var log = new WindowsDiagnosticLog(_directory);
        Parallel.For(0, Writers, i => log.Write($"Entry {i}.", new InvalidOperationException("Outer.", new IOException($"Inner {i}."))));
        string text = File.ReadAllText(Path.Combine(_directory, "application.log"));
        Assert.All(Enumerable.Range(0, Writers), i =>
        {
            Assert.Contains($"Entry {i}.", text);
            Assert.Contains($"Inner {i}.", text);
        });
    }

    /// <summary>
    /// A full log must continue in a new file and keep the previous one, so at most two files exist. Prevents a log that grows without limit.
    /// </summary>
    [Fact]
    public void SizeIsLimited()
    {
        const int EntryLength = 64 * 1024;
        var log = new WindowsDiagnosticLog(_directory);
        for (int i = 0; i < 40; i++) log.Write(new string('x', EntryLength));
        FileInfo[] files = new DirectoryInfo(_directory).GetFiles();
        Assert.Equal(["application.log", "application.previous.log"], files.Select(file => file.Name).Order());
        Assert.All(files, file => Assert.InRange(file.Length, EntryLength, 512 * 1024 + EntryLength + 1024));
    }

    /// <summary>
    /// A folder that cannot be created must not cause an error. Prevents a failing log from stopping audio processing.
    /// </summary>
    [Fact]
    public void UnavailableFolderIsIgnored()
    {
        Directory.CreateDirectory(_directory);
        string file = Path.Combine(_directory, "file");
        File.WriteAllText(file, string.Empty);
        new WindowsDiagnosticLog(Path.Combine(file, "Logs")).Write("Lost.", new IOException());
        Assert.Single(Directory.GetFileSystemEntries(_directory));
    }

    /// <summary>Removes the temporary folder of this test.</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
