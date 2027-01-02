using System.Reflection;
using System.Security.Cryptography;

namespace SmartQuietCinema.Maui.WinUI;

/// <summary>Identifies the running build for the log, without names of users or folders.</summary>
/// <param name="Version">The version of the application from its project. Acceptance packages have their own numbers, which the application does not know.</param>
/// <param name="Revision">
/// The beginning of the Git commit on which the build is based, or null when it was built without Git. "-modified" follows when the working tree had changes that
/// are not in this commit, and "-unverified" when the build could not check that.
/// </param>
/// <param name="Build">Distinguishes builds of different source code with the same version and the same commit.</param>
public sealed record BuildIdentity(string Version, string? Revision, string Build)
{
    /// <summary>Number of characters of a commit, as Git itself shortens it.</summary>
    private const int CommitLength = 7;

    /// <summary>Number of bytes of the build identifier. Four bytes are short enough to compare by eye, and equal ones by accident are very unlikely.</summary>
    private const int BuildBytes = 4;

    /// <summary>Reads the identity from assemblies of the application.</summary>
    /// <param name="application">The assembly of the application, which has the version.</param>
    /// <param name="libraries">The other assemblies of this solution in a fixed order.</param>
    /// <returns>The identity.</returns>
    public static BuildIdentity Read(Assembly application, params Assembly[] libraries)
    {
        ArgumentNullException.ThrowIfNull(application);
        // The compiler derives the identifier of a module from its content, so it changes with the source code.
        byte[] modules = [.. libraries.Prepend(application).SelectMany(assembly => assembly.ManifestModule.ModuleVersionId.ToByteArray())];
        return Parse(application.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion, Convert.ToHexStringLower(SHA256.HashData(modules).AsSpan(0, BuildBytes)));
    }

    /// <summary>Separates the version and the revision that the build has written into the assembly.</summary>
    /// <param name="informationalVersion">For example "1.0+0123456789abcdef.modified", or null.</param>
    /// <param name="build">The identifier of the build.</param>
    /// <returns>The identity.</returns>
    internal static BuildIdentity Parse(string? informationalVersion, string build)
    {
        string[] parts = (informationalVersion ?? string.Empty).Split('+', 2);
        string version = parts[0].Length == 0 ? "-" : parts[0];
        if (parts.Length < 2 || parts[1].Length == 0) return new(version, null, build);
        string[] revision = parts[1].Split('.', 2);
        string commit = revision[0].Length > CommitLength ? revision[0][..CommitLength] : revision[0];
        return new(version, revision.Length == 1 ? commit : $"{commit}-{revision[1]}", build);
    }
}
