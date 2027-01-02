using System.Text;
using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Platform.Windows.Diagnostics;

namespace SmartQuietCinema.Tests;

/// <summary>Checks the files of the application log: one per day, ten days, a limited size, and no effect on anything else.</summary>
public sealed class LogStorageTests : IDisposable
{
    private static readonly DateOnly Today = new(2027, 1, 2);
    private readonly LogFixture _fixture = new();

    /// <summary>The first entry of a new day must begin a new file, and the finished day must keep its entries under its own date.</summary>
    [Fact]
    public void EveryDayHasItsOwnFile()
    {
        _fixture.Clock.Now = new(2027, 1, 2, 23, 59, 59, 999, TimeSpan.Zero);
        _fixture.Log.Write(LogEvents.ProcessingStopped);
        _fixture.ReadLines();
        _fixture.Clock.Now += TimeSpan.FromMilliseconds(1);
        _fixture.Log.Write(LogEvents.ProcessingStopped);

        Assert.StartsWith("2027-01-03T00:00:00.000", Assert.Single(_fixture.ReadLines()));
        Assert.StartsWith("2027-01-02T23:59:59.999", Assert.Single(File.ReadAllLines(Path.Combine(_fixture.Folder, "application-20270102-001.log"))));
    }

    /// <summary>
    /// Entries from both sides of midnight that wait together must still be divided. Prevents a file with two days when the disk was busy at midnight.
    /// </summary>
    [Fact]
    public void WaitingEntriesAreDividedAtMidnight()
    {
        bool isBlocked = true;
        _fixture.Open = path => isBlocked ? throw new IOException() : File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        for (int day = 0; day < 3; day++)
        {
            if (day > 0) _fixture.Clock.Now += TimeSpan.FromDays(1);
            _fixture.Log.Write(LogEvents.OutputReturned, day);
        }

        Assert.False(_fixture.Flush());
        isBlocked = false;

        Assert.EndsWith(": 2.", Assert.Single(_fixture.ReadLines()));
        Assert.Equal(["application-20270102-001.log", "application-20270103-001.log", LogStorage.ActiveName], _fixture.FileNames());
    }

    /// <summary>
    /// The current day and the nine days before it must stay, and the tenth day before it must disappear. The active file is the current day.
    /// </summary>
    [Fact]
    public void TenCalendarDaysAreKept()
    {
        for (int age = 1; age <= 12; age++) _fixture.AddFile($"application-{Today.AddDays(-age):yyyyMMdd}-001.log");
        _fixture.Log.Write(LogEvents.ProcessingStopped);
        Assert.True(_fixture.Flush());
        string[] lines = _fixture.ReadLines();

        Assert.Equal(Enumerable.Range(1, LogStorage.RetainedDays - 1).Select(age => $"application-{Today.AddDays(-age):yyyyMMdd}-001.log").Order(StringComparer.Ordinal).Append(LogStorage.ActiveName), _fixture.FileNames());
        Assert.EndsWith(": 3.", Assert.Single(lines, line => line.Contains("[LOG-001]")));
    }

