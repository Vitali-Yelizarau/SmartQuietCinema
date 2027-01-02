using System.Diagnostics;
using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Platform.Windows.Diagnostics
{
    /// <summary>Opens the folder of the application log in the File Explorer of Windows.</summary>
    /// <param name="log">Receives an error.</param>
    /// <param name="getDirectory">Gets the folder.</param>
    /// <param name="open">Passes the folder to Windows. Tests replace it, so they open no window.</param>
    public sealed class WindowsDiagnosticLogFolder(IDiagnosticLog log, Func<string> getDirectory, Action<string> open) : IDiagnosticLogFolder
    {
        /// <summary>Creates the access to the log folder of the current Windows user.</summary>
        /// <param name="log">Receives an error.</param>
        /// <returns>The access.</returns>
        public static IDiagnosticLogFolder Create(IDiagnosticLog log) => new WindowsDiagnosticLogFolder(log, LogStorage.ResolveDirectory, Open);

        /// <inheritdoc />
        public bool TryOpen()
        {
            try
            {
                string directory = getDirectory();
                Directory.CreateDirectory(directory);
                open(directory);
                return true;
            }
            catch (Exception exception)
            {
                log.Write(LogEvents.OperationFailed, exception, LogOperation.LogFolder);
                return false;
            }
        }

        /// <summary>Lets Windows open a folder with its usual program.</summary>
        /// <param name="directory">The folder.</param>
        private static void Open(string directory) => Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true })?.Dispose();
    }
}
