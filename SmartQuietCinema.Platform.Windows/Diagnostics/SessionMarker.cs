using System.Globalization;
using System.Text.Json;
using SmartQuietCinema.Core.Diagnostics;

namespace SmartQuietCinema.Platform.Windows.Diagnostics
{
    /// <summary>
    /// A small file that exists while the application runs. When the next start finds it, the previous run did not end normally.
    /// </summary>
    /// <remarks>
    /// The marker is separate from the recovery information of the routing and has no influence on it. It never authorizes a change of an audio setting: it only
    /// decides whether the user is told about the interrupted run. Only the process that owns the single instance may use it, so there is never a second writer.
    /// </remarks>
    /// <param name="getDirectory">Gets the folder of the marker. It is not the folder of the log, whose files are removed regularly.</param>
    /// <param name="time">The clock.</param>
    /// <param name="getUptime">Gets the time since the start of Windows, including sleep.</param>
    public sealed class SessionMarker(Func<string> getDirectory, TimeProvider time, Func<TimeSpan> getUptime)
    {
        private const string FileName = "session.json";
        private const string TemporaryName = "session.json.tmp";

        /// <summary>
        /// The tolerance for the comparison of the clock with the time since the start of Windows. A smaller value could mistake a corrected clock for a restart.
        /// </summary>
        private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(1);

        private DateTimeOffset _startedAt;

        /// <summary>Creates the marker of the current Windows user.</summary>
        /// <returns>The marker. No file is touched yet.</returns>
        public static SessionMarker ForCurrentUser() => new(ResolveDirectory, TimeProvider.System, () => TimeSpan.FromMilliseconds(Environment.TickCount64));

        /// <summary>Reads how the previous run ended, and marks the present one as running.</summary>
        /// <param name="error">The error when the marker could not be read or written, or null. The application then works normally, but an interrupted run stays unnoticed.</param>
        /// <returns>What is known about the previous run.</returns>
        public PreviousSession Begin(out Exception? error)
        {
            error = null;
            _startedAt = time.GetLocalNow();
            PreviousSession previous = new(PreviousSessionEnd.Completed);
            try { previous = ReadPrevious(); }
            catch (Exception exception) { error = exception; }
            try { Write(SessionPhase.Running); }
            catch (Exception exception) { error ??= exception; }
            return previous;
        }

        /// <summary>Notes that the application is closing, so an interruption from here on can be told from one during the work.</summary>
        public void MarkClosing() => Write(SessionPhase.Closing);

        /// <summary>Notes a fatal error before the process ends.</summary>
        public void MarkFatal() => Write(SessionPhase.Failed);

        /// <summary>Removes the marker, because this run has ended normally.</summary>
        public void Complete()
        {
            string directory = getDirectory();
            File.Delete(Path.Combine(directory, FileName));
            File.Delete(Path.Combine(directory, TemporaryName));
        }

        /// <summary>Gets the folder of the marker of the current Windows user.</summary>
        /// <returns>The path.</returns>
        /// <exception cref="DirectoryNotFoundException">Windows does not know the folder for local application data.</exception>
        private static string ResolveDirectory()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
            if (string.IsNullOrWhiteSpace(localAppData)) throw new DirectoryNotFoundException("The Windows LocalAppData directory could not be resolved for the session marker.");
            return Path.Combine(localAppData, "SmartQuietCinema", "Session");
        }

        /// <summary>Reads the marker of the previous run. A damaged one still proves that the run was interrupted.</summary>
        /// <returns>What is known.</returns>
        private PreviousSession ReadPrevious()
        {
            string content;
            try { content = File.ReadAllText(Path.Combine(getDirectory(), FileName)); }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { return new(PreviousSessionEnd.Completed); }

            try
            {
                State? state = JsonSerializer.Deserialize<State>(content);
                if (state is null || !Enum.TryParse(state.Phase, out SessionPhase phase) || !DateTimeOffset.TryParseExact(state.StartedAt, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset startedAt)) return new(PreviousSessionEnd.Unknown);
                // The run began before the last start of Windows.
                bool isRestarted = time.GetUtcNow() - startedAt > getUptime() + ClockTolerance;
                return new(phase switch
                {
                    SessionPhase.Failed => PreviousSessionEnd.FatalError,
                    _ when isRestarted => PreviousSessionEnd.SystemRestarted,
                    SessionPhase.Closing => PreviousSessionEnd.ShutdownInterrupted,
                    _ => PreviousSessionEnd.ProcessEnded,
                }, startedAt);
            }
            catch (JsonException) { return new(PreviousSessionEnd.Unknown); }
        }

        /// <summary>Replaces the marker in one step, so an interruption cannot leave half of it.</summary>
        /// <param name="phase">What the application is doing.</param>
        private void Write(SessionPhase phase)
        {
            string directory = getDirectory();
            Directory.CreateDirectory(directory);
            string temporary = Path.Combine(directory, TemporaryName);
            File.WriteAllText(temporary, JsonSerializer.Serialize(new State(phase.ToString(), _startedAt.ToString("O", CultureInfo.InvariantCulture))));
            File.Move(temporary, Path.Combine(directory, FileName), overwrite: true);
        }

        /// <summary>What the application was doing when it wrote the marker. The names are stored, so they must not change.</summary>
        private enum SessionPhase
        {
            /// <summary>It was starting or working.</summary>
            Running,

            /// <summary>It was closing.</summary>
            Closing,

            /// <summary>It handled a fatal error.</summary>
            Failed,
        }

        /// <summary>The content of the file.</summary>
        /// <param name="Phase">The name of a <see cref="SessionPhase"/>.</param>
        /// <param name="StartedAt">The start of the run in the round-trip format.</param>
        private sealed record State(string? Phase, string? StartedAt);
    }
}
