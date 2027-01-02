using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SmartQuietCinema.Platform.Windows.Maintenance;

/// <summary>Finds out whether this process runs for the user who has signed in at the screen. A standard user can confirm the UAC dialog with the account of an administrator.</summary>
[SupportedOSPlatform("windows")]
public static class WindowsSessionUser
{
    private const int UserName = 5, DomainName = 7, CurrentSession = -1; // WTSUserName, WTSDomainName, WTS_CURRENT_SESSION

    /// <summary>Compares the user of the session with the user of the process.</summary>
    /// <returns>Whether both are the same. False when Windows does not tell it, because data of another user must never be touched by mistake.</returns>
    public static bool IsCurrentUser() => Query(UserName) is { Length: > 0 } user && string.Equals(user, Environment.UserName, StringComparison.OrdinalIgnoreCase) && string.Equals(Query(DomainName), Environment.UserDomainName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads a text about the session.</summary>
    /// <param name="information">The native <c>WTS_INFO_CLASS</c>.</param>
    /// <returns>The text, or null.</returns>
    private static string? Query(int information)
    {
        if (!QuerySession(0, CurrentSession, information, out nint buffer, out _)) return null;
        try { return Marshal.PtrToStringUni(buffer); }
        finally { FreeMemory(buffer); }
    }

    /// <summary>The native <c>WTSQuerySessionInformationW</c>.</summary>
    [DllImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW", ExactSpelling = true, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QuerySession(nint server, int session, int information, out nint buffer, out uint length);

    /// <summary>The native <c>WTSFreeMemory</c>.</summary>
    [DllImport("wtsapi32.dll", EntryPoint = "WTSFreeMemory", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void FreeMemory(nint buffer);
}
