using System.Diagnostics;
using System.Globalization;
using System.Text;
using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Platform.Windows.Diagnostics
{
    /// <summary>
    /// Writes the diagnostic log to the LocalAppData folder of the current user, next to the other data of the application. The files stay on the
    /// computer; the application sends them nowhere.
    /// </summary>
    /// <remarks>
    /// Entries are rare: one for every change of the processing state and one for every error. Therefore each entry opens and closes the file,
    /// and nothing is lost when the process is terminated.
    /// </remarks>
    public sealed class WindowsDiagnosticLog : IDiagnosticLog
    {
        /// <summary>
        /// Size at which the log starts again. Together with the previous file it limits the space to about one megabyte, which still covers many
        /// evenings of use.
        /// </summary>
        private const long MaximumBytes = 512 * 1024;

        private readonly Lock _lock = new();
        private readonly string? _directory;

        /// <summary>Uses the default folder of the current Windows user, which is resolved for every entry.</summary>
        public WindowsDiagnosticLog() { }

        /// <summary>Uses an explicit folder, so tests never touch the log of the installed application.</summary>
        /// <param name="directory">The folder for the log files.</param>
        internal WindowsDiagnosticLog(string directory) => _directory = directory;

        /// <inheritdoc />
        public void Write(string message, Exception? error = null)
        {
            string entry = $"{DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture)} [{Environment.ProcessId}] {message}{(error is null ? string.Empty : Environment.NewLine + error)}{Environment.NewLine}";
            Debug.Write($"[SmartQuietCinema] {entry}");
            try
            {
                lock (_lock)
                {
                    string directory = _directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "SmartQuietCinema", "Logs");
                    Directory.CreateDirectory(directory);
                    var file = new FileInfo(Path.Combine(directory, "application.log"));
                    if (file.Exists && file.Length >= MaximumBytes) file.MoveTo(Path.Combine(directory, "application.previous.log"), overwrite: true);
                    File.AppendAllText(Path.Combine(directory, "application.log"), entry, Encoding.UTF8);
                }
            }
            catch (Exception exception)
            {
                // The log explains other errors. It must never become one itself, for example when the disk is full.
                Debug.WriteLine($"[SmartQuietCinema] Writing the log failed: {exception}");
            }
        }
    }
}
