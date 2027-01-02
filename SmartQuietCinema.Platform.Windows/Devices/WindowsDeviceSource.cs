using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NativeDeviceState = NAudio.CoreAudioApi.DeviceState;
using PropertyKey = NAudio.CoreAudioApi.PropertyKey;

namespace SmartQuietCinema.Platform.Windows.Devices;

/// <summary>
/// Reads devices, endpoints, driver packages and services through the documented functions of Windows. It needs no administrator rights, starts no process and opens no
/// audio stream.
/// </summary>
internal sealed class WindowsDeviceSource : IWindowsDeviceSource
{
    /// <summary>The setup class of sound devices, GUID_DEVCLASS_MEDIA.</summary>
    private static readonly Guid SoundClass = new("4d36e96c-e325-11ce-bfc1-08002be10318");

    // Results of the Configuration Manager.
    private const uint Success = 0;
    private const uint NoSuchDevice = 0x0D;
    private const uint BufferTooSmall = 0x1A;
    private const uint NoSuchValue = 0x25;
    private const uint ConfigAccessDenied = 0x33;

    private const uint FilterByClass = 0x200;
    private const uint IncludeRemovedDevices = 1; // CM_LOCATE_DEVNODE_PHANTOM.
    private const uint TextProperty = 0x12;
    private const uint TextListProperty = 0x2012;
    private const uint NumberProperty = 0x07;
    private const uint BooleanProperty = 0x11;
    private const int MaximumPropertyBytes = 64 * 1024;
    private const int MaximumListAttempts = 3; // The list can grow between the query of its size and the query of its content.

    private static readonly EndpointIdentity.DevicePropertyKey HardwareIds = Key("a45c254e-df1c-4efd-8020-67d146a850e0", 3);
    private static readonly EndpointIdentity.DevicePropertyKey ProblemCode = Key("4340a6c5-93fa-4706-972c-7b648008a5a7", 3);
    private static readonly EndpointIdentity.DevicePropertyKey Parent = Key("4340a6c5-93fa-4706-972c-7b648008a5a7", 8);
    private static readonly EndpointIdentity.DevicePropertyKey IsPresent = Key("540b947e-8b40-45bc-a8a2-6a0b894cbda2", 5);
    private static readonly EndpointIdentity.DevicePropertyKey IsRestartRequired = Key("540b947e-8b40-45bc-a8a2-6a0b894cbda2", 16);
    private static readonly EndpointIdentity.DevicePropertyKey DriverVersion = Key("a8b865dd-2e3d-4094-ad97-e593a70c75d6", 3);
    private static readonly EndpointIdentity.DevicePropertyKey DriverProvider = Key("a8b865dd-2e3d-4094-ad97-e593a70c75d6", 9);

    /// <summary>
    /// An undocumented property of an endpoint with the instance ID of its device, for example "{1}.ROOT\MEDIA\0001". Windows removes the software device of a disabled
    /// endpoint, so the documented way from the endpoint to its device does not exist then. The value is only a pointer: the device that it names must exist and must
    /// have the exact hardware ID.
    /// </summary>
    private static readonly PropertyKey EndpointDevice = new(new("b3f8fa53-0004-438e-9003-51a46e139bfc"), 2);
    private const string EndpointDevicePrefix = "{1}.";

    private const uint ClassDrivers = 1; // SPDIT_CLASSDRIVER.
    private const int DriverDetailHardwareIdOffset = 1576; // Offset of SP_DRVINFO_DETAIL_DATA_W.HardwareID in a 64-bit process.
    private const int DriverDetailSize = 1584; // sizeof(SP_DRVINFO_DETAIL_DATA_W) in a 64-bit process.
    private const int MaximumDriverDetailBytes = 64 * 1024;
    private const int NoMoreItems = 259;
    private const int InsufficientBuffer = 122;
    private static readonly nint InvalidHandle = -1;

    private const uint ConnectToManager = 1;
    private const uint QueryStatus = 4;
    private const uint ServiceRunning = 4;
    private static readonly string[] AudioServices = ["AudioEndpointBuilder", "Audiosrv"];

