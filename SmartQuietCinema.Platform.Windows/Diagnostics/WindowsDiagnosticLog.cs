using System.Diagnostics;
using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Platform.Windows.Diagnostics
{
    /// <summary>
    /// Writes the application log to the LocalAppData folder of the current user. The files stay on the computer; the application sends them nowhere.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An entry is only put into a limited queue by its caller. A thread of the pool builds the text and writes the file, and nothing runs while there is nothing to
    /// write. <see cref="Flush"/> waits for the file for a limited time, before the application closes and after a fatal error.
    /// </para>
    /// <para>
    /// The log must never become a problem itself. An error while writing keeps the entries in the queue and leads to a limited number of later attempts. When the
    /// queue is full, new entries are lost and counted. The last places are reserved for warnings and errors, because they explain most.
    /// </para>
    /// <para>
    /// The same warning or error is written a few times within one minute. After that only its number is counted and written later, so an error that repeats itself
    /// neither fills the files nor hides the other entries.
    /// </para>
    /// </remarks>
    public sealed class WindowsDiagnosticLog : IDiagnosticLog, IDisposable
    {
        /// <summary>The largest number of entries that wait for the disk. They need about one megabyte at most.</summary>
        internal const int QueueCapacity = 1000;

        /// <summary>The places of the queue that only warnings and errors can use.</summary>
        internal const int ReservedCapacity = 200;

        /// <summary>How often the same warning or error is written within <see cref="RepetitionPeriod"/>.</summary>
        internal const int MaximumRepetitions = 3;

        /// <summary>How many different warnings and errors are observed for repetitions at the same time. Further ones are simply written.</summary>
        private const int MaximumObserved = 64;

        /// <summary>The largest number of entries that are written with one access to the file. It limits the memory for the text.</summary>
        private const int BatchSize = 50;

        /// <summary>How often a failed write is repeated without a new entry. The pauses double, so the last attempt follows after about twenty minutes.</summary>
        private const int MaximumRetries = 8;

        /// <summary>The period in which repetitions are counted.</summary>
        internal static readonly TimeSpan RepetitionPeriod = TimeSpan.FromMinutes(1);

        /// <summary>The pause after the first failed write.</summary>
        internal static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

        /// <summary>
        /// The longest time between two checks of the calendar. The next midnight normally decides, but the user can change the clock or the time zone.
        /// </summary>
        internal static readonly TimeSpan MaintenanceInterval = TimeSpan.FromHours(1);

        private readonly ILogTextSource _texts;
        private readonly LogEntryFormatter _formatter;
        private readonly LogStorage _storage;
        private readonly TimeProvider _time;
        private readonly bool _isMaintained;
        private readonly ITimer? _timer;
        // Guards the queue and the repetitions. It is never held during an access to a file.
        private readonly Lock _queueLock = new();
        private readonly Queue<LogEntry> _queue = new();
        private readonly Dictionary<(string Id, string Details), Repetition> _repetitions = [];
        private int _lost;
        // Held while the file is written, so entries stay in order.
        private readonly Lock _writeLock = new();
        private DateOnly? _maintainedDay;
        private bool _hasReportedLocked;
        private int _failures;
        private long _failedAt;
        private int _isWriteScheduled;
        private volatile bool _isDisposed;

        /// <summary>Creates the log in the default folder of the current Windows user.</summary>
        /// <param name="texts">The localized texts and the selected language.</param>
        /// <param name="time">The clock and the time zone.</param>
        /// <param name="isMaintained">
        /// Whether this process starts new files and removes old ones. Only the running application does that. A start that ends with an error only adds its entry.
        /// </param>
        public WindowsDiagnosticLog(ILogTextSource texts, TimeProvider time, bool isMaintained = true)
            : this(texts, time, new LogStorage(LogStorage.ResolveDirectory, utc => TimeZoneInfo.ConvertTimeFromUtc(utc, time.LocalTimeZone)), LogPrivacy.ForCurrentUser(), isMaintained) { }

        /// <summary>Combines the parts, so tests never touch the log of the installed application.</summary>
        /// <param name="texts">The localized texts and the selected language.</param>
        /// <param name="time">The clock and the time zone.</param>
        /// <param name="storage">The files.</param>
        /// <param name="privacy">Removes private information.</param>
        /// <param name="isMaintained">Whether this process starts new files and removes old ones.</param>
        internal WindowsDiagnosticLog(ILogTextSource texts, TimeProvider time, LogStorage storage, LogPrivacy privacy, bool isMaintained = true)
        {
            (_texts, _time, _storage, _isMaintained) = (texts ?? throw new ArgumentNullException(nameof(texts)), time ?? throw new ArgumentNullException(nameof(time)), storage, isMaintained);
            _formatter = new(texts, privacy);
            if (isMaintained) _timer = time.CreateTimer(_ => OnTimer(), null, GetMaintenanceDelay(), Timeout.InfiniteTimeSpan);
        }

        /// <inheritdoc />
        public void Write(LogEvent logEvent, Exception? error, params object?[] arguments)
        {
            try
            {
                var entry = new LogEntry(logEvent, error, arguments, _time.GetLocalNow(), _texts.Culture);
                lock (_queueLock)
                {
                    ReportRepetitions(isComplete: false);
                    if (IsRepetition(entry)) return;
                    Enqueue(entry);
                }

                ScheduleWrite();
            }
            catch (Exception exception) { Debug.WriteLine($"[SmartQuietCinema] An entry was not recorded: {exception}"); }
        }

        /// <summary>Waits until all entries are in the file, for example because the process is about to end.</summary>
        /// <param name="limit">The longest time to wait. A disk that does not respond cannot keep the application open.</param>
        /// <returns>Whether everything was written. Only then may a message refer to the log.</returns>
        /// <remarks>
        /// The file is written by a new thread: after a fatal error the thread pool can be exhausted, and the time limit must also hold while the system
        /// executes a write.
        /// </remarks>
        public bool Flush(TimeSpan limit)
        {
            try
            {
                lock (_queueLock) ReportRepetitions(isComplete: true);
                bool isWritten = false;
                var writer = new Thread(() => isWritten = WriteQueue()) { IsBackground = true, Name = "Log flush" };
                writer.Start();
                return writer.Join(limit) && isWritten;
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"[SmartQuietCinema] The log was not flushed: {exception}");
                return false;
            }
        }

        /// <summary>Ends the calendar checks and the repeated attempts. Later entries are still written. Call <see cref="Flush"/> first.</summary>
        public void Dispose()
        {
            _isDisposed = true;
            _timer?.Dispose();
        }

        /// <summary>Adds an entry to the queue, or counts it as lost. The caller holds the queue lock.</summary>
        /// <param name="entry">The entry.</param>
        private void Enqueue(LogEntry entry)
        {
            int capacity = entry.Event.Severity == LogSeverity.Information ? QueueCapacity - ReservedCapacity : QueueCapacity;
            if (_queue.Count < capacity) _queue.Enqueue(entry);
            else _lost++;
        }

        /// <summary>Checks whether a warning or an error repeats itself too often, and counts it. The caller holds the queue lock.</summary>
        /// <param name="entry">The entry.</param>
        /// <returns>Whether the entry must be left out.</returns>
        private bool IsRepetition(LogEntry entry)
        {
            if (entry.Event.Severity is LogSeverity.Information or LogSeverity.Fatal) return false;
            (string, string) key = (entry.Event.Id, $"{string.Join('\n', entry.Arguments)}\n{entry.Error?.GetType().FullName}\n{entry.Error?.HResult}\n{entry.Error?.Message}");
            if (_repetitions.TryGetValue(key, out Repetition? known)) return ++known.Count > MaximumRepetitions;
            if (_repetitions.Count < MaximumObserved) _repetitions[key] = new(_time.GetTimestamp());
            return false;
        }

        /// <summary>Writes how many entries were left out, when their period is over. The caller holds the queue lock.</summary>
        /// <param name="isComplete">Whether to end all periods now.</param>
        private void ReportRepetitions(bool isComplete)
        {
            if (_repetitions.Count == 0) return;
            foreach (((string Id, string Details) key, Repetition repetition) in _repetitions.ToArray())
            {
                if (!isComplete && _time.GetElapsedTime(repetition.StartedAt) < RepetitionPeriod) continue;
                _repetitions.Remove(key);
                if (repetition.Count > MaximumRepetitions) Enqueue(new(LogEvents.EntriesRepeated, null, [key.Id, repetition.Count - MaximumRepetitions], _time.GetLocalNow(), _texts.Culture));
            }
        }

        /// <summary>Lets a thread of the pool write the queue, unless one is already ordered or the last attempt has failed a moment ago.</summary>
        private void ScheduleWrite()
        {
            if (Volatile.Read(ref _failures) > 0 && _time.GetElapsedTime(Volatile.Read(ref _failedAt)) < RetryDelay) return;
            if (Interlocked.Exchange(ref _isWriteScheduled, 1) != 0) return;
            ThreadPool.UnsafeQueueUserWorkItem(static log =>
            {
                // Reset first, so an entry that arrives from now on orders another run.
                Volatile.Write(ref log._isWriteScheduled, 0);
                log.WriteQueue();
            }, this, preferLocal: false);
        }

        /// <summary>Writes all waiting entries and then removes old files if the day has changed.</summary>
        /// <returns>Whether nothing waits anymore.</returns>
        private bool WriteQueue()
        {
            lock (_writeLock)
            {
                try
                {
                    while (true)
                    {
                        LogEntry[] batch;
                        int lost;
                        lock (_queueLock)
                        {
                            lost = _lost;
                            batch = [.. _queue.Take(BatchSize)];
                            // The note about lost entries follows the entries that were recorded before them.
                            if (batch.Length == 0 && lost > 0) batch = [new(LogEvents.EntriesLost, null, [lost], _time.GetLocalNow(), _texts.Culture)];
                            else lost = 0;
                        }

                        if (batch.Length == 0) break;
                        // A file contains one day, so a batch ends at midnight.
                        batch = [.. batch.TakeWhile(entry => entry.Day == batch[0].Day)];
                        string text = string.Concat(batch.Select(_formatter.Format));
                        Debug.Write(text);
                        _storage.Append(text, batch[0].Day, _isMaintained);
                        // Removed only now, so nothing is lost when the file cannot be written.
                        lock (_queueLock)
                        {
                            if (lost > 0) _lost -= lost;
                            else for (int i = 0; i < batch.Length; i++) _queue.Dequeue();
                        }
                    }

                    _failures = 0;
                    return !_isMaintained || Maintain();
                }
                catch (Exception exception)
                {
                    Debug.WriteLine($"[SmartQuietCinema] Writing the log failed: {exception}");
                    _failures++;
                    Volatile.Write(ref _failedAt, _time.GetTimestamp());
                    SetTimer(_failures <= MaximumRetries ? RetryDelay * (1 << (_failures - 1)) : GetMaintenanceDelay());
                    return false;
                }
            }
        }

        /// <summary>Removes old files once per day, and again later when one of them was in use. The caller holds the write lock.</summary>
        /// <returns>Always true: the entries themselves are written, and a file that cannot be removed does not change that.</returns>
        private bool Maintain()
        {
            DateOnly today = DateOnly.FromDateTime(_time.GetLocalNow().DateTime);
            if (_maintainedDay == today) return true;
            try
            {
                (int removed, int locked) = _storage.Maintain(today);
                if (locked == 0) _maintainedDay = today;
                if (removed > 0) Write(LogEvents.OldLogsRemoved, null, removed);
                if (locked > 0 && _maintainedDay != today && !_hasReportedLocked) Write(LogEvents.OldLogsLocked, null, locked);
                _hasReportedLocked = locked > 0;
            }
            catch (Exception exception) { Debug.WriteLine($"[SmartQuietCinema] Old logs were not removed: {exception}"); }

            return true;
        }

        /// <summary>Checks the calendar and repeats a failed write.</summary>
        private void OnTimer()
        {
            try
            {
                // .NET remembers the time zone of its first use. A change by the user would otherwise stay unnoticed until the next start.
                TimeZoneInfo.ClearCachedData();
                lock (_queueLock) ReportRepetitions(isComplete: false);
                if (WriteQueue()) SetTimer(GetMaintenanceDelay());
            }
            catch (Exception exception) { Debug.WriteLine($"[SmartQuietCinema] The check of the log failed: {exception}"); }
        }

        /// <summary>Gets the time until the next midnight, but not more than <see cref="MaintenanceInterval"/>.</summary>
        /// <returns>The delay. One second is added, so the timer cannot fire on the old day.</returns>
        private TimeSpan GetMaintenanceDelay()
        {
            TimeSpan untilTomorrow = TimeSpan.FromDays(1) - _time.GetLocalNow().TimeOfDay + TimeSpan.FromSeconds(1);
            return untilTomorrow < MaintenanceInterval ? untilTomorrow : MaintenanceInterval;
        }

        /// <summary>Sets the next check.</summary>
        /// <param name="delay">The time until then.</param>
        private void SetTimer(TimeSpan delay)
        {
            if (!_isDisposed) _timer?.Change(delay, Timeout.InfiniteTimeSpan);
        }

        /// <summary>The occurrences of one warning or error within a period.</summary>
        /// <param name="startedAt">The time stamp of the first one.</param>
        private sealed class Repetition(long startedAt)
        {
            /// <summary>Gets the time stamp of the first occurrence.</summary>
            public long StartedAt { get; } = startedAt;

            /// <summary>Gets or sets the number of occurrences.</summary>
            public int Count { get; set; } = 1;
        }
    }
}
