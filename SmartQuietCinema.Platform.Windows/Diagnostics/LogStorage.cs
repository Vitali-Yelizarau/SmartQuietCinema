using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SmartQuietCinema.Platform.Windows.Diagnostics
{
    /// <summary>
    /// Keeps the log files: the active file "application.log" with the entries of one day, and archives named "application-yyyyMMdd-NNN.log". It limits their age and
    /// their total size. Not thread-safe; <see cref="WindowsDiagnosticLog"/> calls it from one thread at a time.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only files directly in the log folder whose complete name matches one of these patterns are ever changed, plus "application.previous.log" of earlier
    /// versions. Recovery information, settings and recordings are in other folders, and other files in the log folder are left alone.
    /// </para>
    /// <para>
    /// The day of a file comes from its content or its name, not from its creation time: Windows gives a new file the creation time of a file with the same name
    /// that existed some seconds ago.
    /// </para>
    /// </remarks>
    internal sealed partial class LogStorage
    {
        /// <summary>The file that receives new entries. Earlier versions of the application and existing instructions use the same name.</summary>
        public const string ActiveName = "application.log";

        /// <summary>The second file of earlier versions. It is never written anymore and disappears by the same rules as an archive.</summary>
        public const string LegacyName = "application.previous.log";

        /// <summary>The number of days that are kept, including the current one.</summary>
        public const int RetainedDays = 10;

        /// <summary>The largest total size of all log files in bytes (20 MiB).</summary>
        public const long MaximumTotalBytes = 20 * 1024 * 1024;

        /// <summary>The size in bytes at which the active file becomes an archive (2 MiB). Normal use stays far below it, so a day usually has one file.</summary>
        public const long MaximumActiveBytes = 2 * 1024 * 1024;

        /// <summary>The space for the archives. The rest is reserved for the active file, so the total size stays below its limit at every moment.</summary>
        private const long MaximumArchiveBytes = MaximumTotalBytes - MaximumActiveBytes;

        /// <summary>The number of bytes that decide about the format of a file: a byte order mark and the time of the first entry.</summary>
        private const int HeaderLength = 32;

        private const string DayFormat = "yyyyMMdd";

        private readonly Func<string> _getDirectory;
        private readonly Func<DateTime, DateTime> _toLocalTime;
        private readonly Func<string, Stream> _openActive;
        // The day of the entries in the active file. Null until it is known.
        private DateOnly? _activeDay;

        /// <summary>Creates the storage. It touches no file yet.</summary>
        /// <param name="getDirectory">Gets the log folder. Called for every access, because the folder can become available later.</param>
        /// <param name="toLocalTime">Converts a time of a file from UTC to the local calendar.</param>
        /// <param name="openActive">Opens the active file for tests that simulate a full disk, or null for the normal way.</param>
        public LogStorage(Func<string> getDirectory, Func<DateTime, DateTime> toLocalTime, Func<string, Stream>? openActive = null) => (_getDirectory, _toLocalTime, _openActive) = (getDirectory, toLocalTime, openActive ?? OpenActive);

        /// <summary>Gets the log folder of the current Windows user.</summary>
        /// <returns>The path. The folder does not have to exist.</returns>
        /// <exception cref="DirectoryNotFoundException">Windows does not know the folder for local application data.</exception>
        public static string ResolveDirectory()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
            if (string.IsNullOrWhiteSpace(localAppData)) throw new DirectoryNotFoundException("The Windows LocalAppData directory could not be resolved for the application log.");
            return Path.Combine(localAppData, "SmartQuietCinema", "Logs");
        }

        /// <summary>Checks whether a file belongs to the log, for its removal by the uninstaller.</summary>
        /// <param name="name">The file name.</param>
        /// <returns>Whether this application gives a file such a name.</returns>
        internal static bool IsOwnName(string name) => name.Equals(ActiveName, StringComparison.OrdinalIgnoreCase) || name.Equals(LegacyName, StringComparison.OrdinalIgnoreCase) || ArchiveName().IsMatch(name);

        /// <summary>Matches the name of an archive.</summary>
        /// <returns>The compiled expression.</returns>
        [GeneratedRegex(@"^application-(?<day>\d{8})-(?<number>\d{3,9})\.log$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex ArchiveName();

        /// <summary>Adds complete lines to the active file. Starts a new file first when the day has changed or the file is full.</summary>
        /// <param name="text">The lines, all from one day.</param>
        /// <param name="day">The day of the lines.</param>
        /// <param name="isMaintained">Whether this process may move and delete files. Another process only adds lines.</param>
        /// <exception cref="IOException">The lines were not stored. A part that was written already has been removed again if possible.</exception>
        public void Append(string text, DateOnly day, bool isMaintained)
        {
            string directory = _getDirectory();
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, ActiveName);
            byte[] content = Encoding.UTF8.GetBytes(text);
            if (isMaintained) ArchiveIfNeeded(directory, day, content.Length);
            using Stream file = _openActive(path);
            long length = file.Length;
            if (length + content.Length > MaximumActiveBytes) throw new IOException("The active log file is full and cannot be archived now.");
            try
            {
                // Windows PowerShell 5.1 recognizes UTF-8 only by the byte order mark.
                if (length == 0) file.Write(Encoding.UTF8.Preamble);
                else
                {
                    // An earlier write can have been interrupted by the end of the process. The next entry must still begin on its own line.
                    file.Seek(-1, SeekOrigin.End);
                    if (file.ReadByte() != '\n') file.Write(Encoding.UTF8.GetBytes(Environment.NewLine));
                }

                file.Write(content);
                file.Flush();
            }
            catch (Exception)
            {
                try { file.SetLength(length); }
                catch (Exception) { } // The next write begins on a new line.
                throw;
            }
        }

        /// <summary>Starts a new file if the day has changed, and removes archives that are too old or do not fit into the size limit.</summary>
        /// <param name="today">The current day. This day and the nine days before it are kept.</param>
        /// <returns>The numbers of removed files and of files that should be removed but are in use.</returns>
        public (int Removed, int Locked) Maintain(DateOnly today)
        {
            string directory = _getDirectory();
            if (!Directory.Exists(directory)) return default;
            ArchiveIfNeeded(directory, today, addedBytes: 0);
            DateOnly oldest = today.AddDays(1 - RetainedDays);
            int removed = 0, locked = 0;
            foreach (Archive archive in FindArchives(directory).Where(archive => archive.Day < oldest))
            {
                if (TryDelete(archive.File)) removed++;
                else locked++;
            }

            (bool hasRoom, int more) = MakeRoom(directory, 0);
            return (removed + more, hasRoom ? locked : Math.Max(locked, 1));
        }

        /// <summary>Opens the active file. Other programs can read, move and delete it meanwhile, and a second writer has to wait.</summary>
        /// <param name="path">The path.</param>
        /// <returns>The file at its end, without a buffer, so an error belongs to the write that caused it.</returns>
        private static FileStream OpenActive(string path)
        {
            var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete, bufferSize: 0);
            file.Seek(0, SeekOrigin.End);
            return file;
        }

        /// <summary>Turns the active file into an archive when it belongs to another day, has an older format, or has no room left.</summary>
        /// <param name="directory">The log folder.</param>
        /// <param name="day">The day of the next entry. Also a day before the one of the file starts a new file, because the clock can be set back.</param>
        /// <param name="addedBytes">The size of the next entries.</param>
        /// <remarks>When the file cannot be moved because another program uses it, it stays active, and the next call tries again.</remarks>
        private void ArchiveIfNeeded(string directory, DateOnly day, int addedBytes)
        {
            var active = new FileInfo(Path.Combine(directory, ActiveName));
            if (!active.Exists || active.Length == 0)
            {
                _activeDay = day;
                return;
            }

            _activeDay ??= ReadDay(active);
            if (_activeDay == day && active.Length + addedBytes <= MaximumActiveBytes) return;
            if (TryArchive(directory, active, _activeDay ?? GetWriteDay(active))) _activeDay = day;
        }

        /// <summary>Reads the day of a file from its first entry.</summary>
        /// <param name="file">The file.</param>
        /// <returns>The day, or null when the file begins in another way, for example in the format of an earlier version.</returns>
        private static DateOnly? ReadDay(FileInfo file)
        {
            try
            {
                using var content = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                byte[] header = new byte[HeaderLength];
                string start = Encoding.UTF8.GetString(header, 0, content.ReadAtLeast(header, header.Length, throwOnEndOfStream: false)).TrimStart('\uFEFF');
                const string Example = "yyyy-MM-dd";
                return start.Length > Example.Length && start[Example.Length] == 'T' && DateOnly.TryParseExact(start[..Example.Length], Example, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day) ? day : null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return null; }
        }

        /// <summary>Gets the day on which a file was written last.</summary>
        /// <param name="file">The file.</param>
        /// <returns>The day in the local calendar.</returns>
        private DateOnly GetWriteDay(FileInfo file) => DateOnly.FromDateTime(_toLocalTime(file.LastWriteTimeUtc));

        /// <summary>Moves the active file to a free archive name and keeps the size limit.</summary>
        /// <param name="directory">The log folder.</param>
        /// <param name="active">The active file.</param>
        /// <param name="day">The day of its entries.</param>
        /// <returns>Whether the active name is free now.</returns>
        private bool TryArchive(string directory, FileInfo active, DateOnly day)
        {
            try
            {
                if (active.Length > MaximumArchiveBytes)
                {
                    KeepEnd(active.FullName);
                    active.Refresh();
                }

                if (!MakeRoom(directory, active.Length).HasRoom) return false;
                int number = FindArchives(directory).Where(archive => archive.Day == day).Select(archive => archive.Number).DefaultIfEmpty().Max() + 1;
                string target = Path.Combine(directory, string.Create(CultureInfo.InvariantCulture, $"application-{day.ToString(DayFormat, CultureInfo.InvariantCulture)}-{number:D3}.log"));
                try { File.Move(active.FullName, target); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { CopyAndEmpty(active.FullName, target); }
                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return false; }
        }

        /// <summary>
        /// Archives a file that cannot be moved because another program has opened it for reading, for example a command that follows the log.
        /// </summary>
        /// <param name="source">The active file, which is empty afterwards.</param>
        /// <param name="target">The new archive.</param>
        private static void CopyAndEmpty(string source, string target)
        {
            using var content = new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            try
            {
                using var copy = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                content.CopyTo(copy);
            }
            catch (Exception)
            {
                TryDelete(new FileInfo(target)); // An incomplete copy would repeat the entries.
                throw;
            }

            content.SetLength(0);
        }

        /// <summary>
        /// Shortens a file that is larger than all archives may be together. Only the newest entries stay. The application never writes such a file itself.
        /// </summary>
        /// <param name="path">The file.</param>
        private static void KeepEnd(string path)
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete);
            byte[] end = new byte[MaximumActiveBytes];
            file.Seek(-end.Length, SeekOrigin.End);
            file.ReadExactly(end);
            int start = Array.IndexOf(end, (byte)'\n') + 1; // The first line is probably incomplete.
            file.SetLength(0);
            file.Write(Encoding.UTF8.Preamble);
            file.Write(end.AsSpan(start));
        }

        /// <summary>Removes the oldest archives until a new one fits. A file in use is skipped.</summary>
        /// <param name="directory">The log folder.</param>
        /// <param name="bytes">The size of the new archive.</param>
        /// <returns>Whether it fits now, and how many files were removed.</returns>
        private (bool HasRoom, int Removed) MakeRoom(string directory, long bytes)
        {
            Archive[] archives = [.. FindArchives(directory)];
            long total = bytes + archives.Sum(archive => archive.File.Length);
            int removed = 0;
            foreach (Archive archive in archives)
            {
                if (total <= MaximumArchiveBytes) break;
                long length = archive.File.Length;
                if (!TryDelete(archive.File)) continue;
                total -= length;
                removed++;
            }

            return (total <= MaximumArchiveBytes, removed);
        }

        /// <summary>Finds the files that are certainly archives of this log.</summary>
        /// <param name="directory">The log folder. Its subfolders are not searched.</param>
        /// <returns>The archives from the oldest to the newest.</returns>
        private IEnumerable<Archive> FindArchives(string directory)
        {
            List<Archive> archives = [];
            foreach (FileInfo file in new DirectoryInfo(directory).EnumerateFiles())
            {
                if (file.Name.Equals(LegacyName, StringComparison.OrdinalIgnoreCase)) archives.Add(new(file, GetWriteDay(file), 0));
                else if (ArchiveName().Match(file.Name) is { Success: true } name && DateOnly.TryParseExact(name.Groups["day"].ValueSpan, DayFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day))
                    archives.Add(new(file, day, int.Parse(name.Groups["number"].ValueSpan, CultureInfo.InvariantCulture)));
            }

            return archives.OrderBy(archive => archive.Day).ThenBy(archive => archive.Number);
        }

        /// <summary>Deletes a file.</summary>
        /// <param name="file">The file.</param>
        /// <returns>Whether it is gone. False when it is in use or protected.</returns>
        private static bool TryDelete(FileInfo file)
        {
            try
            {
                file.Delete();
                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return false; }
        }

        /// <summary>One archive.</summary>
        /// <param name="File">The file.</param>
        /// <param name="Day">The day of its entries.</param>
        /// <param name="Number">The position among the archives of that day.</param>
        private readonly record struct Archive(FileInfo File, DateOnly Day, int Number);
    }
}
