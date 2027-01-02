using System.Runtime.InteropServices;

namespace SmartQuietCinema.Platform.Windows.Devices;

/// <summary>
/// The native functions that enable a device, separate from the reading ones in <see cref="DeviceQueryNative"/>. A test compares the imports with a list of permitted names.
/// </summary>
internal static class DeviceControlNative
{
    /// <summary>Enables a device. The flags are reserved and have to be zero.</summary>
    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Enable_DevNode", ExactSpelling = true)]
    public static extern uint EnableDevice(uint node, uint flags);

    /// <summary>Converts a result of the Configuration Manager to a Win32 error. It only calculates.</summary>
    [DllImport("cfgmgr32.dll", EntryPoint = "CM_MapCrToWin32Err", ExactSpelling = true)]
    public static extern uint ToWindowsError(uint result, uint fallback);
}
