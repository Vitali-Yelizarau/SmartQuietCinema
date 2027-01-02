using System.Runtime.InteropServices;
using System.Text;

namespace SmartQuietCinema.Platform.Windows.Devices;

/// <summary>Resolves an active MMDevice endpoint to its virtual or physical PnP adapter before any audio client is opened.</summary>
internal static class EndpointIdentity
{
    /// <summary>Prefix of the instance ID that Windows gives the software device of an endpoint.</summary>
    internal const string EndpointInstancePrefix = @"SWD\MMDEVAPI\";
    private const string EndpointHardwareId = @"MMDEVAPI\AudioEndpoints";
    private const string AdapterHardwareId = @"ROOT\SmartQuietCinemaVirtualAudio";
    /// <summary>Hardware ID of the standard VB-CABLE. The additional cables of VB-Audio have other IDs and are not supported.</summary>
    internal const string VbCableHardwareId = "VBAudioVACWDM";
    private const string HdaHardwareIdPrefix = @"HDAUDIO\FUNC_01&";
    private const uint ConfigRetNoSuchValue = 0x25;
    private const uint ConfigRetSuccess = 0;
    private const uint ConfigRetNoSuchDevNode = 0x0D;
    private const uint ConfigRetBufferSmall = 0x1A;
    private const uint LocatePresentDevice = 0;
    private const uint ReservedFlags = 0;
    private const uint StringValue = 0x12;
    private const uint StringList = 0x2012;
    private const int MaximumInstanceIdLength = 200; // MAX_DEVICE_ID_LEN includes the terminator.
    private const int MaximumAncestorDepth = 16;
    private const int MaximumPropertyBytes = 64 * 1024; // Bound the allocation even if a property reports an unexpected size.
    private const int HardwareIdsPropertyId = 3;
    private static readonly DevicePropertyKey HardwareIdsKey = new() { FormatId = new("a45c254e-df1c-4efd-8020-67d146a850e0"), PropertyId = HardwareIdsPropertyId };
    private const int DriverVersionPropertyId = 3;
    private static readonly DevicePropertyKey DriverVersionKey = new() { FormatId = new("a8b865dd-2e3d-4094-ad97-e593a70c75d6"), PropertyId = DriverVersionPropertyId };

    /// <summary>Resolves the present devnode for a complete PnP instance ID.</summary>
    internal delegate uint LocateDevNode(out uint node, string instanceId, uint flags);

    /// <summary>Returns the immediate parent handle for a present devnode.</summary>
    internal delegate uint ReadParent(out uint parent, uint node, uint flags);

    /// <summary>Reads a property or reports the number of bytes to allocate when queried with a null buffer.</summary>
    internal delegate uint ReadProperty(uint node, in DevicePropertyKey key, out uint type, byte[]? buffer, ref uint size, uint flags);

    /// <summary>Checks PnP ancestry for an endpoint obtained from the active render enumeration.</summary>
    /// <param name="endpointId">The opaque endpoint ID returned by MMDevice.</param>
    /// <param name="diagnostic">The failed operation and native status, or the reason the identity did not match.</param>
    /// <returns>Whether a present MMDevice software endpoint has the exact experimental adapter hardware ID in its ancestry.</returns>
    public static bool IsExpected(string endpointId, out string diagnostic) => IsExpected(endpointId, LocateDevice, GetParent, GetDeviceProperty, out diagnostic);

    /// <summary>Checks the same identity rules against native operations or deterministic Configuration Manager test responses.</summary>
    internal static bool IsExpected(string endpointId, LocateDevNode locate, ReadParent getParent, ReadProperty getProperty, out string diagnostic)
        => MatchesAdapter(endpointId, locate, getParent, getProperty, AdapterKind.Virtual, out _, out diagnostic);

    /// <summary>Checks whether an endpoint belongs to the standard VB-CABLE and reads the version of its installed driver.</summary>
    /// <param name="endpointId">The opaque endpoint ID returned by MMDevice.</param>
    /// <param name="driverVersion">The installed driver version, or null when the endpoint is not VB-CABLE or the version could not be read.</param>
    /// <param name="diagnostic">The failed operation and native status, or the reason the identity did not match.</param>
    /// <returns>Whether the exact VB-CABLE hardware ID is in the ancestry. This holds for every endpoint of the device: CABLE Input, CABLE In 16ch and CABLE Output.</returns>
    public static bool IsVbCable(string endpointId, out Version? driverVersion, out string diagnostic) => IsVbCable(endpointId, LocateDevice, GetParent, GetDeviceProperty, out driverVersion, out diagnostic);

