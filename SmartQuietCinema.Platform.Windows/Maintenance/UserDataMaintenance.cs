using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using SmartQuietCinema.Platform.Windows.Diagnostics;

namespace SmartQuietCinema.Platform.Windows.Maintenance;

/// <summary>What the installer has to know about the data of the user. The values are a contract with the script of the installer, so they must not change.</summary>
[Flags]
public enum UserDataState
{
    /// <summary>Nothing was found.</summary>
    None = 0,

    /// <summary>The installer runs for another Windows user than the one at the screen, so the data of that user cannot be found.</summary>
    OtherUser = 1,

    /// <summary>Settings exist.</summary>
    Settings = 2,

    /// <summary>Logs exist.</summary>
    Logs = 4,

    /// <summary>An output of Windows waits for its restoration.</summary>
    OutputsWaiting = 8,

    /// <summary>An application waits for its restoration.</summary>
    ApplicationsWaiting = 16,

    /// <summary>A record of a waiting restoration is unreadable for the version that will be installed.</summary>
    RecordsIncompatible = 32,

    /// <summary>A standard VB-CABLE is present.</summary>
    VbCable = 64,

    /// <summary>This application installed VB-CABLE.</summary>
    VbCableOwned = 128,
}

/// <summary>Examines, saves and deletes the data of one Windows user for the installer. Every path is fixed, and nothing else is ever deleted.</summary>
/// <remarks>
/// A portable copy uses the same data. Recordings, exports and A/B samples are never touched. The records of waiting restorations are not deleted by any task, because without
/// them nobody knows where the sound has to return to.
/// </remarks>
/// <param name="localAppData">The LocalAppData folder of the user.</param>
/// <param name="timeProvider">Gives the time for the name of a backup.</param>
public sealed class UserDataMaintenance(string localAppData, TimeProvider timeProvider)
{
    /// <summary>The folder of the MAUI preferences. "User Name" is the literal default of MAUI for a missing publisher name; see README.md, section Interface language.</summary>
    private static readonly string SettingsPath = Path.Combine("User Name", "com.companyname.smartquietcinema.maui", "Settings", PreferencesName);
    private const string PreferencesName = "preferences.dat", OutputsName = "routing-recovery.json", ApplicationsName = "application-recovery.json";

    private string Preferences => Path.Combine(localAppData, SettingsPath);
    private string Root => Path.Combine(localAppData, "SmartQuietCinema");
    private string Backups => Path.Combine(Root, "Backups");
    private string Logs => Path.Combine(Root, "Logs");
    private string Recovery => Path.Combine(Root, "Routing");

    /// <summary>Examines the data. It only reads.</summary>
    /// <param name="recoveryFormat">The format of the recovery records that the version to install can read.</param>
    /// <returns>The state without the facts about the user and VB-CABLE.</returns>
    public UserDataState Examine(int recoveryFormat)
    {
        UserDataState state = UserDataState.None;
        if (File.Exists(Preferences) || Directory.Exists(Backups)) state |= UserDataState.Settings;
        if (FindLogs().Any()) state |= UserDataState.Logs;
        foreach ((string name, UserDataState waiting) in new[] { (OutputsName, UserDataState.OutputsWaiting), (ApplicationsName, UserDataState.ApplicationsWaiting) })
        {
            string path = Path.Combine(Recovery, name);
            if (!File.Exists(path)) continue;
            state |= waiting;
            if (ReadFormat(path) is not int format || format != recoveryFormat) state |= UserDataState.RecordsIncompatible;
        }

        return state;
    }

    /// <summary>Copies the settings and the recovery records into a new folder and compares every copy with its original.</summary>
    /// <param name="version">The installed version, for the name of the folder.</param>
    /// <returns>Whether a complete backup exists now, also when there was nothing to save.</returns>
    public bool Backup(string version)
    {
        string[] sources = [.. new[] { Preferences, Path.Combine(Recovery, OutputsName), Path.Combine(Recovery, ApplicationsName) }.Where(File.Exists)];
        if (sources.Length == 0) return true;
        string label = Version.TryParse(version, out Version? parsed) ? parsed.ToString() : "unknown";
        string folder = Path.Combine(Backups, string.Create(CultureInfo.InvariantCulture, $"{timeProvider.GetUtcNow():yyyyMMdd_HHmmss_fff}-{label}"));
        try
        {
            if (Directory.Exists(folder)) return false;
            Directory.CreateDirectory(folder);
            foreach (string source in sources)
            {
                string copy = Path.Combine(folder, Path.GetFileName(source));
                File.Copy(source, copy, overwrite: false);
                if (!Hash(source).AsSpan().SequenceEqual(Hash(copy))) return false;
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Deletes the settings together with their backups.</summary>
    /// <returns>Whether nothing is left.</returns>
    public bool DeleteSettings()
    {
        bool isComplete = TryDelete([Preferences, .. Directory.Exists(Backups) ? Directory.EnumerateFiles(Backups, "*", SearchOption.AllDirectories).Where(path => Path.GetFileName(path) is PreferencesName or OutputsName or ApplicationsName) : []]);
        if (Directory.Exists(Backups)) foreach (string folder in Directory.GetDirectories(Backups)) DeleteIfEmpty(folder);
        DeleteIfEmpty(Backups);
        // Only the own folders of MAUI for this application, from the inside to the outside, and only if nothing else is in them.
        for (string folder = Path.GetDirectoryName(Preferences)!; folder.Length > localAppData.TrimEnd(Path.DirectorySeparatorChar).Length; folder = Path.GetDirectoryName(folder)!) DeleteIfEmpty(folder);
        DeleteIfEmpty(Root);
        return isComplete;
    }

    /// <summary>Deletes the logs that this application has written, and no other file in their folder.</summary>
    /// <returns>Whether nothing is left.</returns>
    public bool DeleteLogs()
    {
        bool isComplete = TryDelete([.. FindLogs()]);
        DeleteIfEmpty(Logs);
        DeleteIfEmpty(Root);
        return isComplete;
    }

    /// <summary>Lists the own log files.</summary>
    /// <returns>The paths.</returns>
    private IEnumerable<string> FindLogs() => Directory.Exists(Logs) ? Directory.EnumerateFiles(Logs).Where(path => LogStorage.IsOwnName(Path.GetFileName(path))) : [];

    /// <summary>Reads the format version of a recovery record.</summary>
    /// <param name="path">The file.</param>
    /// <returns>The version, or null when it is unreadable.</returns>
    private static int? ReadFormat(string path)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("version", out JsonElement version) && version.TryGetInt32(out int format) ? format : null;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Calculates the SHA-256 of a file.</summary>
    /// <param name="path">The file.</param>
    /// <returns>The hash.</returns>
    private static byte[] Hash(string path)
    {
        using FileStream file = File.OpenRead(path);
        return SHA256.HashData(file);
    }

    /// <summary>Deletes files and continues after a failure.</summary>
    /// <param name="paths">The files.</param>
    /// <returns>Whether all are gone.</returns>
    private static bool TryDelete(IReadOnlyList<string> paths)
    {
        bool isComplete = true;
        foreach (string path in paths)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { isComplete = false; }
        }

        return isComplete;
    }

    /// <summary>Deletes a folder without content.</summary>
    /// <param name="folder">The folder.</param>
    private static void DeleteIfEmpty(string folder)
    {
        try { if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }
}