    private const string ComponentRestartKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending";
    private const string UpdateRestartKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired";
    private const string SessionManagerKey = @"SYSTEM\CurrentControlSet\Control\Session Manager";
    private const string PendingRenamesValue = "PendingFileRenameOperations";

    /// <inheritdoc />
    public IReadOnlyList<string> ListSoundDevices()
    {
        string filter = SoundClass.ToString("B");
        uint status = Success;
        for (int attempt = 0; attempt < MaximumListAttempts; attempt++)
        {
            Check(DeviceQueryNative.GetDeviceIdListSize(out uint length, filter, FilterByClass));
            var buffer = new char[length];
            status = DeviceQueryNative.GetDeviceIdList(filter, buffer, length, FilterByClass);
            if (status == Success) return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (status != BufferTooSmall) break;
        }

        throw CreateError(status);
    }

    /// <inheritdoc />
    public WindowsDevice? ReadDevice(string instanceId)
    {
        uint status = DeviceQueryNative.LocateDevice(out uint node, instanceId, IncludeRemovedDevices);
        if (status == NoSuchDevice) return null;
        Check(status);
        try
        {
            string[] hardwareIds = ReadText(node, in HardwareIds, TextListProperty)?.Split('\0', StringSplitOptions.RemoveEmptyEntries) ?? [];
            byte[]? problem = ReadProperty(node, in ProblemCode, NumberProperty);
            return new(hardwareIds, ReadBoolean(node, in IsPresent) == true, problem is { Length: sizeof(int) } ? BitConverter.ToInt32(problem) : null,
                ReadText(node, in DriverVersion, TextProperty), ReadText(node, in DriverProvider, TextProperty), ReadBoolean(node, in IsRestartRequired));
        }
        catch (DeviceGoneException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<WindowsEndpoint> ListEndpoints(out bool hasChanged)
    {
        hasChanged = false;
        var result = new List<WindowsEndpoint>();
        using var enumerator = new MMDeviceEnumerator();
        using var endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.All, NativeDeviceState.All);
        for (int i = 0; i < endpoints.Count; i++)
        {
            try
            {
                using var endpoint = endpoints[i];
                PropertyStore properties = endpoint.Properties;
                WindowsEndpointState state = endpoint.State switch
                {
                    NativeDeviceState.Active => WindowsEndpointState.Active,
                    NativeDeviceState.Disabled => WindowsEndpointState.Disabled,
                    NativeDeviceState.Unplugged => WindowsEndpointState.Unplugged,
                    _ => WindowsEndpointState.NotPresent,
                };
                uint? formFactor = properties.TryGetValue(PropertyKeys.PKEY_AudioEndpoint_FormFactor, out uint value) ? value : null;
                result.Add(new(endpoint.DataFlow == DataFlow.Render, state, formFactor, FindDevice(endpoint.ID) ?? ReadStoredDevice(properties), endpoint.ID));
            }
            catch (COMException)
            {
                // The endpoint was removed since the list was read.
                hasChanged = true;
            }
        }

        return result;
    }

    /// <inheritdoc />
    /// <remarks>
    /// The native structures have another layout in a 32-bit process, and the setup functions refuse such a process for 64-bit drivers. The application is 64-bit.
    /// </remarks>
    public IReadOnlyList<WindowsDriverPackage> ListSoundPackages()
    {
        if (!Environment.Is64BitProcess) throw new PlatformNotSupportedException();
        nint devices = DeviceQueryNative.CreateDeviceList(in SoundClass, 0);
        if (devices == InvalidHandle) throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            if (!DeviceQueryNative.BuildDriverList(devices, 0, ClassDrivers)) throw new Win32Exception(Marshal.GetLastPInvokeError());
            var packages = new List<WindowsDriverPackage>();
            for (uint index = 0; ; index++)
            {
                var driver = new DeviceQueryNative.DriverInfo { Size = (uint)Marshal.SizeOf<DeviceQueryNative.DriverInfo>() };
                if (!DeviceQueryNative.EnumerateDrivers(devices, 0, ClassDrivers, index, ref driver))
                {
                    int error = Marshal.GetLastPInvokeError();
                    return error == NoMoreItems ? packages : throw new Win32Exception(error);
                }

                if (ReadHardwareId(devices, in driver) is string hardwareId) packages.Add(new(hardwareId, ToVersion(driver.Version)));
            }
        }
        finally
        {
            DeviceQueryNative.DestroyDeviceList(devices);
        }
    }