    /// <summary>
    /// An application that runs over midnight without writing anything must remove the day that became too old by itself. Prevents old files on a computer that is never restarted.
    /// </summary>
    [Fact]
    public void MidnightRemovesOldFilesWhileTheApplicationRuns()
    {
        string old = _fixture.AddFile($"application-{Today.AddDays(1 - LogStorage.RetainedDays):yyyyMMdd}-001.log");
        _fixture.Log.Write(LogEvents.ProcessingStopped);
        _fixture.ReadLines();
        Assert.True(File.Exists(old));
        for (TimeSpan passed = TimeSpan.Zero; passed < TimeSpan.FromHours(14);)
        {
            TimeSpan pause = _fixture.Clock.NextTimer!.Value;
            Assert.InRange(pause, TimeSpan.FromSeconds(1), WindowsDiagnosticLog.MaintenanceInterval);
            _fixture.Clock.Advance(pause);
            passed += pause;
            if (_fixture.Clock.Now.Day == Today.Day) Assert.True(File.Exists(old));
            else break;
        }

        Assert.InRange(_fixture.Clock.Now, new DateTimeOffset(2027, 1, 3, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 1, 3, 0, 0, 1, TimeSpan.Zero));
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(Path.Combine(_fixture.Folder, "application-20270102-001.log")));
    }

    /// <summary>
    /// The local calendar decides, also when the clocks change: a day with 25 hours is one file, and both identical hours are unambiguous by their offset.
    /// </summary>
    [Fact]
    public void LongDayOfTheClockChangeIsOneFile()
    {
        TimeZoneInfo.AdjustmentRule rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new(1, 1, 1, 2, 0, 0), 3, 5, DayOfWeek.Sunday), TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new(1, 1, 1, 3, 0, 0), 10, 5, DayOfWeek.Sunday));
        _fixture.Clock.Zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(1), "test", "test", "test", [rule]);
        _fixture.Clock.Now = new(2027, 10, 30, 22, 0, 0, TimeSpan.Zero);
        for (int hour = 0; hour < 25; hour++)
        {
            if (hour > 0) _fixture.Clock.Now += TimeSpan.FromHours(1);
            _fixture.Log.Write(LogEvents.ProcessingStopped);
        }

        string[] lines = _fixture.ReadLines();
        Assert.Equal(25, lines.Length);
        Assert.Single(lines, line => line.StartsWith("2027-10-31T02:00:00.000+02:00"));
        Assert.Single(lines, line => line.StartsWith("2027-10-31T02:00:00.000+01:00"));

        _fixture.Clock.Now += TimeSpan.FromHours(1);
        _fixture.Log.Write(LogEvents.ProcessingStopped);
        Assert.StartsWith("2027-11-01T00:00:00.000+01:00", Assert.Single(_fixture.ReadLines()));
    }

    /// <summary>
    /// When the user sets the clock back, the entries of the earlier day must get their own file and nothing may be deleted or overwritten. Prevents lost entries after a wrong date.
    /// </summary>
    [Fact]
    public void ClockThatIsSetBackLosesNothing()
    {
        for (int i = 0; i < 2; i++)
        {
            _fixture.Clock.Now = new(2027, 1, 5, 12, 0, 0, TimeSpan.Zero);
            _fixture.Log.Write(LogEvents.OutputReturned, i);
            _fixture.ReadLines();
            _fixture.Clock.Now = new(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
            _fixture.Log.Write(LogEvents.OutputReturned, i);
            _fixture.ReadLines();
        }

        Assert.Equal(["application-20270102-001.log", "application-20270105-001.log", "application-20270105-002.log", LogStorage.ActiveName], _fixture.FileNames());
    }

    /// <summary>All files together must stay within the limit, and the oldest ones must go first, also within one day.</summary>
    [Fact]
    public void TotalSizeIsLimited()
    {
        const long Length = 3 * 1024 * 1024;
        for (int age = 1; age <= 4; age++) for (int number = 1; number <= 2; number++) _fixture.AddFile($"application-{Today.AddDays(-age):yyyyMMdd}-{number:D3}.log", Length);
        _fixture.Log.Write(LogEvents.ProcessingStopped);
        Assert.True(_fixture.Flush());
        _fixture.ReadLines();

        Assert.InRange(GetTotalSize(), 1, LogStorage.MaximumTotalBytes);
        Assert.Equal(["application-20261230-001.log", "application-20261230-002.log", "application-20261231-001.log", "application-20261231-002.log", "application-20270101-001.log", "application-20270101-002.log", LogStorage.ActiveName], _fixture.FileNames());
    }

    /// <summary>
    /// An active file that reaches its limit during one day must become an archive of that day, and the total limit must hold at every moment. Prevents a file without a limit.
    /// </summary>
    [Fact]
    public void ActiveFileIsLimited()
    {
        LogStorage storage = _fixture.CreateStorage();
        string text = new string('x', 500 * 1024) + "\n";
        for (int i = 0; i < 60; i++)
        {
            storage.Append(text, Today, isMaintained: true);
            Assert.InRange(new FileInfo(_fixture.Active).Length, 1, LogStorage.MaximumActiveBytes);
            Assert.InRange(GetTotalSize(), 1, LogStorage.MaximumTotalBytes);
        }

        Assert.Contains("application-20270102-014.log", _fixture.FileNames());
        Assert.DoesNotContain("application-20270102-001.log", _fixture.FileNames());
    }

    /// <summary>
    /// A file of an earlier version can have any size. It must be archived with its last entries when it is larger than all files together may be. Prevents a limit that one file exceeds.
    /// </summary>
    [Fact]
    public void OversizedFileKeepsItsEnd()
    {
        Directory.CreateDirectory(_fixture.Folder);
        using (FileStream file = File.Create(_fixture.Active))
        {
            file.SetLength(30 * 1024 * 1024);
            file.Seek(0, SeekOrigin.End);
            file.Write(Encoding.UTF8.GetBytes("\nsecond to last\nlast\n"));
        }

        File.SetLastWriteTimeUtc(_fixture.Active, new DateTime(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc));
        _fixture.Log.Write(LogEvents.ProcessingStopped);

        Assert.Single(_fixture.ReadLines());
        Assert.InRange(GetTotalSize(), 1, LogStorage.MaximumTotalBytes);
        Assert.Equal(["second to last", "last"], File.ReadAllLines(Path.Combine(_fixture.Folder, "application-20270101-001.log"))[^2..]);
    }

    /// <summary>
    /// Files of the earlier version must be recognized. The active one becomes an archive without a loss, and the second one disappears after ten days. Prevents a mixed format and
    /// files that stay forever.
    /// </summary>
    [Fact]
    public void EarlierFormatIsArchived()
    {
        Directory.CreateDirectory(_fixture.Folder);
        string legacy = _fixture.AddFile(LogStorage.LegacyName);
        File.WriteAllText(_fixture.Active, "2027-01-01 10:00:00.000 +01:00 Old entry.\r\n");
        File.SetLastWriteTimeUtc(_fixture.Active, new DateTime(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(legacy, new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc));
        _fixture.Log.Write(LogEvents.ProcessingStopped);
        Assert.Single(_fixture.ReadLines());
        Assert.Contains("Old entry.", File.ReadAllText(Path.Combine(_fixture.Folder, "application-20270101-001.log")));
        Assert.True(File.Exists(legacy));

        _fixture.Clock.Now += TimeSpan.FromDays(1);
        _fixture.Log.Write(LogEvents.ProcessingStopped);
        _fixture.ReadLines();
        Assert.False(File.Exists(legacy));
    }

    /// <summary>
    /// An entry that was cut off by the end of the process must not swallow the next one, and a damaged file must stay usable. Prevents an unreadable log after a power failure.
    /// </summary>
    [Fact]
    public void InterruptedEntryIsSeparated()
    {
        Directory.CreateDirectory(_fixture.Folder);
        File.WriteAllText(_fixture.Active, "2027-01-02T09:00:00.000+00:00 [INF] [DSP-0");
        _fixture.Log.Write(LogEvents.ProcessingStopped);

        string[] lines = _fixture.ReadLines();

        Assert.Equal(2, lines.Length);
        Assert.EndsWith("[DSP-003] Audio processing is off.", lines[1]);
    }

    /// <summary>
    /// When the disk becomes full within an entry, the written part must be removed again and the entry must appear once afterwards. Prevents duplicate and incomplete entries.
    /// </summary>
    [Fact]
    public void PartialWriteIsUndone()
    {
        bool isFull = false;
        _fixture.Open = path => new LimitedStream(path, () => isFull);
        _fixture.Log.Write(LogEvents.ProcessingStopped);
        byte[] before = ReadBytes();
        isFull = true;
        _fixture.Log.Write(LogEvents.OutputLost, "Speaker");
        Assert.False(_fixture.Flush());
        Assert.Equal(before, File.ReadAllBytes(_fixture.Active));
        isFull = false;

        Assert.Single(_fixture.ReadLines(), line => line.Contains("Speaker"));

        byte[] ReadBytes()
        {
            _fixture.ReadLines();
            return File.ReadAllBytes(_fixture.Active);
        }
    }

    /// <summary>
    /// An old file in use must be reported once and removed later, without an effect on the others or on new entries. Prevents that one open editor ends the cleaning.
    /// </summary>
    [Fact]
    public void LockedFileIsRemovedLater()
    {
        string locked = _fixture.AddFile("application-20261201-001.log"), free = _fixture.AddFile("application-20261202-001.log");
        using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            for (int i = 0; i < 3; i++)
            {
                _fixture.Log.Write(LogEvents.ProcessingStopped);
                _fixture.ReadLines();
            }

            Assert.True(File.Exists(locked));
            Assert.False(File.Exists(free));
            Assert.Single(_fixture.ReadLines(), line => line.Contains("[LOG-004]"));
        }

        _fixture.Clock.Advance(WindowsDiagnosticLog.MaintenanceInterval);
        Assert.False(File.Exists(locked));
    }

    /// <summary>
    /// The tests must be able to read the log while it is being written, because its maintenance adds entries on another thread. Prevents the intermittent sharing violation
    /// of <see cref="LockedFileIsRemovedLater"/> under load.
    /// </summary>
    [Fact]
    public void LogIsReadableDuringAWrite()
    {
        _fixture.Log.Write(LogEvents.ProcessingStopped);
        Assert.True(_fixture.Flush());
        // The same access and sharing as in the production code.
        using var writer = new FileStream(_fixture.Active, FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete);
        Assert.NotEmpty(_fixture.ReadLines());
    }

    /// <summary>
    /// A program that reads the active file, for example a command that follows it, must neither prevent new entries nor the change of the day.
    /// </summary>
    [Fact]
    public void ReaderDoesNotPreventTheChangeOfTheDay()
    {
        _fixture.Log.Write(LogEvents.OutputReturned, "first");
        _fixture.ReadLines();
        using FileStream reader = File.Open(_fixture.Active, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        _fixture.Clock.Now += TimeSpan.FromDays(1);
        _fixture.Log.Write(LogEvents.OutputReturned, "second");
        Assert.True(_fixture.Flush());
        using var content = new StreamReader(File.Open(_fixture.Active, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        Assert.Contains("second", content.ReadToEnd());
        Assert.Contains("first", File.ReadAllText(Path.Combine(_fixture.Folder, "application-20270102-001.log")));
    }

    /// <summary>
    /// A write-protected file must neither throw nor lose entries: they wait until the protection ends.
    /// </summary>
    [Fact]
    public void ProtectedFileKeepsTheEntriesWaiting()
    {
        _fixture.AddFile(LogStorage.ActiveName, length: 0);
        File.SetAttributes(_fixture.Active, FileAttributes.ReadOnly);
        _fixture.Log.Write(LogEvents.ProcessingStopped);
        Assert.False(_fixture.Flush());
        File.SetAttributes(_fixture.Active, FileAttributes.Normal);
        Assert.Single(_fixture.ReadLines());
    }

    /// <summary>A folder that is deleted while the application runs must be created again for the next entry.</summary>
    [Fact]
    public void MissingFolderIsCreatedAgain()
    {
        _fixture.Log.Write(LogEvents.ProcessingStopped);
        _fixture.ReadLines();
        Directory.Delete(_fixture.Folder, recursive: true);
        _fixture.Log.Write(LogEvents.ProcessingStopped);
        Assert.Single(_fixture.ReadLines());
    }

    /// <summary>
    /// Neither the age nor the size may remove a file that is not certainly an archive of this log, and no other folder of the application may be touched: recovery information,
    /// the session marker, settings and recordings. Prevents the loss of the information that restores the sound of the user.
    /// </summary>
    [Fact]
    public void OtherFilesAreNeverTouched()
    {
        string[] names = ["application-20200101.log", "application-20200101-1.log", "application-20201399-001.log", "application-20200101-001.log.bak", "my application-20200101-001.log", "application-20200101-001.txt", "notes.log", "application.log.old"];
        List<string> others = [.. names.Select(name => _fixture.AddFile(name, 4 * 1024 * 1024))];
        foreach (string path in (string[])[@"Routing\default-endpoints.json", @"Routing\applications.json", @"Session\session.json", @"Samples\20200101_120000_000\Original.wav", @"Logs\Evidence\application-20200101-001.log", "settings.json"])
        {
            others.Add(Path.Combine(_fixture.Root, path));
            Directory.CreateDirectory(Path.GetDirectoryName(others[^1])!);
            File.WriteAllText(others[^1], "keep");
            File.SetLastWriteTimeUtc(others[^1], new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        }

        string old = _fixture.AddFile("application-20200101-001.log");
        _fixture.Log.Write(LogEvents.ProcessingStopped);
        _fixture.ReadLines();
        _fixture.Clock.Advance(TimeSpan.FromDays(400));
        _fixture.ReadLines();

        Assert.False(File.Exists(old));
        Assert.All(others, path => Assert.True(File.Exists(path), path));
    }

    /// <summary>The default folder must belong to the current user and be separate from the recovery information and the recordings.</summary>
    [Fact]
    public void DefaultFolderIsResolvedForTheCurrentUser()
        => Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SmartQuietCinema", "Logs"), LogStorage.ResolveDirectory());

    /// <summary>Gets the size of all files that belong to the log.</summary>
    /// <returns>The size in bytes.</returns>
    private long GetTotalSize() => new DirectoryInfo(_fixture.Folder).GetFiles("application*.log").Sum(file => file.Length);

    /// <summary>Removes the temporary folders.</summary>
    public void Dispose() => _fixture.Dispose();

    /// <summary>A file on a disk that becomes full after the first half of a write.</summary>
    /// <param name="path">The path.</param>
    /// <param name="isFull">Whether the disk is full.</param>
    private sealed class LimitedStream(string path, Func<bool> isFull) : FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, bufferSize: 0)
    {
        /// <inheritdoc />
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Seek(0, SeekOrigin.End);
            // The other overload of the base class would call this one again.
            byte[] bytes = buffer.ToArray();
            base.Write(bytes, 0, isFull() ? bytes.Length / 2 : bytes.Length);
            if (isFull()) throw new IOException("There is not enough space on the disk.");
        }

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    }
}