    /// <summary>Checks the VB-CABLE identity against native operations or deterministic Configuration Manager test responses.</summary>
    internal static bool IsVbCable(string endpointId, LocateDevNode locate, ReadParent getParent, ReadProperty getProperty, out Version? driverVersion, out string diagnostic)
    {
        driverVersion = null;
        if (!MatchesAdapter(endpointId, locate, getParent, getProperty, AdapterKind.VbCable, out uint adapter, out diagnostic)) return false;
        if (TryReadText(adapter, in DriverVersionKey, "DEVPKEY_Device_DriverVersion", StringValue, getProperty, out string text, out _, out diagnostic)) _ = Version.TryParse(text.TrimEnd('\0'), out driverVersion);
        return true;
    }

    /// <summary>Requires positive HDA codec identity for the first routing milestone, so unresolved ancestry cannot qualify as playback hardware.</summary>
    internal static bool IsHdaPlayback(string endpointId, out string diagnostic) => IsHdaPlayback(endpointId, LocateDevice, GetParent, GetDeviceProperty, out diagnostic);

    /// <summary>Checks the playback hardware rule using either the Windows device tree or deterministic native responses.</summary>
    internal static bool IsHdaPlayback(string endpointId, LocateDevNode locate, ReadParent getParent, ReadProperty getProperty, out string diagnostic)
        => MatchesAdapter(endpointId, locate, getParent, getProperty, AdapterKind.Hda, out _, out diagnostic);

    /// <summary>Requires positive identification of supported playback hardware. Failed or incomplete identity checks cannot qualify.</summary>
    internal static bool IsPhysicalPlayback(string endpointId, out string diagnostic) => IsPhysicalPlayback(endpointId, LocateDevice, GetParent, GetDeviceProperty, out diagnostic);

    /// <summary>Applies the physical playback policy with explicit Configuration Manager operations for offline testing.</summary>
    internal static bool IsPhysicalPlayback(string endpointId, LocateDevNode locate, ReadParent getParent, ReadProperty getProperty, out string diagnostic)
        => MatchesAdapter(endpointId, locate, getParent, getProperty, AdapterKind.Physical, out _, out diagnostic);

    /// <summary>Identifies the positive hardware evidence required for the endpoint role.</summary>
    private enum AdapterKind { Virtual, VbCable, Hda, Physical }

    /// <summary>
    /// Walks only verified PnP ancestry and accepts the adapter hardware appropriate to the requested role. The first virtual adapter in the
    /// ancestry decides the identity, so a virtual device can never qualify as playback hardware.
    /// </summary>
    private static bool MatchesAdapter(string endpointId, LocateDevNode locate, ReadParent getParent, ReadProperty getProperty, AdapterKind kind, out uint adapter, out string diagnostic)
    {
        adapter = 0;
        string expectedId = kind switch
        {
            AdapterKind.Virtual => AdapterHardwareId,
            AdapterKind.VbCable => VbCableHardwareId,
            AdapterKind.Hda => HdaHardwareIdPrefix,
            _ => "of a supported physical audio bus",
        };
        if (string.IsNullOrWhiteSpace(endpointId) || endpointId.Length >= MaximumInstanceIdLength - EndpointInstancePrefix.Length ||
            endpointId.Contains('\\') || endpointId.Contains('/') || endpointId.Any(char.IsControl))
        {
            diagnostic = "Malformed MMDevice endpoint ID.";
            return false;
        }

        // Windows 11 exposes this software devnode with the complete MMDevice ID as its instance component.
        string instanceId = EndpointInstancePrefix + endpointId;
        uint status = locate(out uint node, instanceId, LocatePresentDevice);
        if (status != ConfigRetSuccess)
        {
            diagnostic = $"CM_Locate_DevNodeW('{instanceId}') returned CONFIGRET 0x{status:X8}.";
            return false;
        }

        if (!TryReadHardwareIds(node, getProperty, out string[] endpointIds, out _, out diagnostic)) return false;
        if (!endpointIds.Contains(EndpointHardwareId, StringComparer.OrdinalIgnoreCase))
        {
            diagnostic = $"The devnode '{instanceId}' has no {EndpointHardwareId} hardware ID.";
            return false;
        }

        for (int depth = 0; depth < MaximumAncestorDepth; depth++)
        {
            status = getParent(out uint parent, node, ReservedFlags);
            if (status != ConfigRetSuccess)
            {
                string context = status == ConfigRetNoSuchDevNode ? $"No ancestor has hardware ID {expectedId}. " : "";
                diagnostic = $"{context}CM_Get_Parent(DEVINST 0x{node:X8}) returned CONFIGRET 0x{status:X8}.";
                return false;
            }

            if (!TryReadHardwareIds(parent, getProperty, out string[] hardwareIds, out bool missing, out diagnostic))
            {
                // An optional property on an intermediate ancestor can be absent. Only a positive codec/bus identity can admit playback.
                if (!missing || depth == 0) return false;
                node = parent;
                continue;
            }
            adapter = parent;
            AdapterKind? virtualKind = hardwareIds.Contains(AdapterHardwareId, StringComparer.OrdinalIgnoreCase) ? AdapterKind.Virtual
                : hardwareIds.Contains(VbCableHardwareId, StringComparer.OrdinalIgnoreCase) ? AdapterKind.VbCable : null;
            if (virtualKind is not null)
            {
                if (kind != virtualKind) diagnostic = $"The endpoint belongs to the virtual adapter {(virtualKind == AdapterKind.Virtual ? AdapterHardwareId : VbCableHardwareId)}.";
                return kind == virtualKind;
            }
            if (kind is AdapterKind.Hda or AdapterKind.Physical && hardwareIds.Any(id => HasIdPrefix(id, HdaHardwareIdPrefix) ||
                (kind == AdapterKind.Physical && (HasIdPrefix(id, @"USB\VID_") || HasIdPrefix(id, @"BTHENUM\DEV_") || HasIdPrefix(id, @"BTHHFENUM\BTHHFPAUDIO"))))) return true;
            node = parent;
        }

        diagnostic = $"No matching adapter within {MaximumAncestorDepth} ancestors of '{instanceId}'.";
        return false;
    }

