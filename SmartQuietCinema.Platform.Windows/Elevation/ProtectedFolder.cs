using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace SmartQuietCinema.Platform.Windows.Elevation;

/// <summary>Checks that only administrators and Windows can change a program folder. A program that gets administrator rights must never run from another one.</summary>
/// <remarks>
/// A portable copy or a development build is in a folder of the user. Every other program of the user could replace the helper or one of its libraries there, and would get
/// administrator rights with the next UAC dialog. The folder below "Program Files" that the installer uses is protected.
/// </remarks>
[SupportedOSPlatform("windows")]
internal static class ProtectedFolder
{
    private const FileSystemRights GenericWrite = (FileSystemRights)0x40000000, GenericAll = (FileSystemRights)0x10000000; // Not resolved by .NET if an entry contains them.

    /// <summary>Rights with which an existing object can be replaced, renamed or opened for others.</summary>
    private const FileSystemRights Replace = FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership | GenericWrite | GenericAll;

    /// <summary>Additional rights that change the content of a file or add a file to a folder.</summary>
    private const FileSystemRights Change = Replace | FileSystemRights.WriteData | FileSystemRights.AppendData;

    /// <summary>Windows itself, the administrators, and the service that owns the files of Windows.</summary>
    private static readonly SecurityIdentifier[] Trusted = [new(WellKnownSidType.LocalSystemSid, null), new(WellKnownSidType.BuiltinAdministratorsSid, null), new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464")];

    /// <summary>Checks a folder, everything in it, and that none of its parent folders can be exchanged.</summary>
    /// <param name="folder">The full path.</param>
    /// <returns>Whether it is protected. False when something cannot be read.</returns>
    public static bool IsProtected(string folder)
    {
        try
        {
            var root = new DirectoryInfo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)));
            if (!root.Exists || new DriveInfo(root.Root.FullName).DriveType != DriveType.Fixed) return false;
            if (!IsSafe(root, Change) || root.EnumerateFileSystemInfos("*", SearchOption.AllDirectories).Any(item => !IsSafe(item, Change))) return false;
            for (DirectoryInfo? parent = root.Parent; parent is not null; parent = parent.Parent) if (!IsSafe(parent, Replace)) return false;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or PrivilegeNotHeldException) { return false; }
    }

    /// <summary>Checks the owner and the access list of one file or folder. A link is refused, because its target has its own rights.</summary>
    /// <param name="item">The file or folder.</param>
    /// <param name="dangerous">The rights that nobody else may have.</param>
    /// <returns>Whether nobody else has them.</returns>
    private static bool IsSafe(FileSystemInfo item, FileSystemRights dangerous)
    {
        if (item.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        FileSystemSecurity security = item is DirectoryInfo folder ? folder.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner) : ((FileInfo)item).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        // An owner can always change the access list.
        if (security.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner || !Trusted.Contains(owner)) return false;
        return security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().All(rule =>
            rule.AccessControlType == AccessControlType.Deny || rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly) || (rule.FileSystemRights & dangerous) == 0 || Trusted.Contains((SecurityIdentifier)rule.IdentityReference));
    }
}
