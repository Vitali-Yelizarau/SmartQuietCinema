using System.Runtime.Versioning;

namespace SmartQuietCinema.Platform.Windows.Elevation;

/// <summary>
/// Keeps the installer, the helper and the application apart, in all Windows sessions of the computer. The installer uses the same names, so they must not change.
/// </summary>
/// <remarks>Any program can create an object with such a name. It could only prevent an operation and never permit one.</remarks>
[SupportedOSPlatform("windows")]
public static class MaintenanceLock
{
    /// <summary>Exists while the installer or the uninstaller changes the application.</summary>
    public const string InstallationName = @"Global\SmartQuietCinema.Maintenance";

    /// <summary>Exists while the helper changes VB-CABLE.</summary>
    public const string DeviceName = @"Global\SmartQuietCinema.DeviceOperation";

    /// <summary>Checks whether an operation is running.</summary>
    /// <param name="name">The name.</param>
    /// <returns>Whether the object exists. An object that cannot be opened exists too.</returns>
    public static bool IsHeld(string name)
    {
        try
        {
            if (!Mutex.TryOpenExisting(name, out Mutex? existing)) return false;
            existing.Dispose();
            return true;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException) { return true; }
    }

    /// <summary>Begins an operation.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The object that ends the operation, or null when another one is running.</returns>
    internal static IDisposable? TryHold(string name)
    {
        try
        {
            var created = new Mutex(false, name, out bool isNew);
            if (isNew) return created;
            created.Dispose();
            return null;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or WaitHandleCannotBeOpenedException or IOException) { return null; }
    }
}
