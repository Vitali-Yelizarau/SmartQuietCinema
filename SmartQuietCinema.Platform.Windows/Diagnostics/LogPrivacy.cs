using System.Text.RegularExpressions;

namespace SmartQuietCinema.Platform.Windows.Diagnostics
{
    /// <summary>
    /// Removes what identifies the user from texts of the system before they reach the log: the name of the Windows account, the folders of the user, and the
    /// folders of the computer on which the application was built. Everything else of an error stays as it is.
    /// </summary>
    /// <remarks>
    /// The names of audio devices are written, because the log would be useless without them. A device name that contains the account name loses only that part. A
    /// name that the user has invented for a device cannot be recognized as private.
    /// </remarks>
    internal sealed partial class LogPrivacy
    {
        /// <summary>Shortest account name that is replaced outside of a path. A shorter one would also match ordinary abbreviations.</summary>
        private const int MinimumNameLength = 3;

        private readonly (string Value, string Token)[] _folders;
        private readonly Regex? _userName;

        /// <summary>Creates a filter for known values.</summary>
        /// <param name="folders">The private folders with the texts that replace them. Empty folders are ignored.</param>
        /// <param name="userName">The name of the Windows account.</param>
        public LogPrivacy(IEnumerable<(string Value, string Token)> folders, string userName)
        {
            // A longer folder can lie inside a shorter one, so it has to be replaced first.
            _folders = [.. folders.Where(folder => folder.Value.Length > 0).OrderByDescending(folder => folder.Value.Length)];
            if (userName.Length >= MinimumNameLength) _userName = new Regex($@"(?<!\w){Regex.Escape(userName)}(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        /// <summary>Creates the filter for the user who runs the application.</summary>
        /// <returns>The filter.</returns>
        public static LogPrivacy ForCurrentUser()
        {
            static string Find(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
            return new([(Find(Environment.SpecialFolder.LocalApplicationData), "%LOCALAPPDATA%"), (Find(Environment.SpecialFolder.ApplicationData), "%APPDATA%"), (Find(Environment.SpecialFolder.UserProfile), "%USERPROFILE%")], Environment.UserName);
        }

        /// <summary>Matches the profile folder of any user, for example in the short form of a path that the known folders do not cover.</summary>
        /// <returns>The compiled expression.</returns>
        [GeneratedRegex(@"[a-z]:[\\/]+Users[\\/]+[^\\/\r\n:*?""<>|]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex ProfileFolder();

        /// <summary>Matches the source file of a stack frame. Its folder belongs to the computer of the developer.</summary>
        /// <returns>The compiled expression.</returns>
        [GeneratedRegex(@" in [^\r\n]*[\\/](?<file>[^\\/\r\n]+):line (?<line>\d+)", RegexOptions.CultureInvariant)]
        private static partial Regex SourceFile();

        /// <summary>Cleans a text.</summary>
        /// <param name="text">A text of the system, for example an error with its stack trace or a device name.</param>
        /// <returns>The text with neutral names instead of the private ones.</returns>
        public string Clean(string text)
        {
            text = SourceFile().Replace(text, " in ${file}:line ${line}");
            foreach ((string value, string token) in _folders) text = text.Replace(value, token, StringComparison.OrdinalIgnoreCase);
            text = ProfileFolder().Replace(text, "%USERPROFILE%");
            return _userName?.Replace(text, "%USERNAME%") ?? text;
        }
    }
}
