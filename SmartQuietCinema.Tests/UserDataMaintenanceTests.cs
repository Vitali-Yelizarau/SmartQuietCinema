using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Platform.Windows.Maintenance;

namespace SmartQuietCinema.Tests;

/// <summary>Checks the tasks of the installer for the data of the user in a temporary folder. The data of the installed application are never touched.</summary>
public sealed class UserDataMaintenanceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"SmartQuietCinema.Tests.{Guid.NewGuid():N}");
    private readonly UserDataMaintenance _data;

    /// <summary>Creates an empty folder.</summary>
    public UserDataMaintenanceTests()
    {
        Directory.CreateDirectory(_root);
        _data = new(_root, TimeProvider.System);
    }

    private string Preferences => Create(Path.Combine("User Name", "com.companyname.smartquietcinema.maui", "Settings", "preferences.dat"), "settings");

    /// <summary>Removes the temporary folder.</summary>
    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>Every kind of data must be found separately, and an empty computer must have none.</summary>
    [Fact]
    public void DataAreFoundSeparately()
    {
        Assert.Equal(UserDataState.None, _data.Examine(1));
        _ = Preferences;
        Assert.Equal(UserDataState.Settings, _data.Examine(1));
        CreateLog();
        Assert.Equal(UserDataState.Settings | UserDataState.Logs, _data.Examine(1));
    }

    /// <summary>The records written by the application must be recognized with their format, so a version that cannot read them is never installed without a decision.</summary>
    [Fact]
    public void RecoveryRecordsAreRecognized()
    {
        CreateRecord(new RoutingRecoveryState(RoutingRecoveryState.CurrentVersion, 1, DateTimeOffset.UnixEpoch, "virtual", new("speakers", true), new("speakers", true)).Serialize());
        Assert.Equal(UserDataState.OutputsWaiting, _data.Examine(1));
        Assert.Equal(UserDataState.OutputsWaiting | UserDataState.RecordsIncompatible, _data.Examine(2));
        Create(Path.Combine("SmartQuietCinema", "Routing", "application-recovery.json"), new ApplicationRoutingState(1, []).Serialize());
        Assert.Equal(UserDataState.OutputsWaiting | UserDataState.ApplicationsWaiting, _data.Examine(1));
        CreateRecord("{ damaged");
        Assert.True(_data.Examine(1).HasFlag(UserDataState.RecordsIncompatible));
    }

    /// <summary>A backup must contain identical copies and must not change the originals or an earlier backup.</summary>
    [Fact]
    public async Task BackupContainsVerifiedCopies()
    {
        Assert.True(_data.Backup("1.0.0"));
        Assert.False(Directory.Exists(Path.Combine(_root, "SmartQuietCinema", "Backups")));
        string preferences = Preferences;
        CreateRecord("record");
        Assert.True(_data.Backup("1.2.3"));
        await Task.Delay(5); // The name contains milliseconds.
        Assert.True(_data.Backup(@"..\..\other"));
        string[] folders = [.. Directory.GetDirectories(Path.Combine(_root, "SmartQuietCinema", "Backups")).Order()];
        Assert.Equal(2, folders.Length);
        Assert.EndsWith("-1.2.3", folders[0], StringComparison.Ordinal);
        Assert.EndsWith("-unknown", folders[1], StringComparison.Ordinal);
        Assert.Equal("settings", File.ReadAllText(Path.Combine(folders[0], "preferences.dat")));
        Assert.Equal("record", File.ReadAllText(Path.Combine(folders[0], "routing-recovery.json")));
        Assert.Equal("settings", File.ReadAllText(preferences));
    }

    /// <summary>Settings and their backups must disappear together, while the record of a waiting restoration, recordings, logs and unknown files must stay.</summary>
    [Fact]
    public void DeletedSettingsKeepEverythingElse()
    {
        string preferences = Preferences;
        string record = CreateRecord("record"), log = CreateLog(), sample = Create(Path.Combine("SmartQuietCinema", "Samples", "20270102_101010_000", "Original.wav"), "audio");
        string other = Create(Path.Combine("User Name", "another application", "preferences.dat"), "other");
        Assert.True(_data.Backup("1.0.0"));
        string unknown = Create(Path.Combine("SmartQuietCinema", "Backups", "mine.txt"), "mine");
        Assert.True(_data.DeleteSettings());
        Assert.False(File.Exists(preferences));
        Assert.False(Directory.Exists(Path.Combine(_root, "User Name", "com.companyname.smartquietcinema.maui")));
        Assert.All([record, log, sample, other, unknown], path => Assert.True(File.Exists(path)));
        Assert.Equal([unknown], Directory.GetFileSystemEntries(Path.GetDirectoryName(unknown)!));
    }

    /// <summary>Only the files of the log itself may be deleted from its folder.</summary>
    [Fact]
    public void DeletedLogsKeepOtherFiles()
    {
        string preferences = Preferences, log = CreateLog(), archive = Create(Path.Combine("SmartQuietCinema", "Logs", "application-20270101-001.log"), "log"), export = Create(Path.Combine("SmartQuietCinema", "Logs", "export.zip"), "export");
        Assert.True(_data.DeleteLogs());
        Assert.All([log, archive], path => Assert.False(File.Exists(path)));
        Assert.All([preferences, export], path => Assert.True(File.Exists(path)));
    }

    /// <summary>A file in use must be reported instead of a false success.</summary>
    [Fact]
    public void LockedFileIsReported()
    {
        string log = CreateLog();
        using (File.Open(log, FileMode.Open, FileAccess.Read, FileShare.Read)) Assert.False(_data.DeleteLogs());
        Assert.True(_data.DeleteLogs());
        Assert.False(Directory.Exists(Path.Combine(_root, "SmartQuietCinema")));
    }

    /// <summary>Creates the active log file.</summary>
    /// <returns>The path.</returns>
    private string CreateLog() => Create(Path.Combine("SmartQuietCinema", "Logs", "application.log"), "log");

    /// <summary>Creates the record of the default outputs.</summary>
    /// <param name="content">The content.</param>
    /// <returns>The path.</returns>
    private string CreateRecord(string content) => Create(Path.Combine("SmartQuietCinema", "Routing", "routing-recovery.json"), content);

    /// <summary>Creates a file.</summary>
    /// <param name="name">The relative path.</param>
    /// <param name="content">The content.</param>
    /// <returns>The path.</returns>
    private string Create(string name, string content)
    {
        string path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }
}
