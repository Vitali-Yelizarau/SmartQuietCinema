using System.IO.Compression;
using System.Security.Cryptography;
using SmartQuietCinema.Core.VirtualCable;

namespace SmartQuietCinema.Platform.Windows.Elevation;

/// <summary>Reads the package of the manufacturer. The content decides and never the name or the place of the file.</summary>
/// <remarks>The file stays open without sharing for writing, so the content that was checked is the content that is read afterwards.</remarks>
internal sealed class VbCablePackageReader : IDisposable
{
    private const int MaximumLicenseBytes = 1024 * 1024; // The text has a few kilobytes.
    private readonly FileStream _file;
    private readonly ZipArchive _archive;
    private readonly VbCablePackageIdentity _identity;

    /// <summary>Opens the checked file as an archive.</summary>
    /// <param name="file">The file.</param>
    /// <param name="identity">What it was compared with.</param>
    private VbCablePackageReader(FileStream file, VbCablePackageIdentity identity) => (_file, _archive, _identity) = (file, new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true), identity);

    /// <summary>Opens a package and compares its size and its SHA-256 with the examined ones.</summary>
    /// <param name="path">The path. It is untrusted.</param>
    /// <param name="identity">The expected package.</param>
    /// <param name="problem">Why it is refused, or null.</param>
    /// <returns>The package, or null.</returns>
    public static VbCablePackageReader? TryOpen(string path, VbCablePackageIdentity identity, out VbCablePackageProblem? problem)
    {
        problem = null;
        FileStream? file = null;
        try
        {
            // A network path would send the identity of the administrator to another computer.
            if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Network) problem = VbCablePackageProblem.LocationRefused;
            else if (!File.Exists(path)) problem = VbCablePackageProblem.Missing;
            if (problem is not null) return null;

            file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length != identity.Length || Convert.ToHexString(SHA256.HashData(file)) != identity.Sha256) problem = VbCablePackageProblem.Different;
            else
            {
                file.Position = 0;
                var reader = new VbCablePackageReader(file, identity);
                file = null;
                return reader;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException) { problem = VbCablePackageProblem.Missing; }
        finally { file?.Dispose(); }

        return null;
    }

    /// <summary>Reads the text with the license.</summary>
    /// <returns>The text.</returns>
    public string ReadLicense()
    {
        ZipArchiveEntry entry = _archive.GetEntry(VbCableOfficialPackage.LicenseName) is { Length: <= MaximumLicenseBytes } found ? found : throw new InvalidDataException("The package contains no license.");
        using var text = new StreamReader(entry.Open(), System.Text.Encoding.Latin1);
        return text.ReadToEnd();
    }

    /// <summary>Extracts all files into an empty folder. The names are checked, although the SHA-256 already fixes them.</summary>
    /// <param name="folder">The folder, which only administrators can change.</param>
    public void Extract(string folder)
    {
        if (_archive.Entries.Count != _identity.FileCount || _archive.Entries.Any(entry => entry.FullName.Length == 0 || entry.FullName != Path.GetFileName(entry.FullName))) throw new InvalidDataException("The package has unexpected files.");
        foreach (ZipArchiveEntry entry in _archive.Entries) entry.ExtractToFile(Path.Combine(folder, entry.FullName), overwrite: false);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _archive.Dispose();
        _file.Dispose();
    }
}
