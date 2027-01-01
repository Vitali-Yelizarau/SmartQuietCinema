using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Platform.Windows.Routing;

namespace SmartQuietCinema.Tests;

/// <summary>Checks the file-based recovery store in a temporary folder. The folder of an installed application is never opened.</summary>
public sealed class WindowsRoutingRecoveryStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"sqc-routing-{Guid.NewGuid():N}");

    /// <summary>Removes the temporary folder of one test.</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    /// <summary>
    /// Only one store may own the folder at a time, and the stored text must survive the end of an ownership. Prevents two application
    /// instances from changing the same state and losing it between sessions.
    /// </summary>
    [Fact]
    public void OwnershipIsExclusiveAndKeepsTheState()
    {
        var first = new WindowsRoutingRecoveryStore(_directory);
        var second = new WindowsRoutingRecoveryStore(_directory);
        using (IRoutingRecoveryLease lease = first.TryAcquire()!)
        {
            Assert.Null(lease.Read());
            lease.Write("state");
            Assert.Null(second.TryAcquire());
        }

        using IRoutingRecoveryLease next = second.TryAcquire()!;
        Assert.Equal("state", next.Read());
    }

    /// <summary>
    /// Writing must replace the whole text, ignore a temporary file left by a crash, and leave no temporary file; clearing must work
    /// repeatedly. Prevents reading a mixture of two states or a state that was already resolved.
    /// </summary>
    [Fact]
    public void WriteReplacesAndClearRemovesTheState()
    {
        using IRoutingRecoveryLease lease = new WindowsRoutingRecoveryStore(_directory).TryAcquire()!;
        lease.Write("a longer first state");
        File.WriteAllText(Path.Combine(_directory, "routing-recovery.json.tmp"), "interrupted write that is longer than the next state");
        lease.Write("second");
        Assert.Equal("second", lease.Read());
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
        lease.Clear();
        lease.Clear();
        Assert.Null(lease.Read());
    }

    /// <summary>Unusable content must be kept under the returned path and no longer be read as the current state.</summary>
    [Fact]
    public void QuarantineKeepsTheContent()
    {
        using IRoutingRecoveryLease lease = new WindowsRoutingRecoveryStore(_directory).TryAcquire()!;
        lease.Write("damaged");
        string path = lease.Quarantine();
        Assert.Null(lease.Read());
        Assert.Equal("damaged", File.ReadAllText(path));
    }

    /// <summary>
    /// The states of the default outputs and of the applications share a folder, but neither their ownership nor their content, also when one of them is damaged.
    /// Prevents that a closed application blocks the recovery of the default outputs.
    /// </summary>
    [Fact]
    public void ApplicationStateIsIndependent()
    {
        using IRoutingRecoveryLease outputs = new WindowsRoutingRecoveryStore(_directory).TryAcquire()!;
        using IRoutingRecoveryLease applications = WindowsRoutingRecoveryStore.ForApplications(_directory).TryAcquire()!;
        Assert.Null(WindowsRoutingRecoveryStore.ForApplications(_directory).TryAcquire());
        outputs.Write("outputs");
        applications.Write("applications");

        Assert.Contains("application-recovery.invalid-", applications.Quarantine());

        Assert.Null(applications.Read());
        Assert.Equal("outputs", outputs.Read());
    }

    /// <summary>
    /// The folder must follow the current user's LocalAppData path and must not fall back to the working directory when it is unknown.
    /// </summary>
    [Fact]
    public void DefaultFolderIsBelowLocalAppData()
    {
        string root = Path.Combine(Path.GetTempPath(), "user");
        Assert.Equal(Path.Combine(root, "SmartQuietCinema", "Routing"), WindowsRoutingRecoveryStore.ResolveDirectory(root));
        Assert.Throws<DirectoryNotFoundException>(() => WindowsRoutingRecoveryStore.ResolveDirectory(" "));
    }
}
