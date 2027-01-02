using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Platform.Windows.Routing;

/// <summary>Keeps the record of the default devices beside the other recovery files of the current user.</summary>
/// <param name="directory">The folder for tests, or null for the default one.</param>
public sealed class WindowsVbCableRoleStore(string? directory = null) : IVbCableRoleStore
{
    private const string FileName = "vbcable-roles.json";
    private string Folder => directory ?? WindowsRoutingRecoveryStore.ResolveDirectory(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify));

    /// <inheritdoc />
    public string? Read() => Path.Combine(Folder, FileName) is var path && File.Exists(path) ? File.ReadAllText(path) : null;

    /// <inheritdoc />
    public void Write(string content)
    {
        string path = Path.Combine(Folder, FileName), temporary = path + ".tmp";
        Directory.CreateDirectory(Folder);
        File.WriteAllText(temporary, content);
        File.Move(temporary, path, overwrite: true);
    }

    /// <inheritdoc />
    public void Clear()
    {
        // Without the folder there is nothing to remove, and File.Delete would fail.
        if (Path.Combine(Folder, FileName) is var path && File.Exists(path)) File.Delete(path);
    }
}
