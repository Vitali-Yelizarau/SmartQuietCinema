using System.Runtime.Versioning;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.VirtualCable;
using SmartQuietCinema.Platform.Windows.Devices;
using SmartQuietCinema.Platform.Windows.Routing;

namespace SmartQuietCinema.Platform.Windows.Elevation;

/// <summary>Creates the management of VB-CABLE for this computer.</summary>
[SupportedOSPlatform("windows")]
public static class WindowsVbCableManagement
{
    /// <summary>Creates the management. Nothing is read or changed before the first request.</summary>
    /// <param name="processing">The processing of the application, which an operation keeps off.</param>
    /// <param name="timeProvider">Measures the time limits.</param>
    /// <param name="log">The application log.</param>
    /// <returns>The management. The application needs exactly one.</returns>
    public static VbCableManager Create(IProcessingMaintenance processing, TimeProvider timeProvider, IDiagnosticLog log)
    {
        var inspector = new WindowsVbCableInspector(new WindowsDeviceSource());
        return new(inspector, new(new(inspector, timeProvider), log), WindowsVbCableActivation.CreateInput(timeProvider), new WindowsVbCableHelper(), new(new WindowsAudioDefaultRoles(), timeProvider), new WindowsVbCableRoleStore(), processing, () => TimeSpan.FromMilliseconds(Environment.TickCount64), timeProvider, log);
    }
}
