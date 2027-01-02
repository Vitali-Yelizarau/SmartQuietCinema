using SmartQuietCinema.Core.VirtualCable;

namespace SmartQuietCinema.Platform.Windows.Devices;

/// <summary>Creates the activation of a disabled VB-CABLE device for this computer. Nothing in the application uses it yet.</summary>
public static class WindowsVbCableActivation
{
    /// <summary>Creates the activation. Nothing is read or changed before the first request. Use one instance, because it prevents simultaneous attempts.</summary>
    /// <param name="timeProvider">Measures the time limits.</param>
    /// <returns>The activation.</returns>
    public static VbCableDeviceActivation Create(TimeProvider timeProvider)
    {
        var source = new WindowsDeviceSource();
        return new(new WindowsVbCableDeviceEnabler(source, new WindowsDeviceControl()), new WindowsVbCableInspector(source), timeProvider);
    }
}
