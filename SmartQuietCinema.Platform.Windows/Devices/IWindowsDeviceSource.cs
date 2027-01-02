namespace SmartQuietCinema.Platform.Windows.Devices;

/// <summary>A device of the Windows device tree, described by documented properties. Null means that Windows reported no value.</summary>
/// <param name="HardwareIds">The hardware IDs.</param>
/// <param name="IsPresent">Whether the device exists now.</param>
/// <param name="ProblemCode">The problem code, 0 for none.</param>
/// <param name="DriverVersion">The version of the installed driver.</param>
/// <param name="Provider">The provider of the installed driver.</param>
/// <param name="IsRestartRequired">Whether the device needs a restart of Windows.</param>
internal sealed record WindowsDevice(IReadOnlyList<string> HardwareIds, bool IsPresent, int? ProblemCode, string? DriverVersion, string? Provider, bool? IsRestartRequired);

/// <summary>The states of an endpoint that Windows distinguishes.</summary>
internal enum WindowsEndpointState { Active, Disabled, NotPresent, Unplugged }

/// <summary>An audio endpoint in any state.</summary>
/// <param name="IsPlayback">Whether it plays sound. Otherwise it records.</param>
/// <param name="State">The state.</param>
/// <param name="FormFactor">The value of the native <c>EndpointFormFactor</c> enumeration, or null.</param>
/// <param name="DeviceInstanceId">The instance ID of the device that it belongs to, or null when Windows does not tell it.</param>
/// <param name="Id">The endpoint ID. Valid only for the moment: a new installation of the driver gives new ones.</param>
internal sealed record WindowsEndpoint(bool IsPlayback, WindowsEndpointState State, uint? FormFactor, string? DeviceInstanceId, string? Id = null);

/// <summary>A driver package of the sound class that Windows keeps.</summary>
/// <param name="HardwareId">The hardware ID that the package supports.</param>
/// <param name="Version">The driver version.</param>
internal sealed record WindowsDriverPackage(string HardwareId, Version Version);

/// <summary>
/// The queries that <see cref="WindowsVbCableInspector"/> needs. Every one only reads. The tests replace them, so they never need a real device. A query throws when
/// Windows reports an error.
/// </summary>
internal interface IWindowsDeviceSource
{
    /// <summary>Lists the instance IDs of all sound devices, including records of removed ones.</summary>
    /// <returns>The instance IDs.</returns>
    IReadOnlyList<string> ListSoundDevices();

    /// <summary>Reads one device.</summary>
    /// <param name="instanceId">The instance ID.</param>
    /// <returns>The device, or null when it disappeared since the list was read.</returns>
    WindowsDevice? ReadDevice(string instanceId);

    /// <summary>Lists the endpoints in all states without opening an audio stream.</summary>
    /// <param name="hasChanged">Whether an endpoint disappeared while the list was read.</param>
    /// <returns>The endpoints.</returns>
    IReadOnlyList<WindowsEndpoint> ListEndpoints(out bool hasChanged);

    /// <summary>Lists the driver packages for sound devices.</summary>
    /// <returns>The packages.</returns>
    IReadOnlyList<WindowsDriverPackage> ListSoundPackages();

    /// <summary>Checks the services that create and manage the endpoints.</summary>
    /// <returns>Whether all of them run.</returns>
    bool AreAudioServicesRunning();

    /// <summary>Looks for the marks that Windows sets when it waits for a restart.</summary>
    /// <returns>Whether at least one exists.</returns>
    bool IsRestartPending();
}
