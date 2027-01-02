using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.VirtualCable;

namespace SmartQuietCinema.Platform.Windows.Elevation;

/// <summary>Looks for the downloaded package in the download folder of the user. It only reads.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsVbCablePackageSource : IVbCablePackageSource
{
    /// <summary>A browser adds a number to the name when the file exists already.</summary>
    private const string SearchPattern = "VBCABLE_Driver_Pack*.zip";

    private static readonly Guid Downloads = new("374DE290-123F-4565-9164-39C4925E467B"); // FOLDERID_Downloads
    private readonly string? _folder;
    private readonly VbCablePackageIdentity _identity = VbCablePackageIdentity.Official;

    /// <summary>Uses the download folder of the user.</summary>
    public WindowsVbCablePackageSource() { }

    /// <summary>Uses another folder and another package for tests.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="identity">The expected package.</param>
    internal WindowsVbCablePackageSource(string folder, VbCablePackageIdentity identity) => (_folder, _identity) = (folder, identity);

    /// <inheritdoc />
    public VbCablePackageFile? Find(CancellationToken cancellationToken)
    {
        try
        {
            if ((_folder ?? FindDownloads()) is not string folder || !Directory.Exists(folder)) return null;
            foreach (FileInfo file in new DirectoryInfo(folder).EnumerateFiles(SearchPattern).Where(file => file.Length == _identity.Length).OrderByDescending(file => file.LastWriteTimeUtc))
            {
                cancellationToken.ThrowIfCancellationRequested();
                using VbCablePackageReader? package = VbCablePackageReader.TryOpen(file.FullName, _identity, out _);
                if (package is not null) return new(file.FullName, package.ReadLicense());
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException) { }

        return null;
    }

    /// <summary>Gets the download folder, which the user can have moved.</summary>
    /// <returns>The path, or null.</returns>
    private static string? FindDownloads()
    {
        nint path = 0;
        try { return GetKnownFolder(in Downloads, 0, 0, out path) == 0 ? Marshal.PtrToStringUni(path) : null; }
        finally { Marshal.FreeCoTaskMem(path); }
    }

    /// <summary>The native <c>SHGetKnownFolderPath</c>.</summary>
    [DllImport("shell32.dll", EntryPoint = "SHGetKnownFolderPath", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetKnownFolder(in Guid folder, uint flags, nint token, out nint path);
}