    /// <inheritdoc />
    public bool AreAudioServicesRunning()
    {
        nint manager = DeviceQueryNative.OpenServiceManager(null, null, ConnectToManager);
        if (manager == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        try { return AudioServices.All(name => IsRunning(manager, name)); }
        finally { DeviceQueryNative.CloseServiceHandle(manager); }
    }

    /// <inheritdoc />
    /// <remarks>The marks are set for many reasons, for example updates and uninstalled programs. None of them names VB-CABLE.</remarks>
    [SupportedOSPlatform("windows")]
    public bool IsRestartPending()
    {
        using RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? component = machine.OpenSubKey(ComponentRestartKey), update = machine.OpenSubKey(UpdateRestartKey), session = machine.OpenSubKey(SessionManagerKey);
        return component is not null || update is not null || session?.GetValue(PendingRenamesValue) is string[] { Length: > 0 };
    }

    /// <summary>Combines a format ID and a number to the key of a device property from devpkey.h.</summary>
    /// <param name="formatId">The format ID.</param>
    /// <param name="propertyId">The number.</param>
    /// <returns>The key.</returns>
    private static EndpointIdentity.DevicePropertyKey Key(string formatId, uint propertyId) => new() { FormatId = new(formatId), PropertyId = propertyId };

    /// <summary>Finds the device of an endpoint through the software device that Windows creates for every usable endpoint.</summary>
    /// <param name="endpointId">The endpoint ID.</param>
    /// <returns>The instance ID of the device, or null when the endpoint has no software device now.</returns>
    private static string? FindDevice(string endpointId)
    {
        if (DeviceQueryNative.LocateDevice(out uint node, EndpointIdentity.EndpointInstancePrefix + endpointId, 0) != Success) return null;
        try { return ReadText(node, in Parent, TextProperty); }
        catch (Exception exception) when (exception is DeviceGoneException or Win32Exception) { return null; }
    }

    /// <summary>Reads the stored instance ID of the device of an endpoint.</summary>
    /// <param name="properties">The properties of the endpoint.</param>
    /// <returns>The instance ID, or null when the property is missing or has another form.</returns>
    private static string? ReadStoredDevice(PropertyStore properties)
        => properties.TryGetValue(EndpointDevice, out string? value) && value?.StartsWith(EndpointDevicePrefix, StringComparison.Ordinal) == true && value.Length > EndpointDevicePrefix.Length ? value[EndpointDevicePrefix.Length..] : null;

    /// <summary>Reads a text property without its terminators.</summary>
    /// <param name="node">The device.</param>
    /// <param name="key">The property.</param>
    /// <param name="type">The expected type.</param>
    /// <returns>The text, or null when the device does not have the property.</returns>
    private static string? ReadText(uint node, in EndpointIdentity.DevicePropertyKey key, uint type) => ReadProperty(node, in key, type) is byte[] value ? Encoding.Unicode.GetString(value).TrimEnd('\0') : null;

    /// <summary>Reads a boolean property. Windows stores true as -1.</summary>
    /// <param name="node">The device.</param>
    /// <param name="key">The property.</param>
    /// <returns>The value, or null when the device does not have the property.</returns>
    private static bool? ReadBoolean(uint node, in EndpointIdentity.DevicePropertyKey key) => ReadProperty(node, in key, BooleanProperty) is { Length: 1 } value ? value[0] != 0 : null;

    /// <summary>Reads a property of a device.</summary>
    /// <param name="node">The device.</param>
    /// <param name="key">The property.</param>
    /// <param name="expectedType">The documented type.</param>
    /// <returns>The value, or null when the property is missing or has an unexpected type or size.</returns>
    /// <exception cref="DeviceGoneException">The device disappeared.</exception>
    /// <exception cref="Win32Exception">Windows reported another error.</exception>
    private static byte[]? ReadProperty(uint node, in EndpointIdentity.DevicePropertyKey key, uint expectedType)
    {
        uint size = 0;
        uint status = DeviceQueryNative.GetDeviceProperty(node, in key, out _, null, ref size, 0);
        if (status == NoSuchValue) return null;
        if (status == NoSuchDevice) throw new DeviceGoneException();
        if (status != BufferTooSmall) Check(status);
        if (size is 0 or > MaximumPropertyBytes) return null;

        var buffer = new byte[size];
        status = DeviceQueryNative.GetDeviceProperty(node, in key, out uint type, buffer, ref size, 0);
        if (status == NoSuchDevice) throw new DeviceGoneException();
        Check(status);
        return type == expectedType ? buffer[..(int)Math.Min(size, buffer.Length)] : null;
    }

    /// <summary>Reads the hardware ID of an entry of the driver list.</summary>
    /// <param name="devices">The list.</param>
    /// <param name="driver">The entry.</param>
    /// <returns>The hardware ID, or null when the entry has none.</returns>
    private static string? ReadHardwareId(nint devices, in DeviceQueryNative.DriverInfo driver)
    {
        DeviceQueryNative.GetDriverDetail(devices, 0, in driver, null, 0, out uint required);
        int error = Marshal.GetLastPInvokeError();
        if (error != InsufficientBuffer || required is < DriverDetailHardwareIdOffset or > MaximumDriverDetailBytes) throw new Win32Exception(error);

        var detail = new byte[Math.Max(required, DriverDetailSize)];
        BitConverter.TryWriteBytes(detail, DriverDetailSize); // The structure begins with its fixed size.
        if (!DeviceQueryNative.GetDriverDetail(devices, 0, in driver, detail, (uint)detail.Length, out _)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        string ids = Encoding.Unicode.GetString(detail, DriverDetailHardwareIdOffset, detail.Length - DriverDetailHardwareIdOffset);
        int end = ids.IndexOf('\0');
        return end > 0 ? ids[..end] : null;
    }

    /// <summary>Splits a packed driver version. Each of the four parts takes 16 bits, the major version is the highest.</summary>
    /// <param name="packed">The packed version.</param>
    /// <returns>The version.</returns>
    private static Version ToVersion(ulong packed) => new((ushort)(packed >> 48), (ushort)(packed >> 32), (ushort)(packed >> 16), (ushort)packed);

    /// <summary>Checks one service.</summary>
    /// <param name="manager">The service manager.</param>
    /// <param name="name">The name of the service.</param>
    /// <returns>Whether it runs.</returns>
    private static bool IsRunning(nint manager, string name)
    {
        nint service = DeviceQueryNative.OpenService(manager, name, QueryStatus);
        if (service == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        try { return DeviceQueryNative.QueryServiceStatus(service, out DeviceQueryNative.ServiceStatus status) ? status.CurrentState == ServiceRunning : throw new Win32Exception(Marshal.GetLastPInvokeError()); }
        finally { DeviceQueryNative.CloseServiceHandle(service); }
    }

    /// <summary>Throws when the Configuration Manager reported an error.</summary>
    /// <param name="status">The result.</param>
    private static void Check(uint status)
    {
        if (status != Success) throw CreateError(status);
    }

    /// <summary>Converts a result of the Configuration Manager.</summary>
    /// <param name="status">The result.</param>
    /// <returns>The error. Its code is the original result, except a refused access.</returns>
    private static Exception CreateError(uint status) => status == ConfigAccessDenied ? new UnauthorizedAccessException() : new Win32Exception((int)status);

    /// <summary>A device disappeared between two queries.</summary>
    private sealed class DeviceGoneException : Exception;
}
