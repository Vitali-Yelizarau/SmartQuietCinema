using System.Runtime.InteropServices;

namespace SmartQuietCinema.Platform.Windows.Devices;

/// <summary>
/// The native functions of the VB-CABLE inspection. Every function only reads, or creates and releases a list in the memory of this process. A test compares the
/// imports with a list of permitted names, so a function that changes the system cannot be added unnoticed.
/// </summary>
internal static class DeviceQueryNative
{
    /// <summary>Gets the length of a list of instance IDs in characters.</summary>
    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_List_SizeW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern uint GetDeviceIdListSize(out uint length, string filter, uint flags);

    /// <summary>Gets the instance IDs that match a filter.</summary>
    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_ListW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern uint GetDeviceIdList(string filter, [Out] char[] buffer, uint length, uint flags);

    /// <summary>Gets the handle of a device, also of one that is not present.</summary>
    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Locate_DevNodeW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern uint LocateDevice(out uint node, string instanceId, uint flags);

    /// <summary>Reads a property of a device, or its size when no buffer is given.</summary>
    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_PropertyW", ExactSpelling = true)]
    public static extern uint GetDeviceProperty(uint node, in EndpointIdentity.DevicePropertyKey key, out uint type, [Out] byte[]? buffer, ref uint size, uint flags);

    /// <summary>Creates an empty list of devices in the memory of this process.</summary>
    [DllImport("setupapi.dll", EntryPoint = "SetupDiCreateDeviceInfoList", ExactSpelling = true, SetLastError = true)]
    public static extern nint CreateDeviceList(in Guid classId, nint window);

    /// <summary>Fills the list of drivers with the packages that Windows keeps for the class.</summary>
    [DllImport("setupapi.dll", EntryPoint = "SetupDiBuildDriverInfoList", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool BuildDriverList(nint devices, nint device, uint driverType);

    /// <summary>Gets one entry of the list of drivers.</summary>
    [DllImport("setupapi.dll", EntryPoint = "SetupDiEnumDriverInfoW", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumerateDrivers(nint devices, nint device, uint driverType, uint index, ref DriverInfo driver);

    /// <summary>Gets the hardware ID of an entry.</summary>
    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDriverInfoDetailW", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetDriverDetail(nint devices, nint device, in DriverInfo driver, [In, Out] byte[]? detail, uint size, out uint requiredSize);

    /// <summary>Releases the list. It removes no device and no driver.</summary>
    [DllImport("setupapi.dll", EntryPoint = "SetupDiDestroyDeviceInfoList", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyDeviceList(nint devices);

    /// <summary>Connects to the service manager.</summary>
    [DllImport("advapi32.dll", EntryPoint = "OpenSCManagerW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    public static extern nint OpenServiceManager(string? machine, string? database, uint access);

    /// <summary>Opens a service with the requested rights.</summary>
    [DllImport("advapi32.dll", EntryPoint = "OpenServiceW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    public static extern nint OpenService(nint manager, string name, uint access);

    /// <summary>Reads the state of a service.</summary>
    [DllImport("advapi32.dll", EntryPoint = "QueryServiceStatus", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool QueryServiceStatus(nint service, out ServiceStatus status);

    /// <summary>Closes a handle of the service manager.</summary>
    [DllImport("advapi32.dll", EntryPoint = "CloseServiceHandle", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseServiceHandle(nint handle);

    /// <summary>Matches <c>SP_DRVINFO_DATA_V2_W</c> in a 64-bit process.</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DriverInfo
    {
        private const int LineLength = 256; // LINE_LEN.

        public uint Size;
        public uint DriverType;
        public nint Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = LineLength)] public string Description;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = LineLength)] public string Manufacturer;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = LineLength)] public string Provider;
        public uint DateLow;
        public uint DateHigh;
        public ulong Version;
    }

    /// <summary>Matches <c>SERVICE_STATUS</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ServiceStatus
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }
}
