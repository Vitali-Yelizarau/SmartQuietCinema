using SmartQuietCinema.Core.VirtualCable;

namespace SmartQuietCinema.Platform.Windows.Devices;

/// <summary>Creates the activation of disabled VB-CABLE components for this computer. Nothing is read or changed before the first request.</summary>
public static class WindowsVbCableActivation
{
    /// <summary>Creates the sequence for the device and CABLE Input. It needs administrator rights, so only the helper uses it.</summary>
    /// <param name="timeProvider">Measures the time limits.</param>
    /// <returns>The sequence.</returns>
    public static VbCableActivationSequence Create(TimeProvider timeProvider)
    {
        var source = new WindowsDeviceSource();
        return new(new(new WindowsVbCableDeviceEnabler(source, new WindowsDeviceControl()), new WindowsVbCableInspector(source), timeProvider), CreateInput(timeProvider));
    }

    /// <summary>Creates the activation of CABLE Input alone, which the application tries without administrator rights. Use one instance, because it prevents simultaneous attempts.</summary>
    /// <param name="timeProvider">Measures the time limits.</param>
    /// <returns>The activation.</returns>
    public static VbCableDeviceActivation CreateInput(TimeProvider timeProvider)
    {
        var source = new WindowsDeviceSource();
        return new(new WindowsVbCableInputEnabler(source, new WindowsEndpointControl()), new WindowsVbCableInspector(source), timeProvider, VbCableOperation.EnableEndpoints);
    }
}
