namespace SmartQuietCinema.Platform.Windows.Devices;

/// <summary>Calls the documented functions of the Configuration Manager. It contains no decision, because it cannot be tested without a real device.</summary>
internal sealed class WindowsDeviceControl : IWindowsDeviceControl
{
    private const uint ExistingDevicesOnly = 0; // CM_LOCATE_DEVNODE_NORMAL.
    private const uint NoFlags = 0;

    /// <inheritdoc />
    public uint Locate(string instanceId, out uint node) => DeviceQueryNative.LocateDevice(out node, instanceId, ExistingDevicesOnly);

    /// <inheritdoc />
    public uint Enable(uint node) => DeviceControlNative.EnableDevice(node, NoFlags);

    /// <inheritdoc />
    public uint ToWindowsError(uint result, uint fallback) => DeviceControlNative.ToWindowsError(result, fallback);
}