    /// <summary>Matches a bus prefix only when the hardware ID also contains a device-specific suffix.</summary>
    private static bool HasIdPrefix(string id, string prefix) => id.Length > prefix.Length && id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads and validates the complete byte-counted, double-NUL-terminated UTF-16 hardware ID property.</summary>
    private static bool TryReadHardwareIds(uint node, ReadProperty getProperty, out string[] hardwareIds, out bool missing, out string diagnostic)
    {
        const string PropertyName = "DEVPKEY_Device_HardwareIds";
        hardwareIds = [];
        if (!TryReadText(node, in HardwareIdsKey, PropertyName, StringList, getProperty, out string value, out missing, out diagnostic)) return false;

        string entries = value[..^2];
        if (!value.EndsWith("\0\0", StringComparison.Ordinal) || entries.StartsWith('\0') || entries.EndsWith('\0') || entries.Contains("\0\0", StringComparison.Ordinal))
        {
            diagnostic = $"{DescribeRead(PropertyName, node)} returned a malformed DEVPROP_TYPE_STRING_LIST.";
            return false;
        }

        if (entries.Length > 0) hardwareIds = entries.Split('\0');
        return true;
    }

    /// <summary>Names a property query for diagnostics.</summary>
    private static string DescribeRead(string propertyName, uint node) => $"CM_Get_DevNode_PropertyW({propertyName}, DEVINST 0x{node:X8})";

    /// <summary>Reads the complete UTF-16 content of a string property, including its terminators, and checks its type and size.</summary>
    private static bool TryReadText(uint node, in DevicePropertyKey key, string propertyName, uint expectedType, ReadProperty getProperty, out string value, out bool missing, out string diagnostic)
    {
        value = "";
        diagnostic = "";
        uint size = 0;
        uint status = getProperty(node, in key, out _, null, ref size, ReservedFlags);
        missing = status == ConfigRetNoSuchValue;
        string operation = DescribeRead(propertyName, node);
        if (status != ConfigRetBufferSmall || size > MaximumPropertyBytes || size < 2 * sizeof(char) || size % sizeof(char) != 0)
        {
            diagnostic = $"{operation} sizing returned CONFIGRET 0x{status:X8}, {size} bytes.";
            return false;
        }

        var buffer = new byte[size];
        status = getProperty(node, in key, out uint type, buffer, ref size, ReservedFlags);
        if (status != ConfigRetSuccess || type != expectedType || size > buffer.Length || size < 2 * sizeof(char) || size % sizeof(char) != 0)
        {
            diagnostic = $"{operation} read returned CONFIGRET 0x{status:X8}, type 0x{type:X}, {size} bytes.";
            return false;
        }

        value = Encoding.Unicode.GetString(buffer, 0, (int)size);
        return true;
    }

    /// <summary>Matches the native DEVPROPKEY layout of a GUID and a 32-bit property ID.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct DevicePropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;
    }

    /// <summary>Resolves a PnP instance ID without creating or changing a devnode.</summary>
    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Locate_DevNodeW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint LocateDevice(out uint node, string instanceId, uint flags);

    /// <summary>Reads a devnode's parent in the present PnP tree.</summary>
    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Parent", ExactSpelling = true)]
    private static extern uint GetParent(out uint parent, uint node, uint flags);

    /// <summary>Queries the required byte count or reads the PnP property into a caller-owned buffer.</summary>
    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_PropertyW", ExactSpelling = true)]
    private static extern uint GetDeviceProperty(uint node, in DevicePropertyKey key, out uint type, [Out] byte[]? buffer, ref uint size, uint flags);
}
