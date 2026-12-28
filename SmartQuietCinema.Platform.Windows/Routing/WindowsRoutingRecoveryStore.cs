using System.Text;
using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Platform.Windows.Routing
{
    /// <summary>
    /// Keeps the routing recovery state in the LocalAppData folder of the current user, next to the application's other data. An open lock
    /// file represents the ownership.
    /// </summary>
    /// <remarks>
    /// Windows closes the lock file handle when the owning process ends for any reason, so no ownership survives a crash. The lock file
    /// itself stays on disk; only its open handle has a meaning.
    /// </remarks>
    public sealed class WindowsRoutingRecoveryStore : IRoutingRecoveryStore
    {
        private const string StateFileName = "routing-recovery.json";
        private const string LockFileName = "routing-recovery.lock";
        private const int SharingViolationResult = unchecked((int)0x80070020); // HRESULT_FROM_WIN32(ERROR_SHARING_VIOLATION)
        private readonly string? _directory;

        /// <summary>Uses the default folder of the current Windows user, which is resolved when it is needed for the first time.</summary>
        public WindowsRoutingRecoveryStore() { }

        /// <summary>Uses an explicit folder, so tests never touch the state of the installed application.</summary>
        /// <param name="directory">The folder for the state and lock files.</param>
        internal WindowsRoutingRecoveryStore(string directory) => _directory = directory;

        /// <inheritdoc />
        public IRoutingRecoveryLease? TryAcquire()
        {
            string directory = _directory ?? ResolveDirectory(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify));
            Directory.CreateDirectory(directory);
            try
            {
                return new Lease(directory, new FileStream(Path.Combine(directory, LockFileName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
            }
            catch (IOException exception) when (exception.HResult == SharingViolationResult)
            {
                return null;
            }
        }

        /// <summary>Builds the state folder without falling back to another location.</summary>
        /// <param name="localAppData">The current user's LocalAppData path.</param>
        /// <returns>The folder for the state and lock files.</returns>
        internal static string ResolveDirectory(string localAppData)
        {
            if (string.IsNullOrWhiteSpace(localAppData)) throw new DirectoryNotFoundException("The Windows LocalAppData directory could not be resolved for the SmartQuietCinema routing state.");
            return Path.Combine(localAppData, "SmartQuietCinema", "Routing");
        }

        /// <summary>The ownership of one folder for as long as the lock file is open.</summary>
        /// <param name="directory">The state folder.</param>
        /// <param name="lockFile">The exclusively opened lock file.</param>
        private sealed class Lease(string directory, FileStream lockFile) : IRoutingRecoveryLease
        {
            private readonly string _statePath = Path.Combine(directory, StateFileName);

            /// <inheritdoc />
            public string? Read() => File.Exists(_statePath) ? File.ReadAllText(_statePath) : null;

            /// <inheritdoc />
            /// <remarks>
            /// The text is flushed to the disk under a temporary name before it replaces the state file with one rename on the same volume.
            /// </remarks>
            public void Write(string content)
            {
                string temporaryPath = _statePath + ".tmp";
                using (var file = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    file.Write(Encoding.UTF8.GetBytes(content));
                    file.Flush(flushToDisk: true);
                }

                File.Move(temporaryPath, _statePath, overwrite: true);
            }

            /// <inheritdoc />
            public void Clear() => File.Delete(_statePath);

            /// <inheritdoc />
            public string Quarantine()
            {
                string path = Path.Combine(directory, $"routing-recovery.invalid-{DateTime.UtcNow:yyyyMMddHHmmssfff}.json");
                File.Move(_statePath, path);
                return path;
            }

            /// <summary>Ends the ownership.</summary>
            public void Dispose() => lockFile.Dispose();
        }
    }
}
