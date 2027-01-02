using SmartQuietCinema.Core.VirtualCable;

namespace SmartQuietCinema.Platform.Windows.Devices;

/// <summary>Creates the VB-CABLE diagnostics for this computer. The application, the diagnostic tool and a future installer use the same one.</summary>
public static class WindowsVbCable
{
    /// <summary>Creates the diagnostics. Nothing is read before the first request.</summary>
    /// <param name="timeProvider">Measures the time limit.</param>
    /// <returns>The diagnostics. They only read.</returns>
    public static VbCableDiagnostics CreateDiagnostics(TimeProvider timeProvider) => new(new WindowsVbCableInspector(new WindowsDeviceSource()), timeProvider);
}
