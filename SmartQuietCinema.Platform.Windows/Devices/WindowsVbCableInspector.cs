using System.ComponentModel;
using System.Runtime.InteropServices;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.VirtualCable;

namespace SmartQuietCinema.Platform.Windows.Devices;

/// <summary>Finds the standard VB-CABLE among the devices, endpoints and driver packages of Windows. It only reads.</summary>
/// <remarks>
/// Only the exact hardware ID identifies the product. Display names are never used: they are localized, and the user can change them. The other cables of VB-Audio,
/// Voicemeeter and devices with a similar name have other hardware IDs.
/// </remarks>
/// <param name="source">The queries of Windows.</param>
internal sealed class WindowsVbCableInspector(IWindowsDeviceSource source) : IVbCableInspector
{
    /// <summary>The value <c>Speakers</c> of the native <c>EndpointFormFactor</c> enumeration. CABLE In 16ch reports <c>LineLevel</c>.</summary>
    internal const uint SpeakersFormFactor = 1;

    private const string ManufacturerPrefix = "VB-Audio";
    private const int AccessDenied = 5; // ERROR_ACCESS_DENIED.

    /// <inheritdoc />
    public VbCableInventory Inspect(CancellationToken cancellationToken) => Inspect(cancellationToken, out _);

    /// <summary>Checks the identity of the product. The inspection and the activation use the same rule.</summary>
    /// <param name="device">The device.</param>
    /// <returns>Whether it has the exact hardware ID of the standard VB-CABLE.</returns>
    internal static bool IsStandardCable(WindowsDevice device) => device.HardwareIds.Contains(EndpointIdentity.VbCableHardwareId, StringComparer.OrdinalIgnoreCase);

    /// <summary>Inspects the system and also tells which device was found. The instance ID stays inside the platform layer and is valid only for the moment.</summary>
    /// <param name="cancellationToken">Ends the inspection between two queries.</param>
    /// <param name="instanceId">The instance ID of the only present device, or null when none or several are present.</param>
    /// <returns>The findings.</returns>
    internal VbCableInventory Inspect(CancellationToken cancellationToken, out string? instanceId)
    {
        var failures = new List<VbCableInspectionFailure>();
        bool hasChanged = false;
        var cables = new Dictionary<string, VbCableDevice>(StringComparer.OrdinalIgnoreCase);
        int otherProducts = 0;

        Attempt(VbCableInspectionPart.Devices, () =>
        {
            foreach (string instanceId in source.ListSoundDevices())
            {
                cancellationToken.ThrowIfCancellationRequested();
                WindowsDevice? device = source.ReadDevice(instanceId);
                if (device is null) hasChanged = true;
                else if (IsStandardCable(device)) cables[instanceId] = Describe(device);
                else if (device.IsPresent && device.Provider?.StartsWith(ManufacturerPrefix, StringComparison.OrdinalIgnoreCase) == true) otherProducts++;
            }
        });

        var endpoints = new List<VbCableEndpoint>();
        int stale = 0, unattributed = 0;
        Attempt(VbCableInspectionPart.Endpoints, () =>
        {
            IReadOnlyList<WindowsEndpoint> all = source.ListEndpoints(out bool haveEndpointsChanged);
            hasChanged |= haveEndpointsChanged;
            foreach (WindowsEndpoint endpoint in all)
            {
                if (endpoint.DeviceInstanceId is null)
                {
                    // The record of an earlier endpoint says nothing about the present devices.
                    if (endpoint.State != WindowsEndpointState.NotPresent) unattributed++;
                }
                else if (cables.TryGetValue(endpoint.DeviceInstanceId, out VbCableDevice? cable))
                {
                    if (cable.IsPresent && endpoint.State != WindowsEndpointState.NotPresent) endpoints.Add(new(GetKind(endpoint), GetState(endpoint.State)));
                    else stale++;
                }
            }
        });

        VbCablePackage[] packages = [];
        Attempt(VbCableInspectionPart.Packages, () => packages = [.. source.ListSoundPackages().Where(package => string.Equals(package.HardwareId, EndpointIdentity.VbCableHardwareId, StringComparison.OrdinalIgnoreCase)).Select(package => new VbCablePackage(package.Version)).Distinct()]);

        bool? areServicesRunning = null, isRestartPending = null;
        Attempt(VbCableInspectionPart.AudioServices, () => areServicesRunning = source.AreAudioServicesRunning());
        Attempt(VbCableInspectionPart.SystemRestart, () => isRestartPending = source.IsRestartPending());

        string[] present = [.. cables.Where(cable => cable.Value.IsPresent).Select(cable => cable.Key)];
        instanceId = present.Length == 1 ? present[0] : null;
        return new()
        {
            Devices = [.. cables.Values],
            Endpoints = endpoints,
            Packages = packages,
            StaleEndpointCount = stale,
            OtherProductCount = otherProducts,
            UnattributedEndpointCount = unattributed,
            AreAudioServicesRunning = areServicesRunning,
            IsSystemRestartPending = isRestartPending,
            Architecture = RuntimeInformation.OSArchitecture,
            HasChangedDuringInspection = hasChanged,
            Failures = failures,
        };

        // Runs one part. An error ends only this part, because every part answers another question.
        void Attempt(VbCableInspectionPart part, Action inspect)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { inspect(); }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The message could contain a path or the name of a device, so only the type and the code are kept.
                int code = exception is Win32Exception native ? native.NativeErrorCode : exception.HResult;
                failures.Add(new(part, exception is UnauthorizedAccessException or Win32Exception { NativeErrorCode: AccessDenied }, $"{exception.GetType().Name} 0x{code:X8}"));
            }
        }
    }

    /// <summary>Converts a device with the hardware ID of VB-CABLE.</summary>
    /// <param name="device">The device.</param>
    /// <returns>The description without an ID.</returns>
    private static VbCableDevice Describe(WindowsDevice device) => new(device.IsPresent, device.ProblemCode, Version.TryParse(device.DriverVersion, out Version? version) ? version : null, device.Provider, device.IsRestartRequired);

    /// <summary>Gets the role of an endpoint of VB-CABLE from its direction and its form factor.</summary>
    /// <param name="endpoint">The endpoint.</param>
    /// <returns>The role.</returns>
    private static VbCableEndpointKind GetKind(WindowsEndpoint endpoint) => !endpoint.IsPlayback ? VbCableEndpointKind.Recording : endpoint.FormFactor == SpeakersFormFactor ? VbCableEndpointKind.Playback : VbCableEndpointKind.LinePlayback;

    /// <summary>Converts the state of an endpoint.</summary>
    /// <param name="state">The state from Windows.</param>
    /// <returns>The state for the evaluation.</returns>
    private static VbCableEndpointState GetState(WindowsEndpointState state) => state switch
    {
        WindowsEndpointState.Active => VbCableEndpointState.Active,
        WindowsEndpointState.Disabled => VbCableEndpointState.Disabled,
        WindowsEndpointState.Unplugged => VbCableEndpointState.Unplugged,
        _ => VbCableEndpointState.NotPresent,
    };
}
